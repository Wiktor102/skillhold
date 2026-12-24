using System.Diagnostics;
using Skillhold.Contracts.Transport;
using Skillhold.Updater;

namespace Skillhold.Agent;

internal sealed class AgentUpdates {
	private readonly BackgroundServicePaths paths;
	private readonly BackgroundServiceApiClient api;
	private readonly UpdateInstallation? installation;
	private readonly string journalPath;
	private readonly string binaryRoot;
	private bool isUpdaterCurrent;
	private Process? helper;
	private DateTimeOffset nextNativeLaunch;
	public AgentUpdates(BackgroundServicePaths paths, BackgroundServiceApiClient api, string? binaryRoot = null) {
		this.paths = paths;
		this.api = api;
		this.binaryRoot = binaryRoot ?? AppContext.BaseDirectory;
		journalPath = Path.Combine(paths.StateRoot, "update-journal.json");
		try {
			var configured = UpdateInstallation.Load(paths.ConfigRoot);
			var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
			if (configured is not null && NativePackageInstallation.MatchesActivePackage(this.binaryRoot, configured) &&
				string.Equals(configured.ConfigRoot, paths.ConfigRoot, comparison) &&
				string.Equals(configured.DataRoot, paths.DataRoot, comparison) &&
				string.Equals(configured.StateRoot, paths.StateRoot, comparison)) installation = configured;
		} catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException) { }
	}
	public HeartbeatRequest Heartbeat => installation is null ? Program.OnlineHeartbeat :
		Program.OnlineHeartbeat with {
			Capabilities = installation.Lifecycle == "msix"
			? ["shared-library-sync-v1", "durable-outbox-v1", "remote-updates-v1", "native-msix-updates-v1"]
			: ["shared-library-sync-v1", "durable-outbox-v1", "remote-updates-v1"]
		};
	public void RecoverPending() {
		if (installation is null || !File.Exists(journalPath)) return;
		var journal = UpdateFiles.Read<UpdateJournal>(journalPath);
		if (journal.State is not ("healthy" or "failed" or "rolled-back") || File.Exists(Path.Combine(paths.StateRoot, "update-stop.json")) || journal.State == "healthy" && installation.CurrentVersion != journal.Version) StartHelper();
	}
	public bool ShouldStop => installation is not null && File.Exists(Path.Combine(paths.StateRoot, "update-stop.json")) &&
		(!File.Exists(journalPath) || UpdateFiles.Read<UpdateJournal>(journalPath).State is not ("healthy" or "failed" or "rolled-back"));
	public void EmitHealth() {
		if (installation is null || !File.Exists(journalPath)) return;
		var journal = UpdateFiles.Read<UpdateJournal>(journalPath);
		var expected = journal.State == "rolling-back" ? journal.OldVersion : journal.Version;
		if (AgentVersion.Value != expected || journal.State is not ("restarting" or "rolling-back")) return;
		UpdateFiles.Write(Path.Combine(paths.StateRoot, "update-health.json"),
			new LocalUpdateHealth(journal.JobId, AgentVersion.Value, Environment.ProcessId, journal.HealthNonce ?? throw new InvalidDataException("Health nonce is missing.")));
	}
	public async Task PollAsync(CancellationToken token) {
		if (installation is null) return;
		if (File.Exists(journalPath)) {
			var journal = UpdateFiles.Read<UpdateJournal>(journalPath);
			if (journal.State is not ("healthy" or "failed" or "rolled-back")) StartHelper();
			var checkpointRoot = Path.Combine(paths.StateRoot, "update-checkpoints", journal.JobId.ToString("N"));
			var acknowledgementPath = Path.Combine(checkpointRoot, "ack.json");
			var acknowledged = File.Exists(acknowledgementPath) ? UpdateFiles.Read<long>(acknowledgementPath) : journal.Command.Job.Checkpoint;
			if (Directory.Exists(checkpointRoot))
				foreach (var file in Directory.GetFiles(checkpointRoot, "*.json").Where(file => Path.GetFileName(file) != "ack.json").Order()) {
					var checkpoint = UpdateFiles.Read<UpdateJournal>(file);
					if (checkpoint.Checkpoint <= acknowledged) continue;
					await api.ReportUpdateAsync(checkpoint.JobId, new(checkpoint.Checkpoint, checkpoint.State, checkpoint.ErrorCode,
						installation.Lifecycle == "msix" ? checkpoint.ObservedVersion : checkpoint.State == "rolled-back" ? checkpoint.OldVersion : checkpoint.Version,
						checkpoint.State is "healthy" or "rolled-back"), token);
					UpdateFiles.Write(acknowledgementPath, checkpoint.Checkpoint);
				}
			if (journal.State is not ("healthy" or "failed" or "rolled-back")) { StartHelper(); return; }
		}
		// Replace the updater before claiming another job, so the next update runs with the new one.
		if (!RefreshUpdater()) return;
		var jobs = await api.GetUpdatesAsync(token);
		var queued = jobs.Jobs.FirstOrDefault(job => job.State is "queued" or "downloading");
		if (queued is null) return;
		var command = await api.ClaimUpdateAsync(queued.JobId, token);
		UpdateFiles.Write(Path.Combine(paths.StateRoot, "update-request.json"), command);
		StartHelper();
	}
	private bool RefreshUpdater() {
		if (isUpdaterCurrent) return true;
		try {
			return isUpdaterCurrent = UpdaterRefresh.TryRun(binaryRoot, installation!);
		} catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
			// The installed updater still works. Try again the next time the background service starts.
			Console.Error.WriteLine($"The updater could not be replaced and stays on its previous version: {exception.Message}");
			return isUpdaterCurrent = true;
		}
	}
	private void StartHelper() {
		if (helper is not null && !helper.HasExited) return;
		if (installation!.Lifecycle == "msix" && DateTimeOffset.UtcNow < nextNativeLaunch) return;
		helper?.Dispose();
		helper = UpdateLauncher.Start(installation!);
		if (installation.Lifecycle == "msix") nextNativeLaunch = DateTimeOffset.UtcNow.AddSeconds(30);
	}
}