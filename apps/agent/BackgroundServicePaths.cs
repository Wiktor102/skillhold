namespace Skillhold.Agent;

public sealed record BackgroundServicePaths(
    string ConfigRoot,
    string DataRoot,
    string StateRoot,
    string SharedRoot,
    string StateDatabasePath,
    string ConfigPath)
{
    public static BackgroundServicePaths Resolve(string? configOverride, string? dataOverride)
    {
        var configRoot = Path.GetFullPath(configOverride ?? DefaultConfigRoot());
        var dataRoot = Path.GetFullPath(dataOverride ?? DefaultDataRoot());
        var stateRoot = Path.GetFullPath(
            dataOverride is null ? DefaultStateRoot() : Path.Combine(dataRoot, "state"));
        return new(
            configRoot,
            dataRoot,
            stateRoot,
            Path.Combine(dataRoot, "shared"),
            Path.Combine(stateRoot, "sync.sqlite3"),
            Path.Combine(configRoot, "device.json"));
    }

    private static string DefaultConfigRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Skillhold",
                "config");
        }

        var configured = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return Path.Combine(
            string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
                : configured,
            "skillhold");
    }

    private static string DefaultDataRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Skillhold");
        }

        var configured = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return Path.Combine(
            string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
                : configured,
            "skillhold");
    }

    private static string DefaultStateRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Skillhold",
                "state");
        }

        var configured = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        return Path.Combine(
            string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state")
                : configured,
            "skillhold");
    }
}
