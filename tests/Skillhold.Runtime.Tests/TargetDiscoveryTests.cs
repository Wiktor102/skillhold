using Skillhold.AgentAdapters;

namespace Skillhold.Runtime.Tests;

public sealed class TargetDiscoveryTests
{
    [Fact]
    public void PersonalRootsExposeDirectedCrossAgentConsumption()
    {
        using var fixture = new TemporaryHome();
        var targets = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path))
            .ToDictionary(target => target.TargetId.Value);

        Assert.Equal(4, targets.Count);
        Assert.Equal(fixture.At(".agents", "skills"), targets["codex"].DeploymentRoot);
        Assert.Equal(fixture.At(".claude", "skills"), targets["claude-code"].DeploymentRoot);
        Assert.Equal(fixture.At(".cursor", "skills"), targets["cursor"].DeploymentRoot);
        Assert.Equal(fixture.At(".config", "opencode", "skills"), targets["opencode"].DeploymentRoot);
        Assert.Equal(["cursor", "opencode"],
            targets["codex"].OtherTargetsConsumingDeploymentRoot.Select(id => id.Value));
        Assert.Equal(["cursor", "opencode"],
            targets["claude-code"].OtherTargetsConsumingDeploymentRoot.Select(id => id.Value));
        Assert.Empty(targets["cursor"].OtherTargetsConsumingDeploymentRoot);
        Assert.Empty(targets["opencode"].OtherTargetsConsumingDeploymentRoot);
        Assert.Contains(targets["cursor"].ConsumedPersonalRoots,
            root => root.Path == fixture.At(".codex", "skills") &&
                root.Kind == SkillRootKind.Compatibility);
        Assert.All(targets.Values, target => Assert.False(target.IsInstalledOrConfigured));
    }

    [Fact]
    public void ConfigurationAndExecutableAreIndependentSignals()
    {
        using var fixture = new TemporaryHome();
        fixture.CreateDirectory(".claude");
        fixture.CreateDirectory(".cursor");
        var bin = fixture.CreateDirectory("bin");
        File.WriteAllBytes(Path.Combine(bin, "codex"), []);

        var targets = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path,
            new Dictionary<string, string> { ["PATH"] = bin }))
            .ToDictionary(target => target.TargetId.Value);

        Assert.True(targets["codex"].ExecutableFound);
        Assert.False(targets["codex"].ConfigurationFound);
        Assert.True(targets["claude-code"].ConfigurationFound);
        Assert.False(targets["claude-code"].ExecutableFound);
        Assert.True(targets["cursor"].ConfigurationFound);
        Assert.False(targets["opencode"].IsInstalledOrConfigured);
    }

    [Fact]
    public void ClaudeConfigurationDirectoryMovesOnlyItsOwnPersonalRoot()
    {
        using var fixture = new TemporaryHome();
        var custom = fixture.CreateDirectory("custom-claude");
        var targets = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path,
            new Dictionary<string, string> { ["CLAUDE_CONFIG_DIR"] = custom }))
            .ToDictionary(target => target.TargetId.Value);

        Assert.Equal(Path.Combine(custom, "skills"), targets["claude-code"].DeploymentRoot);
        Assert.True(targets["claude-code"].ConfigurationFound);
        Assert.DoesNotContain(targets["cursor"].ConsumedPersonalRoots,
            root => root.Path == Path.Combine(custom, "skills"));
        Assert.DoesNotContain(targets["opencode"].ConsumedPersonalRoots,
            root => root.Path == Path.Combine(custom, "skills"));
        Assert.Empty(targets["claude-code"].OtherTargetsConsumingDeploymentRoot);
    }

    [Fact]
    public void CodexHomeRelocatesConfigurationSignalButNotDocumentedSkillRoot()
    {
        using var fixture = new TemporaryHome();
        var config = fixture.CreateDirectory("custom-codex");
        var codex = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path,
            new Dictionary<string, string> { ["CODEX_HOME"] = config }))
            .Single(item => item.TargetId.Value == "codex");

        Assert.True(codex.ConfigurationFound);
        Assert.Equal(fixture.At(".agents", "skills"), codex.DeploymentRoot);
    }

    [Fact]
    public void XdgConfigHomeRelocatesOpenCodeGlobalSkills()
    {
        using var fixture = new TemporaryHome();
        var xdg = fixture.CreateDirectory("xdg-config");
        fixture.CreateDirectory("xdg-config", "opencode");
        var target = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path,
            new Dictionary<string, string> { ["XDG_CONFIG_HOME"] = xdg }))
            .Single(item => item.TargetId.Value == "opencode");

        var root = Path.Combine(xdg, "opencode", "skills");
        Assert.Equal(root, target.DeploymentRoot);
        Assert.True(target.ConfigurationFound);
        Assert.Contains(target.ConsumedPersonalRoots,
            item => item.Path == root && item.Kind == SkillRootKind.Native);
        Assert.DoesNotContain(target.ConsumedPersonalRoots,
            item => item.Path == fixture.At(".config", "opencode", "skills"));
    }

    [Fact]
    public void OpenCodeCustomDirectoryAddsSkillRootAndMovesDeploymentDestination()
    {
        using var fixture = new TemporaryHome();
        var custom = fixture.CreateDirectory("custom-opencode");
        var target = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path,
            new Dictionary<string, string> { ["OPENCODE_CONFIG_DIR"] = custom }))
            .Single(item => item.TargetId.Value == "opencode");

        Assert.Equal(Path.Combine(custom, "skills"), target.DeploymentRoot);
        Assert.True(target.ConfigurationFound);
        Assert.True(target.DeploymentRootIsKnownToAgent);
        Assert.Contains(target.ConsumedPersonalRoots,
            item => item.Path == Path.Combine(custom, "skills") && item.Kind == SkillRootKind.Configured);
        Assert.Contains(target.ConsumedPersonalRoots,
            item => item.Path == fixture.At(".config", "opencode", "skills") && item.Kind == SkillRootKind.Native);
    }

    [Fact]
    public void OpenCodeCustomDirectoryReportsSharedRootCoupling()
    {
        using var fixture = new TemporaryHome();
        var custom = fixture.CreateDirectory(".agents");
        var targets = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path,
            new Dictionary<string, string> { ["OPENCODE_CONFIG_DIR"] = custom }))
            .ToDictionary(item => item.TargetId.Value);

        Assert.Equal(targets["codex"].DeploymentRoot, targets["opencode"].DeploymentRoot);
        Assert.Contains(targets["opencode"].OtherTargetsConsumingDeploymentRoot,
            item => item.Value == "codex");
        Assert.Contains(targets["codex"].OtherTargetsConsumingDeploymentRoot,
            item => item.Value == "opencode");
    }

    [Fact]
    public void ExplicitRootMustBeKnownToAgentBeforeDeploymentCanBeAcknowledged()
    {
        using var fixture = new TemporaryHome();
        var custom = fixture.At("custom", "skills");
        var options = new TargetDiscoveryOptions(fixture.Path,
            TargetRootOverrides: new Dictionary<string, string> { ["opencode"] = custom });
        var target = TargetDiscovery.Discover(options).Single(item => item.TargetId.Value == "opencode");

        Assert.True(target.HasExplicitRootOverride);
        Assert.Equal(custom, target.DeploymentRoot);
        Assert.False(target.DeploymentRootIsKnownToAgent);
        Assert.False(target.IsInstalledOrConfigured);

        var configured = TargetDiscovery.Discover(options with
        {
            AdditionalConsumedRoots = new Dictionary<string, IReadOnlyList<string>>
            {
                ["opencode"] = [custom],
            },
        }).Single(item => item.TargetId.Value == "opencode");
        Assert.True(configured.DeploymentRootIsKnownToAgent);
        Assert.Contains(configured.ConsumedPersonalRoots,
            root => root.Path == custom && root.Kind == SkillRootKind.Configured);
    }

    [Fact]
    public void AliasedPersonalRootsAreReportedAsCoupled()
    {
        if (OperatingSystem.IsWindows())
            return; // Symlink creation permissions vary across Windows test runners.

        using var fixture = new TemporaryHome();
        var shared = fixture.CreateDirectory(".agents", "skills");
        fixture.CreateDirectory(".cursor");
        Directory.CreateSymbolicLink(fixture.At(".cursor", "skills"), shared);

        var targets = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path))
            .ToDictionary(target => target.TargetId.Value);
        Assert.Contains(targets["codex"].OtherTargetsConsumingDeploymentRoot,
            id => id.Value == "cursor");
        Assert.Contains(targets["cursor"].OtherTargetsConsumingDeploymentRoot,
            id => id.Value == "codex");
    }

    [Fact]
    public void ParentDirectoryAliasIsAlsoReportedAsCoupled()
    {
        if (OperatingSystem.IsWindows())
            return;

        using var fixture = new TemporaryHome();
        var sharedParent = fixture.CreateDirectory("shared");
        Directory.CreateDirectory(Path.Combine(sharedParent, "skills"));
        Directory.CreateSymbolicLink(fixture.At(".agents"), sharedParent);
        Directory.CreateSymbolicLink(fixture.At(".cursor"), sharedParent);

        var targets = TargetDiscovery.Discover(new TargetDiscoveryOptions(fixture.Path))
            .ToDictionary(target => target.TargetId.Value);
        Assert.Contains(targets["codex"].OtherTargetsConsumingDeploymentRoot,
            id => id.Value == "cursor");
        Assert.Contains(targets["cursor"].OtherTargetsConsumingDeploymentRoot,
            id => id.Value == "codex");
    }

    [Fact]
    public void RelativeOverridesAreRejectedBeforeAnyDirectoryIsCreated()
    {
        using var fixture = new TemporaryHome();
        Assert.Throws<ArgumentException>(() => TargetDiscovery.Discover(
            new TargetDiscoveryOptions(fixture.Path,
                TargetRootOverrides: new Dictionary<string, string> { ["codex"] = "relative/skills" })));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Path));
    }

    [Theory]
    [InlineData("XDG_CONFIG_HOME")]
    [InlineData("OPENCODE_CONFIG_DIR")]
    public void RelativeOpenCodeConfigurationRootsAreRejected(string variable)
    {
        using var fixture = new TemporaryHome();
        Assert.Throws<ArgumentException>(() => TargetDiscovery.Discover(
            new TargetDiscoveryOptions(fixture.Path,
                new Dictionary<string, string> { [variable] = "relative/config" })));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Path));
    }

    private sealed class TemporaryHome : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "skillhold-target-discovery-" + Guid.NewGuid().ToString("N"));

        public TemporaryHome() => Directory.CreateDirectory(Path);

        public string At(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

        public string CreateDirectory(params string[] parts)
        {
            var path = At(parts);
            Directory.CreateDirectory(path);
            return path;
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
