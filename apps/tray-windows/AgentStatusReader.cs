namespace Skillhold.Tray;

internal sealed record AgentStatusSnapshot(
    string State,
    string Details,
    DateTimeOffset CheckedAt,
    bool IsRunning)
{
    public static AgentStatusSnapshot Unpaired(DateTimeOffset now) =>
        new("unpaired", "Pair this computer from the Skillhold dashboard.", now, false);

    public static AgentStatusSnapshot Error(DateTimeOffset now, string details) =>
        new("unknown", details, now, false);
}

internal sealed class AgentStatusReader
{
    private readonly TrayPaths _paths;
    private readonly string _agentPath;

    public AgentStatusReader(TrayPaths paths, string? agentPath)
    {
        _paths = paths;
        _agentPath = ResolveAgentPath(agentPath);
    }

    private static string ResolveAgentPath(string? explicitPath)
    {
        var candidates = new[]
        {
            explicitPath,
            Path.Combine(AppContext.BaseDirectory, "Skillhold.Agent.exe"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Skillhold.Agent.exe")),
        };
        foreach (var candidate in candidates.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            var fullPath = Path.GetFullPath(candidate!);
            if (File.Exists(fullPath))
            {
                return fullPath;
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "Skillhold.Agent.exe");
    }

    public async Task<AgentStatusSnapshot> ReadAsync(CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (!File.Exists(_paths.ConfigPath))
        {
            return AgentStatusSnapshot.Unpaired(now);
        }

        if (!File.Exists(_agentPath))
        {
            return AgentStatusSnapshot.Error(now, "The installed background agent executable is missing.");
        }

        using var process = new System.Diagnostics.Process
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo
            {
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

        try
        {
            if (!process.Start())
            {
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
            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(text))
            {
                text = $"Background agent status exited with code {process.ExitCode}.";
            }

            var state = FindStatus(text, "State:") ?? "offline";
            var serviceRunning = string.Equals(
                FindStatus(text, "Background service:"),
                "running",
                StringComparison.OrdinalIgnoreCase);
            if (state == "connected" && !serviceRunning)
            {
                state = "stopped";
            }
            var detail = state switch
            {
                "connected" => "Background synchronization is connected.",
                "stopped" => "The server is reachable, but background synchronization is not running.",
                "offline" => "Background synchronization is offline; local work remains queued.",
                "unpaired" => "Pair this computer from the Skillhold dashboard.",
                _ => string.IsNullOrWhiteSpace(text) ? "The background agent returned no status." : text,
            };
            return new(state, detail, now, serviceRunning);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // The process exited between the check and Kill.
            }

            return AgentStatusSnapshot.Error(now, "The background agent status check timed out.");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return AgentStatusSnapshot.Error(now, $"The background agent status check failed: {exception.Message}");
        }
    }

    private static string? FindStatus(string text, string prefix) => text
        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Trim())
        .Where(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        .Select(line => line[prefix.Length..].Trim().ToLowerInvariant())
        .FirstOrDefault();

}
