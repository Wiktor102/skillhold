using SkillSync.Agent;

namespace SkillSync.Runtime.Tests;

public sealed class AgentCommandLineTests
{
    [Fact]
    public void VersionOptionIsRecognized()
    {
        var result = AgentCommandLine.Parse(["--version"]);

        Assert.Equal(AgentCommand.Version, result.Command);
        Assert.Null(result.Error);
    }

    [Fact]
    public void UnknownOptionFailsWithoutStartingTheAgent()
    {
        var result = AgentCommandLine.Parse(["--pair"]);

        Assert.Equal(AgentCommand.Invalid, result.Command);
        Assert.Equal("Unknown option: --pair", result.Error);
    }
}
