using SkillSync.AgentAdapters;
using SkillSync.SyncCore;

namespace SkillSync.Agent;

public static class AgentVersion
{
    public const string Value = "0.1.0";
    public const string DisplayName = $"SkillSync Agent {Value}";
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var command = AgentCommandLine.Parse(args);

        switch (command.Command)
        {
            case AgentCommand.Version:
                Console.WriteLine(AgentVersion.DisplayName);
                return 0;

            case AgentCommand.Help:
                WriteHelp();
                return 0;

            case AgentCommand.Invalid:
                Console.Error.WriteLine(command.Error);
                Console.Error.WriteLine("Use --help for usage.");
                return 2;

            case AgentCommand.Start:
                return await RunAsync();

            default:
                throw new InvalidOperationException($"Unhandled command: {command.Command}");
        }
    }

    private static async Task<int> RunAsync()
    {
        using var stopping = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stopping.Cancel();
        };

        Console.CancelKeyPress += cancelHandler;
        try
        {
            Console.WriteLine($"{AgentVersion.DisplayName} starting.");
            Console.WriteLine(SyncCoreInfo.FoundationStatus);
            Console.WriteLine(
                $"No target adapters are active. Known targets: {string.Join(", ", KnownAgentTargets.All)}.");
            await Task.Delay(Timeout.InfiniteTimeSpan, stopping.Token);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            Console.WriteLine("SkillSync Agent stopping.");
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }

        return 0;
    }

    private static void WriteHelp()
    {
        Console.WriteLine("Usage: skills-sync-agent [--version|--help]");
        Console.WriteLine(
            "Starts the local agent runtime. Pairing and synchronization are not enabled in this foundation build.");
    }
}
