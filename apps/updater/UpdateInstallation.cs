using System.Text.Json;
using Skillhold.ReleaseTrust;

namespace Skillhold.Updater;

public sealed record UpdateInstallation(string InstallRoot, string ConfigRoot, string DataRoot, string StateRoot,
    string ReleaseOrigin, string PublicKeyPath, string HelperPath, string CurrentVersion, string Lifecycle,
    string? UnitPath = null, bool FixtureMode = false, int HealthTimeoutSeconds = 60, string? FixturePauseState = null)
{
    public static UpdateInstallation? Load(string configRoot)
    {
        var path = Path.Combine(configRoot, "update-config.json");
        if (!File.Exists(path)) return null;
        var result = JsonSerializer.Deserialize<UpdateInstallation>(File.ReadAllText(path), ReleaseVerifier.JsonOptions)
            ?? throw new InvalidDataException("Missing update installation.");
        result.Validate();
        return result;
    }

    public void Validate()
    {
        if (Lifecycle is not ("systemd-user" or "task-scheduler") && !(FixtureMode && Lifecycle == "process"))
            throw new InvalidDataException("Unsupported update lifecycle.");
        if (FixturePauseState is not null && !FixtureMode) throw new InvalidDataException("Fixture hooks require fixture mode.");
        if (HealthTimeoutSeconds is < 1 or > 300) throw new InvalidDataException("Invalid health deadline.");
        foreach (var path in new[] { InstallRoot, ConfigRoot, DataRoot, StateRoot, PublicKeyPath, HelperPath })
        {
            if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Installation paths must be absolute.");
            for (var current = new FileInfo(path).FullName; current is not null; current = Path.GetDirectoryName(current))
                if ((File.Exists(current) || Directory.Exists(current)) &&
                    File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException("Installation paths cannot contain links.");
        }
        if (!File.Exists(PublicKeyPath) || !File.Exists(HelperPath)) throw new InvalidDataException("Update trust or helper is missing.");
        using var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(PublicKeyPath));
        if (rsa.KeySize < 3072) throw new InvalidDataException("Release key is too small.");
        var origin = new Uri(ReleaseOrigin);
        if (origin.Scheme == "https") _ = ReleaseTrustPolicy.EnsureOrigin(ReleaseOrigin);
        if (origin.Scheme != "https" && !(FixtureMode && origin.IsLoopback && origin.Scheme == "http"))
            throw new InvalidDataException("Release origin requires HTTPS.");
        if (!string.IsNullOrEmpty(origin.UserInfo) || !string.IsNullOrEmpty(origin.Query) || !string.IsNullOrEmpty(origin.Fragment))
            throw new InvalidDataException("Release origin must not contain credentials or query strings.");
        if (Lifecycle == "systemd-user")
        {
            if (UnitPath is null || !Path.IsPathFullyQualified(UnitPath) || !File.Exists(UnitPath))
                throw new InvalidDataException("Owned systemd unit is required.");
            var unit = File.ReadAllText(UnitPath);
            static string Quote(string value) => "\"" + value.Replace("%", "%%", StringComparison.Ordinal)
                .Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
            var expected = $"ExecStart={Quote(InstallRoot + "/current/bin/Skillhold.Agent")} run --config-root {Quote(ConfigRoot)} --data-root {Quote(DataRoot)}";
            if (!unit.StartsWith("# Managed by Skillhold installer v1\n", StringComparison.Ordinal) ||
                unit.Split('\n').Count(line => line.StartsWith("ExecStart", StringComparison.Ordinal)) != 1 ||
                !unit.Split('\n').Contains(expected, StringComparer.Ordinal))
                throw new InvalidDataException("Systemd unit ownership differs from the installed configuration.");
            var updaterUnit = Path.Combine(Path.GetDirectoryName(UnitPath)!, "skillhold-updater.service");
            if (!File.Exists(updaterUnit) || File.GetAttributes(updaterUnit).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("Owned updater recovery unit is missing.");
            var recovery = File.ReadAllText(updaterUnit);
            if (!recovery.StartsWith("# Managed by Skillhold installer v1\n", StringComparison.Ordinal) ||
                recovery.Split('\n').Count(line => line.StartsWith("ExecStart", StringComparison.Ordinal)) != 1 ||
                !recovery.Split('\n').Contains($"ExecStart={Quote(HelperPath)} --config-root {Quote(ConfigRoot)}", StringComparer.Ordinal))
                throw new InvalidDataException("Updater recovery unit ownership differs.");
        }
    }
}

public sealed record LocalUpdateHealth(Guid JobId, string Version, int ProcessId, string Nonce);
public sealed record UpdateJournal(Guid JobId, string OldVersion, string Version, string State, long Checkpoint,
    Skillhold.Contracts.Transport.UpdateCommandResponse Command, string? ErrorCode = null, string? HealthNonce = null, int RollbackAttempts = 0);

public static class UpdateFiles
{
    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, value, ReleaseVerifier.JsonOptions);
            file.Flush(true);
        }
        File.Move(temporary, path, true);
    }
    public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), ReleaseVerifier.JsonOptions)
        ?? throw new InvalidDataException("Invalid update state.");
}
