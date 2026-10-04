namespace Skillhold.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Skillhold Tray is supported only on Windows.");
            return;
        }

        var parsed = TrayArguments.Parse(args);
        if (parsed.Error is not null)
        {
            MessageBox.Show(parsed.Error, "Skillhold Tray", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        if (parsed.ShowHelp)
        {
            MessageBox.Show(
                "Skillhold Tray\n\n" +
                "The tray starts independently from the background sync agent.\n" +
                "Use --config-root, --data-root and --agent-path only for an isolated installation.",
                "Skillhold Tray",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        using var instance = TraySingleInstance.TryAcquire();
        if (instance is null)
        {
            return;
        }

        var paths = TrayPaths.Resolve(parsed.ConfigRoot, parsed.DataRoot);
        using var context = new TrayApplicationContext(paths, parsed.AgentPath);
        Application.Run(context);
    }
}

internal sealed record TrayArguments(
    string? ConfigRoot,
    string? DataRoot,
    string? AgentPath,
    bool ShowHelp,
    string? Error)
{
    public static TrayArguments Parse(IReadOnlyList<string> args)
    {
        string? configRoot = null;
        string? dataRoot = null;
        string? agentPath = null;
        for (var index = 0; index < args.Count; index++)
        {
            switch (args[index])
            {
                case "--help":
                case "-h":
                    return new(null, null, null, true, null);
                case "--config-root" when index + 1 < args.Count:
                    configRoot = args[++index];
                    break;
                case "--data-root" when index + 1 < args.Count:
                    dataRoot = args[++index];
                    break;
                case "--agent-path" when index + 1 < args.Count:
                    agentPath = args[++index];
                    break;
                case string option when option.StartsWith("----AppNotificationActivated:", StringComparison.Ordinal):
                    // Windows App SDK uses this narrow activation marker when
                    // a toast cold-launches an unpackaged process. The
                    // registered NotificationInvoked handler receives the
                    // validated notification argument after startup.
                    break;
                case "--config-root":
                case "--data-root":
                case "--agent-path":
                    return new(null, null, null, false, $"A value is required for {args[index]}.");
                default:
                    return new(null, null, null, false, $"Unknown tray option: {args[index]}");
            }
        }

        return new(configRoot, dataRoot, agentPath, false, null);
    }
}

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

internal sealed class TraySingleInstance : IDisposable
{
    private readonly Mutex _mutex;

    private TraySingleInstance(Mutex mutex)
    {
        _mutex = mutex;
    }

    public static TraySingleInstance? TryAcquire()
    {
        var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? Environment.UserName;
        var safeSid = string.Concat(sid.Select(character => char.IsLetterOrDigit(character) ? character : '_'));
        var mutex = new Mutex(true, $"Local\\Skillhold.Tray.{safeSid}", out var created);
        if (!created)
        {
            mutex.Dispose();
            return null;
        }

        return new(mutex);
    }

    public void Dispose() => _mutex.Dispose();
}
