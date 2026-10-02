using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class OwnedDeploymentTests
{
    [Fact]
    public async Task CopyDetectsExternalEditAndRetainsItOnDisable()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("original");
        var engine = fixture.Engine();
        var request = fixture.Request(first, preferLink: false);
        var applied = await engine.ApplyAsync(request);
        Assert.Equal(DeploymentMode.Copy, applied.Deployment!.Mode);

        File.WriteAllText(Path.Combine(applied.Deployment.Path, "SKILL.md"), "outside edit");
        var edit = Assert.Single(await engine.ScanEditsAsync());
        Assert.Equal(first.RevisionId, edit.Deployment.AppliedRevision);
        Assert.Equal("outside edit", System.Text.Encoding.UTF8.GetString(edit.Snapshot.GetFile("SKILL.md").Content.Span));

        var next = fixture.Snapshot("server update");
        await Assert.ThrowsAsync<DeploymentDirtyException>(() => engine.ApplyAsync(fixture.Request(next, preferLink: false)));
        Assert.Equal("outside edit", File.ReadAllText(Path.Combine(applied.Deployment.Path, "SKILL.md")));

        var disabled = await engine.ApplyAsync(fixture.Request(null, enabled: false));
        Assert.False(Directory.Exists(applied.Deployment.Path));
        Assert.False(Path.GetFullPath(disabled.RetainedPath!).StartsWith(Path.GetFullPath(fixture.Target) + Path.DirectorySeparatorChar,
            StringComparison.Ordinal));
        Assert.Equal("outside edit", File.ReadAllText(Path.Combine(disabled.RetainedPath!, "SKILL.md")));
        Assert.Equal("server update", File.ReadAllText(Path.Combine(fixture.Source, "SKILL.md")));
        Assert.Empty(await engine.ListAsync());
        var reenabled = await fixture.Engine().ApplyAsync(fixture.Request(next, preferLink: false));
        Assert.Equal("server update", File.ReadAllText(Path.Combine(reenabled.Deployment!.Path, "SKILL.md")));
        Assert.Equal("outside edit", File.ReadAllText(Path.Combine(disabled.RetainedPath!, "SKILL.md")));
    }

    [Fact]
    public async Task PublishedExactCopyCanAdvanceBaselineAndSurvivesRestart()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("initial");
        var initial = await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
        File.WriteAllText(Path.Combine(initial.Deployment!.Path, "SKILL.md"), "published edit");
        var published = fixture.Snapshot("published edit");
        var advanced = await fixture.Engine().ApplyAsync(fixture.Request(published, preferLink: false));
        Assert.Equal(published.RevisionId, advanced.Deployment!.AppliedRevision);
        Assert.Empty(await fixture.Engine().ScanEditsAsync());
        Assert.Single(await fixture.Engine().ListAsync());
    }

    [Fact]
    public async Task ResolvedConflictReplacesOnlyTheFrozenCopyAndRetainsItsBytes()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("original");
        var applied = await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
        var copiedFile = Path.Combine(applied.Deployment!.Path, "SKILL.md");
        File.WriteAllText(copiedFile, "conflicted edit");
        var frozen = Assert.Single(await fixture.Engine().ScanEditsAsync()).Snapshot;
        var canonical = fixture.Snapshot("canonical after resolution");
        var resolved = fixture.Request(canonical, preferLink: false) with
        {
            ResolvedDirtyManifestSha256 = frozen.ManifestSha256,
        };

        File.WriteAllText(copiedFile, "edit after resolution");
        await Assert.ThrowsAsync<DeploymentDirtyException>(() => fixture.Engine().ApplyAsync(resolved));
        Assert.Equal("edit after resolution", File.ReadAllText(copiedFile));

        File.WriteAllText(copiedFile, "conflicted edit");
        var result = await fixture.Engine().ApplyAsync(resolved);
        Assert.Equal("canonical after resolution", File.ReadAllText(copiedFile));
        Assert.Equal("conflicted edit", File.ReadAllText(Path.Combine(result.RetainedPath!, "SKILL.md")));
    }

    [Fact]
    public async Task RefusesUnmanagedAndCaseCollisionWithoutChangingBytes()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("source");
        var unmanaged = Path.Combine(fixture.Target, "example");
        Directory.CreateDirectory(unmanaged);
        File.WriteAllBytes(Path.Combine(unmanaged, "keep.bin"), [0, 255, 1]);
        await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(first)));
        Assert.Equal(new byte[] { 0, 255, 1 }, File.ReadAllBytes(Path.Combine(unmanaged, "keep.bin")));

        Directory.Move(unmanaged, Path.Combine(fixture.Target, "EXAMPLE"));
        await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(first)));
        Assert.Equal(new byte[] { 0, 255, 1 }, File.ReadAllBytes(Path.Combine(fixture.Target, "EXAMPLE", "keep.bin")));
    }

    [Fact]
    public async Task RefusesUnicodeEquivalentUnmanagedEntry()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var snapshot = fixture.Snapshot("source");
        var unmanaged = Path.Combine(fixture.Target, "e\u0301");
        Directory.CreateDirectory(unmanaged);
        File.WriteAllText(Path.Combine(unmanaged, "keep"), "unmanaged");
        await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(
            fixture.Request(snapshot) with { EntryName = "é" }));
        Assert.Equal("unmanaged", File.ReadAllText(Path.Combine(unmanaged, "keep")));
    }

    [Fact]
    public async Task LinkUsesExactSourceAndRefusesReplacement()
    {
        if (OperatingSystem.IsWindows()) return; // Fixture verifies Unix links; Windows CI covers copy fallback.
        using var fixture = new Fixture();
        var first = fixture.Snapshot("linked");
        var engine = fixture.Engine();
        var applied = await engine.ApplyAsync(fixture.Request(first));
        Assert.Equal(DeploymentMode.Link, applied.Deployment!.Mode);
        Assert.Equal("linked", File.ReadAllText(Path.Combine(applied.Deployment.Path, "SKILL.md")));

        Directory.Delete(applied.Deployment.Path);
        Directory.CreateDirectory(applied.Deployment.Path);
        File.WriteAllText(Path.Combine(applied.Deployment.Path, "SKILL.md"), "unmanaged");
        await Assert.ThrowsAsync<DeploymentOwnershipException>(() => engine.ApplyAsync(fixture.Request(null, enabled: false)));
        Assert.Equal("unmanaged", File.ReadAllText(Path.Combine(applied.Deployment.Path, "SKILL.md")));
    }

    [Fact]
    public async Task ExplicitCopyRequestReplacesAnUnchangedLink()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var snapshot = fixture.Snapshot("linked bytes");
        var engine = fixture.Engine();
        var linked = await engine.ApplyAsync(fixture.Request(snapshot));
        Assert.Equal(DeploymentMode.Link, linked.Deployment!.Mode);

        var copied = await engine.ApplyAsync(fixture.Request(snapshot, preferLink: false));
        Assert.Equal(DeploymentMode.Copy, copied.Deployment!.Mode);
        Assert.Equal("linked bytes", File.ReadAllText(Path.Combine(copied.Deployment.Path, "SKILL.md")));
        Assert.Equal(FileAttributes.None, File.GetAttributes(copied.Deployment.Path) & FileAttributes.ReparsePoint);
        Assert.Equal("linked bytes", File.ReadAllText(Path.Combine(fixture.Source, "SKILL.md")));
    }

    [Fact]
    public async Task DanglingOwnedLinkCanBeDisabledWithoutSource()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var snapshot = fixture.Snapshot("linked");
        var engine = fixture.Engine();
        var applied = await engine.ApplyAsync(fixture.Request(snapshot));
        Assert.Equal(DeploymentMode.Link, applied.Deployment!.Mode);
        Directory.Delete(fixture.Source, recursive: true);
        var disabled = await engine.ApplyAsync(fixture.Request(null, enabled: false));
        Assert.False(disabled.Enabled);
        Assert.False(File.Exists(applied.Deployment.Path));
        Assert.False(Directory.Exists(applied.Deployment.Path));
    }

    [Fact]
    public async Task RecoveryRestoresDanglingOwnedLink()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var snapshot = fixture.Snapshot("linked");
        var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
        Directory.Delete(fixture.Source, recursive: true);
        await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterDisplacement)
            .ApplyAsync(fixture.Request(null, enabled: false)));

        await fixture.Engine().RecoverAsync();
        Assert.Equal(fixture.Source, new DirectoryInfo(applied.Deployment!.Path).LinkTarget);
        Assert.Single(await fixture.Engine().ListAsync());
    }

    [Theory]
    [InlineData(DeploymentCrashPoint.AfterJournal)]
    [InlineData(DeploymentCrashPoint.AfterDisplacement)]
    [InlineData(DeploymentCrashPoint.AfterInstallation)]
    [InlineData(DeploymentCrashPoint.AfterRegistrySave)]
    public async Task RecoversInterruptedCopyUpdate(DeploymentCrashPoint point)
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("original");
        await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
        var next = fixture.Snapshot("replacement");
        await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(point).ApplyAsync(fixture.Request(next, preferLink: false)));
        var engine = fixture.Engine();
        await engine.RecoverAsync();
        var current = Assert.Single(await engine.ListAsync());
        Assert.Equal(point == DeploymentCrashPoint.AfterRegistrySave ? next.RevisionId : first.RevisionId,
            current.AppliedRevision);
        Assert.Equal(point == DeploymentCrashPoint.AfterRegistrySave ? "replacement" : "original",
            File.ReadAllText(Path.Combine(current.Path, "SKILL.md")));
    }

    [Fact]
    public async Task RecoversInterruptedCopyRenameBeforeDisplacement()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("original");
        var applied = await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
        var renamed = fixture.Request(first, preferLink: false) with { EntryName = "renamed" };
        await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterJournal)
            .ApplyAsync(renamed));

        var engine = fixture.Engine();
        await engine.RecoverAsync();
        var current = Assert.Single(await engine.ListAsync());
        Assert.Equal(applied.Deployment!.Path, current.Path);
        Assert.Equal("original", File.ReadAllText(Path.Combine(current.Path, "SKILL.md")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Target, "renamed")));
        Assert.Empty(await engine.ScanEditsAsync());
    }

    [Fact]
    public async Task RejectsTraversalAndEscapingSourceLink()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("safe");
        await Assert.ThrowsAnyAsync<Exception>(() => fixture.Engine().ApplyAsync(
            fixture.Request(first) with { EntryName = "../outside" }));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "outside")));
        if (OperatingSystem.IsWindows()) return;
        var outside = Path.Combine(fixture.Root, "outside-source");
        Directory.CreateDirectory(outside);
        var symlink = Path.Combine(fixture.Root, "source-link");
        Directory.CreateSymbolicLink(symlink, outside);
        await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(
            fixture.Request(first) with { SourceDirectory = symlink }));
    }

    [Fact]
    public async Task MissingSourceDoesNotClaimOrChangeTarget()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Snapshot("safe");
        Directory.Delete(fixture.Source, recursive: true);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => fixture.Engine().ApplyAsync(fixture.Request(snapshot)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Target));
        Assert.Empty(await fixture.Engine().ListAsync());
    }

    [Fact]
    public async Task MissingOwnedEntryDoesNotHideAnotherCopiedEdit()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("first");
        var engine = fixture.Engine();
        var firstApplied = await engine.ApplyAsync(fixture.Request(first, preferLink: false));
        var secondId = SkillId.New();
        var secondSource = Path.Combine(fixture.Root, "second-source");
        Directory.CreateDirectory(secondSource);
        File.WriteAllText(Path.Combine(secondSource, "SKILL.md"), "second");
        var second = PortableSkillSnapshot.Create(secondId, RevisionId.New(), "second",
            [new PortableSkillFile("SKILL.md", System.Text.Encoding.UTF8.GetBytes("second"))]);
        var secondApplied = await engine.ApplyAsync(new(fixture.TargetId, secondId, OperationId.New(),
            fixture.Target, "second", true, secondSource, second, PreferLink: false));
        Directory.Delete(firstApplied.Deployment!.Path, recursive: true);
        File.WriteAllText(Path.Combine(secondApplied.Deployment!.Path, "SKILL.md"), "changed");
        var scan = await engine.ScanDetailedAsync();
        Assert.Single(scan.Issues);
        Assert.Equal(first.SkillId, scan.Issues[0].Deployment.SkillId);
        Assert.Single(scan.Edits);
        Assert.Equal(secondId, scan.Edits[0].Deployment.SkillId);
    }

    [Fact]
    public async Task DisableRecoveryRestoresPreviousCopy()
    {
        using var fixture = new Fixture();
        var snapshot = fixture.Snapshot("safe");
        await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false));
        await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterDisplacement)
            .ApplyAsync(fixture.Request(null, enabled: false)));
        var engine = fixture.Engine();
        await engine.RecoverAsync();
        var active = Assert.Single(await engine.ListAsync());
        Assert.Equal("safe", File.ReadAllText(Path.Combine(active.Path, "SKILL.md")));
    }

    [Fact]
    public async Task RecoveryRefusesChangedInstalledCopyAndPreservesBothFolders()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("original");
        await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
        var next = fixture.Snapshot("replacement");
        await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterInstallation)
            .ApplyAsync(fixture.Request(next, preferLink: false)));
        var destination = Path.Combine(fixture.Target, "example");
        Directory.Delete(Path.Combine(destination, ".skillhold"), recursive: true);
        File.WriteAllText(Path.Combine(destination, "unmanaged"), "keep");
        await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().RecoverAsync());
        Assert.Equal("keep", File.ReadAllText(Path.Combine(destination, "unmanaged")));
        var retentionRoot = Assert.Single(Directory.GetDirectories(fixture.Root, ".skillhold-retained-*"));
        var retained = Assert.Single(Directory.GetDirectories(retentionRoot));
        Assert.Equal("original", File.ReadAllText(Path.Combine(retained, "SKILL.md")));
    }

    [Fact]
    public async Task RecoveryRestoresLateEditInDisplacedCopy()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("original");
        await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
        var next = fixture.Snapshot("replacement");
        await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterDisplacement)
            .ApplyAsync(fixture.Request(next, preferLink: false)));
        var retentionRoot = Assert.Single(Directory.GetDirectories(fixture.Root, ".skillhold-retained-*"));
        var retained = Assert.Single(Directory.GetDirectories(retentionRoot));
        File.WriteAllText(Path.Combine(retained, "SKILL.md"), "late edit");

        var engine = fixture.Engine();
        await engine.RecoverAsync();
        var edit = Assert.Single(await engine.ScanEditsAsync());
        Assert.Equal("late edit", System.Text.Encoding.UTF8.GetString(edit.Snapshot.GetFile("SKILL.md").Content.Span));
        Assert.Equal("late edit", File.ReadAllText(Path.Combine(fixture.Target, "example", "SKILL.md")));
    }

    [Fact]
    public async Task InterruptedStageStaysOutsideDiscoveryAndRetainsLateEdit()
    {
        using var fixture = new Fixture();
        var first = fixture.Snapshot("original");
        await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
        var next = fixture.Snapshot("replacement");
        await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterDisplacement)
            .ApplyAsync(fixture.Request(next, preferLink: false)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Target));
        var stage = Assert.Single(Directory.GetDirectories(fixture.Root, ".skillhold-stage-*"));
        File.WriteAllText(Path.Combine(stage, "SKILL.md"), "late staged edit");

        await fixture.Engine().RecoverAsync();
        Assert.Equal("original", File.ReadAllText(Path.Combine(fixture.Target, "example", "SKILL.md")));
        Assert.False(Directory.Exists(stage));
        var retainedRoot = Assert.Single(Directory.GetDirectories(fixture.Root, ".skillhold-retained-*"));
        Assert.Contains(Directory.GetDirectories(retainedRoot), path =>
            File.ReadAllText(Path.Combine(path, "SKILL.md")) == "late staged edit");
    }

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Root = Path.Combine(Path.GetTempPath(), "skillhold-deployment-" + Guid.NewGuid().ToString("N"));
            Source = Path.Combine(Root, "cache");
            Target = Path.Combine(Root, "target");
            Directory.CreateDirectory(Source);
            Directory.CreateDirectory(Target);
        }

        public string Root { get; }
        public string Source { get; }
        public string Target { get; }
        public SkillId SkillId { get; } = SkillId.New();
        public TargetId TargetId { get; } = new("codex");
        public OwnedDeploymentEngine Engine(DeploymentCrashPoint? point = null) =>
            new(Path.Combine(Root, "state"), crashPoint: point);

        public PortableSkillSnapshot Snapshot(string content)
        {
            File.WriteAllText(Path.Combine(Source, "SKILL.md"), content);
            return PortableSkillSnapshot.Create(SkillId, RevisionId.New(), "example",
                [new PortableSkillFile("SKILL.md", System.Text.Encoding.UTF8.GetBytes(content))]);
        }

        public DeploymentRequest Request(PortableSkillSnapshot? snapshot, bool enabled = true,
            bool preferLink = true) => new(TargetId, SkillId, OperationId.New(), Target, "example",
            enabled, enabled ? Source : null, snapshot, preferLink);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
