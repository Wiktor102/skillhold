using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Skillhold.Tray;

// User-local activation settings are bound to the actual executable, rather
// than one global default installation. They contain paths, never credentials.
internal sealed class TrayActivationStore
{
    private readonly string _executable;
    private readonly string _path;

    public TrayActivationStore(string directory, string executable)
    {
        _executable = Path.GetFullPath(executable);
        var identity = OperatingSystem.IsWindows() ? _executable.ToUpperInvariant() : _executable;
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        _path = Path.Combine(Path.GetFullPath(directory), $"{key}.json");
    }

    public TrayArguments Restore()
    {
        if (!File.Exists(_path) || new FileInfo(_path).Length > 64 * 1024)
        {
            throw new InvalidOperationException("No valid activation settings exist for this tray executable.");
        }
        var settings = JsonSerializer.Deserialize<ActivationSettings>(File.ReadAllText(_path));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (settings is null || !string.Equals(settings.Executable, _executable, comparison) ||
            !IsAbsolute(settings.ConfigRoot) || !IsAbsolute(settings.DataRoot) ||
            settings.AgentPath is not null && !IsAbsolute(settings.AgentPath))
        {
            throw new InvalidOperationException("Activation settings do not identify this installation.");
        }
        return new(settings.ConfigRoot, settings.DataRoot, settings.AgentPath, false, null);
    }

    public void Save(TrayPaths paths, string? agentPath)
    {
        var settings = new ActivationSettings(_executable, paths.ConfigRoot, paths.DataRoot,
            agentPath is null ? null : Path.GetFullPath(agentPath));
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = $"{_path}.tmp-{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings));
            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static bool IsAbsolute(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path);

    private sealed record ActivationSettings(string Executable, string ConfigRoot, string DataRoot, string? AgentPath);
}
