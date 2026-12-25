namespace Skillhold.Tray;

internal sealed record AgentStatusSnapshot(
	string State,
	string Title,
	string Details,
	DateTimeOffset CheckedAt,
	bool IsRunning) {
	/// <summary>What is still outstanding, or null when nothing is.</summary>
	public string? Counts { get; init; }

	public static AgentStatusSnapshot Unpaired(DateTimeOffset now) =>
		new("unpaired", "Not connected yet", "Connect this computer to your Skillhold server first.", now, false);

	public static AgentStatusSnapshot Error(DateTimeOffset now, string details) =>
		new("unknown", "Sync status is unavailable", details, now, false);

	/// <summary>The updater stops sync on purpose, so nobody should be asked to start it.</summary>
	public AgentStatusSnapshot DuringUpdate() => IsRunning ? this : this with {
		State = "updating",
		Title = "Sync is paused for an update",
		Details = "It starts again by itself when the update is done."
	};
}

internal sealed class AgentStatusReader {
	private readonly TrayPaths _paths;
	private readonly string _agentPath;

	public AgentStatusReader(TrayPaths paths, string? agentPath) {
		_paths = paths;
		_agentPath = ResolveAgentPath(agentPath);
	}

	public string? InstalledVersion => File.Exists(_agentPath)
		? System.Diagnostics.FileVersionInfo.GetVersionInfo(_agentPath).ProductVersion?.Split('+')[0]
		: null;

	private static string ResolveAgentPath(string? explicitPath) {
		var candidates = new[]
		{
			explicitPath,
			Path.Combine(AppContext.BaseDirectory, "Skillhold.Agent.exe"),
			Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Skillhold.Agent.exe")),
		};
		foreach (var candidate in candidates.Where(path => !string.IsNullOrWhiteSpace(path))) {
			var fullPath = Path.GetFullPath(candidate!);
			if (File.Exists(fullPath)) {
				return fullPath;
			}
		}

		return Path.Combine(AppContext.BaseDirectory, "Skillhold.Agent.exe");
	}

	public async Task<AgentStatusSnapshot> ReadAsync(CancellationToken cancellationToken = default) {
		var now = DateTimeOffset.UtcNow;
		if (!File.Exists(_paths.ConfigPath)) {
			return AgentStatusSnapshot.Unpaired(now);
		}

		if (!File.Exists(_agentPath)) {
			return AgentStatusSnapshot.Error(now, "Part of Skillhold is missing on this computer. Reinstall Skillhold to repair it.");
		}

		using var process = new System.Diagnostics.Process {
			StartInfo = new System.Diagnostics.ProcessStartInfo {
				FileName = _agentPath,
				ArgumentList =
				{
					"status",
					"--config-root",
					_paths.ConfigRoot,
					"--data-root",
					_paths.DataRoot,
				},
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				WorkingDirectory = AppContext.BaseDirectory,
			},
		};

		try {
			if (!process.Start()) {
				return AgentStatusSnapshot.Error(now, "Skillhold could not check sync. Try again, or reinstall Skillhold if this keeps happening.");
			}

			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(TimeSpan.FromSeconds(8));
			var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
			var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
			await process.WaitForExitAsync(timeout.Token);
			var output = await outputTask;
			var error = await errorTask;
			var text = string.IsNullOrWhiteSpace(output) ? error.Trim() : output.Trim();
			if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(text)) {
				text = $"Background agent status exited with code {process.ExitCode}.";
			}

			return ParseStatus(text, process.ExitCode, now);
		} catch (OperationCanceledException) {
			try {
				if (!process.HasExited) {
					process.Kill(entireProcessTree: true);
				}
			} catch (InvalidOperationException) {
				// The process exited between the check and Kill.
			}

			return AgentStatusSnapshot.Error(now, "Checking sync took too long. Try again in a moment.");
		} catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
			return AgentStatusSnapshot.Error(now, $"Skillhold could not check sync. {exception.Message}");
		}
	}

	internal static AgentStatusSnapshot ParseStatus(string text, int exitCode, DateTimeOffset now) {
		if (exitCode != 0) return new("failed", "Sync could not be checked", "Try again, or reinstall Skillhold if this keeps happening.", now, false);
		var connection = FindStatus(text, "State:");
		if (connection == "unpaired") return AgentStatusSnapshot.Unpaired(now);
		if (connection is not ("connected" or "offline" or "authorization required")) return AgentStatusSnapshot.Error(now, "Skillhold got no valid answer about sync. Try again, or reinstall Skillhold if this keeps happening.");
		var running = FindStatus(text, "Background service:") == "running";
		var reported = FindStatus(text, "Sync state:");
		var state = connection != "connected" ? connection : !running ? "stopped" : reported switch {
			"pending" or "syncing" or "applied" or "conflict" or "failed" or "offline" => reported,
			_ => "unknown"
		};
		var (title, detail) = state switch {
			"applied" => ("Your skills are in sync", "Skillhold is watching for changes."),
			"syncing" => ("Syncing changes", "This has not finished yet."),
			"pending" => ("Changes are waiting to sync", "Open the dashboard to see their progress."),
			"conflict" => ("A conflict needs your decision", "A skill was changed in two places. Open it in the dashboard and choose which version to keep."),
			"failed" => ("Some changes did not sync", "Open the dashboard to see what went wrong and how to retry."),
			"stopped" => ("Sync is off", "Skills on this computer are not syncing."),
			"offline" when running => ("Your server is unreachable", "Changes on this computer stay queued and sync when the connection is back."),
			"offline" => ("Your server is unreachable", "Sync is also off. Start it so that queued changes sync when the connection is back."),
			"authorization required" => ("This computer must be approved again", "Your server no longer accepts it. Open Devices in the dashboard for recovery instructions. Local changes stay queued."),
			_ => ("Sync status is unavailable", "Sync is running but has not reported its progress. Check again in a moment.")
		};
		if (DateTimeOffset.TryParse(FindStatus(text, "Credential expires:"), out var expires)
			&& expires > now && expires <= now.AddDays(7)) {
			detail += $" This computer's access expires {expires.ToLocalTime():g}. Keep it connected so it can renew.";
		}
		var counts = new[] {
			DescribeCount(text, "Pending operations:", "change waiting", "changes waiting"),
			DescribeCount(text, "Conflicts:", "conflict", "conflicts"),
			DescribeCount(text, "Failed operations:", "change failed", "changes failed")
		}.OfType<string>().ToArray();
		return new(state, title, detail, now, running) { Counts = counts.Length == 0 ? null : string.Join(" · ", counts) };
	}

	private static string? DescribeCount(string text, string prefix, string one, string many) =>
		int.TryParse(FindStatus(text, prefix), out var count) && count > 0 ? $"{count} {(count == 1 ? one : many)}" : null;

	private static string? FindStatus(string text, string prefix) => text
		.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
		.Select(line => line.Trim())
		.Where(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
		.Select(line => line[prefix.Length..].Trim().ToLowerInvariant())
		.FirstOrDefault();

}