using System.Text.Json;

namespace Skillhold.Tray;

internal enum TrayUpdateLevel { Done, Progress, Interrupted, Failed }

internal sealed record TrayUpdateStatus(TrayUpdateLevel Level, string Title, string Message);

/// <summary>The last update of this computer, read from the checkpoints that the updater leaves behind.</summary>
internal sealed record TrayUpdate(string OldVersion, string Version, string State, string? ObservedVersion, DateTimeOffset ChangedAt) {
	private bool IsFinished => State is "healthy" or "failed";

	/// <summary>The updater holds its lock from the first step of an update to the last.</summary>
	public static bool IsUpdaterRunning(string stateRoot, TrayUpdate? update) {
		if (update?.IsFinished == true) return false;
		try {
			using var free = new FileStream(Path.Combine(stateRoot, "updater.lock"), FileMode.Open, FileAccess.Read, FileShare.Read);
			return false;
		} catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) {
			return false;
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
			return true;
		}
	}

	// Checkpoints are never rewritten, unlike the journal, so reading one cannot get in the way of the updater.
	public static TrayUpdate? Read(string stateRoot) {
		try {
			var checkpoints = new DirectoryInfo(Path.Combine(stateRoot, "update-checkpoints"));
			if (!checkpoints.Exists) return null;
			var latest = checkpoints.EnumerateFiles("*.json", SearchOption.AllDirectories)
				.Where(file => file.Name != "ack.json")
				.OrderBy(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal).LastOrDefault();
			if (latest is null) return null;
			using var document = JsonDocument.Parse(File.ReadAllText(latest.FullName));
			var root = document.RootElement;
			return new(
				root.GetProperty("oldVersion").GetString() ?? "",
				root.GetProperty("version").GetString() ?? "",
				root.GetProperty("state").GetString() ?? "",
				root.GetProperty("observedVersion").GetString(),
				latest.LastWriteTimeUtc);
		} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException) {
			return null;
		}
	}

	public TrayUpdateStatus? Describe(string? installedVersion, bool isUpdaterRunning, bool isSyncRunning) => State switch {
		"healthy" => installedVersion == Version
			? new(TrayUpdateLevel.Done, $"Updated to {Version} on {ChangedAt.ToLocalTime():d}", "")
			: null,
		// A later reinstall can bring the version that this update did not.
		"failed" => installedVersion == OldVersion
			? new(TrayUpdateLevel.Failed, $"The update to {Version} failed", $"Skillhold still runs {OldVersion}. Open Devices in the dashboard to try again.")
			: installedVersion is not null && installedVersion == ObservedVersion && !isSyncRunning
				? new(TrayUpdateLevel.Failed, $"Skillhold {Version} was installed, but sync did not start", "If it stays off, reinstall Skillhold.")
				: null,
		_ when !isUpdaterRunning => new(TrayUpdateLevel.Interrupted, $"The update to {Version} was interrupted", "It continues while sync is running."),
		"downloading" or "verifying" or "staged" => new(TrayUpdateLevel.Progress, $"Downloading {Version}", ""),
		_ => new(TrayUpdateLevel.Progress, $"Installing {Version}", "Sync stops for a few minutes and starts again by itself."),
	};
}