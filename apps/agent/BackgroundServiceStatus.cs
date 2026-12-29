using System.Diagnostics;
using System.Text.Json;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Agent;

// Ephemeral display metadata, never a source of sync authority or skill content.
internal sealed record BackgroundServiceStatus(
	Guid DeviceId, int ProcessId, DateTimeOffset ProcessStartedAt, DateTimeOffset UpdatedAt,
	string State, int Pending, int Conflicts, int Failed) {
	internal static string CompletedState(int pending, int conflicts, int failed) =>
		conflicts > 0 ? "conflict" : failed > 0 ? "failed" : pending > 0 ? "pending" : "applied";
}

/// <summary>Counts each skill once, in its most serious state across the outbox and delivery.</summary>
internal readonly record struct SyncTotals(int Pending, int Conflicts, int Failed) {
	internal static SyncTotals From(IEnumerable<LocalOutboxEntry> outstanding, IEnumerable<DeploymentObservation> observations) {
		const int Pending = 1, Failed = 2, Conflict = 3;
		var worst = new Dictionary<Guid, int>();
		void Add(Guid skill, int rank) {
			if (rank > worst.GetValueOrDefault(skill)) worst[skill] = rank;
		}
		foreach (var entry in outstanding)
			Add(entry.SkillId.Value, entry.State switch { LocalOutboxState.Conflict => Conflict, LocalOutboxState.Rejected => Failed, _ => Pending });
		foreach (var item in observations)
			Add(item.SkillId, item.Status switch { "conflict" => Conflict, "failed" => Failed, "pending" => Pending, _ => 0 });
		return new(worst.Values.Count(rank => rank == Pending), worst.Values.Count(rank => rank == Conflict),
			worst.Values.Count(rank => rank == Failed));
	}
}

internal sealed class BackgroundServiceStatusStore(BackgroundServicePaths paths, Guid deviceId) {
	private readonly string path = Path.Combine(paths.StateRoot, "display-status.json");
	private DateTime? processStartedAt;
	private BackgroundServiceStatus? current;
	private bool warned;

	public void Publish(string state, SyncTotals? totals = null) {
		try {
			if (processStartedAt is null) {
				using var process = Process.GetCurrentProcess();
				processStartedAt = process.StartTime.ToUniversalTime();
			}
			var pending = totals?.Pending ?? current?.Pending ?? 0;
			var conflicts = totals?.Conflicts ?? current?.Conflicts ?? 0;
			var failed = totals?.Failed ?? current?.Failed ?? 0;
			current = new(deviceId, Environment.ProcessId, processStartedAt.Value,
				DateTimeOffset.UtcNow, state == "completed" ? BackgroundServiceStatus.CompletedState(pending, conflicts, failed) : state,
				pending, conflicts, failed);
			Directory.CreateDirectory(paths.StateRoot);
			var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
			try {
				File.WriteAllText(temporary, JsonSerializer.Serialize(current, AgentJson.Default.BackgroundServiceStatus));
				if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
				File.Move(temporary, path, overwrite: true);
			} finally {
				if (File.Exists(temporary)) File.Delete(temporary);
			}
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) {
			// Status presentation must not interrupt synchronization or leak local paths.
			if (!warned) Console.Error.WriteLine("Local sync status could not be saved.");
			warned = true;
		}
	}

	public static BackgroundServiceStatus? Read(BackgroundServicePaths paths, Guid deviceId, DateTimeOffset now) {
		try {
			var path = Path.Combine(paths.StateRoot, "display-status.json");
			using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
			if (stream.Length > 4096) return null;
			var status = JsonSerializer.Deserialize(stream, AgentJson.Default.BackgroundServiceStatus);
			if (status is null || status.DeviceId != deviceId || status.ProcessId <= 0 ||
				status.Pending < 0 || status.Conflicts < 0 || status.Failed < 0 ||
				status.State is not ("syncing" or "applied" or "pending" or "conflict" or "failed" or "offline") ||
				now - status.UpdatedAt > TimeSpan.FromMinutes(2) || status.UpdatedAt - now > TimeSpan.FromSeconds(30)) return null;
			using var owner = Process.GetProcessById(status.ProcessId);
			if (owner.HasExited || Math.Abs((owner.StartTime.ToUniversalTime() - status.ProcessStartedAt.UtcDateTime).TotalSeconds) > 1) return null;
			return status;
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or
			InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or NotSupportedException) {
			return null;
		}
	}
}