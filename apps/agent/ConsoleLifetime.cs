using System.Runtime.InteropServices;

namespace Skillhold.Agent;

internal sealed class ConsoleLifetime : IDisposable
{
    private readonly CancellationTokenSource source = new();
    private readonly PosixSignalRegistration? termination;
    private readonly ConsoleCancelEventHandler handler;

    public ConsoleLifetime()
    {
        handler = (_, args) =>
        {
            args.Cancel = true;
            source.Cancel();
        };
        Console.CancelKeyPress += handler;
        if (!OperatingSystem.IsWindows())
        {
            termination = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                source.Cancel();
            });
        }
    }

    public CancellationToken Token => source.Token;
    public bool IsCancellationRequested => source.IsCancellationRequested;

    public void Dispose()
    {
        Console.CancelKeyPress -= handler;
        termination?.Dispose();
        source.Dispose();
    }
}
