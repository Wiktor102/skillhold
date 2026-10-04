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

        TrayPaths paths;
        try
        {
            var executable = Environment.ProcessPath
                ?? throw new InvalidOperationException("The tray executable path is unavailable.");
            var activationStore = new TrayActivationStore(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skillhold", "tray", "activations"),
                executable);
            if (args.Any(TrayArguments.IsActivationMarker))
            {
                parsed = activationStore.Restore();
            }
            paths = TrayPaths.Resolve(parsed.ConfigRoot, parsed.DataRoot);
            // App SDK cold activation launches this executable without scheduled
            // task arguments. Save its installation context before registration.
            activationStore.Save(paths, parsed.AgentPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        {
            MessageBox.Show($"The tray installation context could not be restored or saved. Start the tray from its installed task to repair it.\n\n{exception.Message}",
                "Skillhold Tray", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        using var context = new TrayApplicationContext(paths, parsed.AgentPath);
        Application.Run(context);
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
