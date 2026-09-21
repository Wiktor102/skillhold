namespace SkillSync.Agent;

public enum AgentCommand
{
    Start,
    Version,
    Help,
    Invalid,
}

public readonly record struct AgentCommandLineResult(
    AgentCommand Command,
    string? Error = null);

public static class AgentCommandLine
{
    public static AgentCommandLineResult Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (args.Count == 0)
        {
            return new AgentCommandLineResult(AgentCommand.Start);
        }

        if (args.Count == 1)
        {
            return args[0] switch
            {
                "--version" => new AgentCommandLineResult(AgentCommand.Version),
                "--help" or "-h" => new AgentCommandLineResult(AgentCommand.Help),
                _ => Invalid(args[0]),
            };
        }

        return new AgentCommandLineResult(
            AgentCommand.Invalid,
            "Only one command-line option is supported.");
    }

    private static AgentCommandLineResult Invalid(string argument) =>
        new(AgentCommand.Invalid, $"Unknown option: {argument}");
}
