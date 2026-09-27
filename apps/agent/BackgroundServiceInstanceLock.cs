using System.Text;

namespace Skillhold.Agent;

internal sealed class BackgroundServiceInstanceLock : IDisposable
{
    private readonly FileStream stream;

    private BackgroundServiceInstanceLock(FileStream stream)
    {
        this.stream = stream;
    }

    public static BackgroundServiceInstanceLock Acquire(string stateRoot)
    {
        Directory.CreateDirectory(stateRoot);
        var path = Path.Combine(stateRoot, "background-service.lock");
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            throw new IOException(
                "Another Skillhold background service is already using this state root.",
                exception);
        }

        stream.SetLength(0);
        stream.Write(Encoding.UTF8.GetBytes(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        stream.Flush(flushToDisk: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return new(stream);
    }

    public void Dispose() => stream.Dispose();
}
