using Skillhold.Agent;

namespace Skillhold.Runtime.Tests;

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
        Assert.Equal("Unknown command: --pair", result.Error);
    }

    [Fact]
    public void PairRequiresServerAndAcceptsIsolatedRoots()
    {
        var missing = AgentCommandLine.Parse(["pair", "--name", "Fixture"]);
        Assert.Equal(AgentCommand.Invalid, missing.Command);
        Assert.Equal("pair requires --server.", missing.Error);

        var result = AgentCommandLine.Parse(
            ["pair", "--server", "https://fixture.invalid", "--name", "Fixture", "--config-root", "/tmp/config", "--data-root", "/tmp/data"]);
        Assert.Equal(AgentCommand.Pair, result.Command);
        Assert.Equal(new Uri("https://fixture.invalid"), result.ServerUri);
        Assert.Equal("/tmp/config", result.ConfigRoot);
        Assert.Equal("/tmp/data", result.DataRoot);
    }

    [Fact]
    public void RunOnceIsExplicit()
    {
        var result = AgentCommandLine.Parse(["run", "--once", "--data-root", "/tmp/data"]);

        Assert.Equal(AgentCommand.Run, result.Command);
        Assert.True(result.Once);
    }

    [Fact]
    public void AStateRootAllowsOnlyOneBackgroundServiceProcess()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-lock-{Guid.NewGuid():N}");
        try
        {
            using var first = BackgroundServiceInstanceLock.Acquire(root);
            var error = Assert.Throws<IOException>(() => BackgroundServiceInstanceLock.Acquire(root));
            Assert.Contains("already using this state root", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
