namespace Skillhold.Tray;

internal sealed record TrayPaths(
    string ConfigRoot,
    string DataRoot,
    string StateRoot,
    string PreferencesPath)
{
    public string ConfigPath => Path.Combine(ConfigRoot, "device.json");

    public static TrayPaths Resolve(string? configOverride, string? dataOverride)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var configRoot = Path.GetFullPath(configOverride ?? Path.Combine(local, "Skillhold", "config"));
        var dataRoot = Path.GetFullPath(dataOverride ?? Path.Combine(local, "Skillhold"));
        return new(
            configRoot,
            dataRoot,
            Path.Combine(dataRoot, "state"),
            Path.Combine(dataRoot, "tray", "preferences.json"));
    }
}

