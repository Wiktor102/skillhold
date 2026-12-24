namespace Skillhold.Tray;

internal sealed record AgentStatusSnapshot(
	string State,
	string Details,
	DateTimeOffset CheckedAt,
	bool IsRunning) {
	public static AgentStatusSnapshot Unpaired(DateTimeOffset now) =>
		new("unpaired", "Pair this computer from the Skillhold dashboard.", now, false);

	public static AgentStatusSnapshot Error(DateTimeOffset now, string details) =>
		new("unknown", details, now, false);
}

internal sealed class AgentStatusReader {
	private static readonly string[] CountPrefixes = ["Pending operations:", "Conflicts:", "Failed operations:"];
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
			return AgentStatusSnapshot.Error(now, "The installed background agent executable is missing.");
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
				return AgentStatusSnapshot.Error(now, "The background agent could not be started.");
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

			return AgentStatusSnapshot.Error(now, "The background agent status check timed out.");
		} catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
			return AgentStatusSnapshot.Error(now, $"The background agent status check failed: {exception.Message}");
		}
	}

	internal static AgentStatusSnapshot ParseStatus(string text, int exitCode, DateTimeOffset now) {
		if (exitCode != 0) return new("failed", "The background agent status check failed. Retry or repair this installation.", now, false);
		var connection = FindStatus(text, "State:");
		if (connection == "unpaired") return AgentStatusSnapshot.Unpaired(now);
		if (connection is not ("connected" or "offline" or "authorization required")) return AgentStatusSnapshot.Error(now, "The background agent returned no valid connection status. Refresh or repair this installation.");
		var running = FindStatus(text, "Background service:") == "running";
		var reported = FindStatus(text, "Sync state:");
		var state = connection != "connected" ? connection : !running ? "stopped" : reported switch {
			"pending" or "syncing" or "applied" or "conflict" or "failed" or "offline" => reported,
			_ => "unknown"
		};
		var detail = state switch {
			"applied" => "The last synchronization completed. Watching for changes.",
			"syncing" => "Synchronization is in progress. Delivery has not finished yet.",
			"pending" => "Changes are waiting to synchronize. Open the dashboard for delivery details.",
			"conflict" => "Versions need a decision. Open the skill in the dashboard to choose.",
			"failed" => "Synchronization needs attention. Open the dashboard for delivery errors and retry guidance.",
			"stopped" => "The server is reachable, but background sync is stopped. Start sync for this session.",
			"offline" => "The server is unavailable. Local work remains queued. Check the connection and refresh.",
			"authorization required" => "The server rejected this enrollment. Check Devices in the dashboard for credential expiry and recovery instructions. Local work remains queued.",
			_ => "The agent is running, but recent sync progress is unavailable. Refresh or open the dashboard."
		};
		if (DateTimeOffset.TryParse(FindStatus(text, "Credential expires:"), out var expires)
			&& expires > now && expires <= now.AddDays(7)) {
			detail += $" The device credential expires {expires.ToLocalTime():g}. Keep this computer connected so it can renew.";
		}
		var counts = CountPrefixes
			.Select(prefix => (Prefix: prefix, Value: FindStatus(text, prefix)))
			.Where(item => int.TryParse(item.Value, out var count) && count >= 0)
			.Select(item => $"{item.Prefix} {item.Value}");
		return new(state, string.Join(" ", new[] { detail }.Concat(counts)), now, running);
	}

	private static string? FindStatus(string text, string prefix) => text
		.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
		.Select(line => line.Trim())
		.Where(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
		.Select(line => line[prefix.Length..].Trim().ToLowerInvariant())
		.FirstOrDefault();

}