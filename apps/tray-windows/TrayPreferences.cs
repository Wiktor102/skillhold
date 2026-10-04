using System.Text.Json;

namespace Skillhold.Tray;

internal sealed record TrayPreferences(
    bool NotificationsEnabled,
    bool StartWithWindows,
    long NotificationCursor,
    string InstanceId)
{
    public static TrayPreferences Default { get; } = new(
        NotificationsEnabled: true,
        StartWithWindows: true,
        NotificationCursor: 0,
        InstanceId: Guid.NewGuid().ToString("N"));
}

internal sealed class TrayPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowTrailingCommas = false,
    };

    private readonly string _path;

    public TrayPreferencesStore(string path)
    {
        _path = path;
    }

    public async Task<TrayPreferences> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
        {
            return TrayPreferences.Default;
        }

        try
        {
            await using var stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var stored = await JsonSerializer.DeserializeAsync<TrayPreferences>(stream, JsonOptions, cancellationToken);
            return Normalize(stored ?? TrayPreferences.Default);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // A damaged or inaccessible preference file should not prevent the tray from
            // starting. The next explicit preference change will repair it.
            return TrayPreferences.Default;
        }
    }

    public async Task SaveAsync(TrayPreferences preferences, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(_path)
            ?? throw new InvalidOperationException("Tray preference path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporary = $"{_path}.tmp-{Guid.NewGuid():N}";
        try
        {
            await using (var stream = new FileStream(
                             temporary,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, Normalize(preferences), JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static TrayPreferences Normalize(TrayPreferences value) => value with
    {
        NotificationCursor = Math.Max(0, value.NotificationCursor),
        InstanceId = string.IsNullOrWhiteSpace(value.InstanceId) || value.InstanceId.Length > 64
            ? Guid.NewGuid().ToString("N")
            : value.InstanceId,
    };
}

internal sealed record TrayDeviceInfo(
    Uri ServerUri,
    Guid DeviceId,
    string DeviceName)
{
    public static async Task<TrayDeviceInfo?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (!root.TryGetProperty("serverUri", out var serverProperty) ||
                !Uri.TryCreate(serverProperty.GetString(), UriKind.Absolute, out var serverUri) ||
                !string.Equals(serverUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(serverUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                serverUri.UserInfo.Length != 0 ||
                serverUri.Query.Length != 0 ||
                serverUri.Fragment.Length != 0 ||
                !root.TryGetProperty("deviceId", out var deviceProperty) ||
                !Guid.TryParse(deviceProperty.GetString(), out var deviceId) ||
                deviceId == Guid.Empty)
            {
                return null;
            }

            var deviceName = root.TryGetProperty("deviceName", out var nameProperty)
                ? nameProperty.GetString()
                : null;
            return new(serverUri, deviceId, string.IsNullOrWhiteSpace(deviceName) ? "This computer" : deviceName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}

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

            var state = FindStatus(text, "State:") ?? (process.ExitCode == 0 ? "offline" : "offline");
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
