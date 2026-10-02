using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSkillInventoryTests
{
    [Fact]
    public void InventoryAndImportKeepUnmanagedOriginalAndSharedCacheUntouched()
    {
        using var fixture = new Fixture();
        var original = fixture.Skill("unmanaged", "original");
        var plugin = fixture.Skill("plugin", "plugin bytes");
        var shared = fixture.Skill("shared-cache", "shared bytes");
        var inventory = fixture.Open();
        var entries = inventory.List([
            new LocalSkillDiscovery(original, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
            new LocalSkillDiscovery(plugin, new TargetId("claude-code"), LocalSkillOrigin.PluginManaged),
        ]);
        var unmanaged = Assert.Single(entries, item => item.Origin == LocalSkillOrigin.PersonalUnmanaged);
        var pluginEntry = Assert.Single(entries, item => item.Origin == LocalSkillOrigin.PluginManaged);
        Assert.Equal(LocalSkillInventoryStatus.Available, pluginEntry.Status);
        Assert.Throws<InvalidOperationException>(() => inventory.Read(pluginEntry.SkillId));

        var imported = inventory.Import(unmanaged.SkillId, unmanaged.RevisionId!.Value, OperationId.New());
        var importedPlugin = inventory.Import(pluginEntry.SkillId, pluginEntry.RevisionId!.Value, OperationId.New());
        Assert.NotEqual(unmanaged.SkillId, imported.SkillId);
        Assert.Equal(LocalSkillOrigin.Managed, imported.Origin);
        Assert.Equal(unmanaged.SkillId, imported.SourceDiscoveryId);
        Assert.Equal(pluginEntry.SkillId, importedPlugin.SourceDiscoveryId);
        Assert.Equal(LocalSkillOrigin.Managed, importedPlugin.Origin);
        Assert.Equal(SkillScope.LocalOnly, inventory.Read(imported.SkillId).Scope);
        Assert.Equal("original", File.ReadAllText(Path.Combine(original, "SKILL.md")));
        Assert.Equal("plugin bytes", File.ReadAllText(Path.Combine(plugin, "SKILL.md")));
        Assert.Equal("shared bytes", File.ReadAllText(Path.Combine(shared, "SKILL.md")));
        Assert.StartsWith(fixture.LocalRoot, inventory.GetSourceDirectory(imported.SkillId), StringComparison.Ordinal);

        var restarted = fixture.Open();
        var same = Assert.Single(restarted.List([
            new LocalSkillDiscovery(original, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]), item => item.SkillId == unmanaged.SkillId);
        Assert.Equal(unmanaged.RevisionId, same.RevisionId);
        Assert.Equal(imported.RevisionId, restarted.Refresh(imported.SkillId).RevisionId);
        Assert.Equal(unmanaged.SkillId, restarted.Refresh(imported.SkillId).SourceDiscoveryId);
        Assert.Equal(LocalSkillInventoryStatus.Available, same.Status);
    }

    [Fact]
    public void ExternalEditChangesMetadataRevisionAndRejectsStaleEdit()
    {
        using var fixture = new Fixture();
        var source = fixture.Skill("source", "first");
        var inventory = fixture.Open();
        var discovered = Assert.Single(inventory.List([
            new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]));
        var managed = inventory.Import(discovered.SkillId, discovered.RevisionId!.Value, OperationId.New());
        var old = managed.RevisionId!.Value;
        File.WriteAllText(Path.Combine(inventory.GetSourceDirectory(managed.SkillId), "SKILL.md"), "outside edit");
        var refreshed = inventory.Refresh(managed.SkillId);
        Assert.NotEqual(old, refreshed.RevisionId);
        Assert.Equal("outside edit", System.Text.Encoding.UTF8.GetString(inventory.Read(managed.SkillId).GetFile("SKILL.md").Content.Span));
        var proposal = PortableSkillSnapshot.Create(managed.SkillId, RevisionId.New(), "edited", [
            new PortableSkillFile("SKILL.md", "remote edit"u8.ToArray()),
        ], SkillScope.LocalOnly);
        var conflict = Assert.Throws<LocalSkillRevisionConflictException>(() =>
            inventory.Edit(managed.SkillId, old, OperationId.New(), proposal));
        Assert.Equal(refreshed.RevisionId, conflict.CurrentRevision);
        Assert.Equal("outside edit", System.Text.Encoding.UTF8.GetString(inventory.Read(managed.SkillId).GetFile("SKILL.md").Content.Span));
    }

    [Fact]
    public void StaleEditPersistsCurrentRevisionForRetryAcrossRestart()
    {
        using var fixture = new Fixture();
        var source = fixture.Skill("source", "first");
        var inventory = fixture.Open();
        var discovered = Assert.Single(inventory.List([
            new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]));
        var managed = inventory.Import(discovered.SkillId, discovered.RevisionId!.Value, OperationId.New());
        File.WriteAllText(Path.Combine(inventory.GetSourceDirectory(managed.SkillId), "SKILL.md"), "external edit");
        var proposal = PortableSkillSnapshot.Create(managed.SkillId, RevisionId.New(), "source", [
            new PortableSkillFile("SKILL.md", "owner edit"u8.ToArray()),
        ], SkillScope.LocalOnly);

        var conflict = Assert.Throws<LocalSkillRevisionConflictException>(() =>
            inventory.Edit(managed.SkillId, managed.RevisionId!.Value, OperationId.New(), proposal));
        var restarted = fixture.Open();
        Assert.Equal(conflict.CurrentRevision, restarted.Refresh(managed.SkillId).RevisionId);
        var edited = restarted.Edit(managed.SkillId, conflict.CurrentRevision!.Value, OperationId.New(), proposal);
        Assert.NotEqual(conflict.CurrentRevision, edited.RevisionId);
        Assert.Equal("owner edit", System.Text.Encoding.UTF8.GetString(
            restarted.Read(managed.SkillId).GetFile("SKILL.md").Content.Span));
    }

    [Fact]
    public void StaleImportPersistsCurrentUnmanagedRevisionAcrossRestart()
    {
        using var fixture = new Fixture();
        var source = fixture.Skill("source", "first");
        var inventory = fixture.Open();
        var discovered = Assert.Single(inventory.List([
            new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]));
        File.WriteAllText(Path.Combine(source, "SKILL.md"), "later");

        var conflict = Assert.Throws<LocalSkillRevisionConflictException>(() =>
            inventory.Import(discovered.SkillId, discovered.RevisionId!.Value, OperationId.New()));
        var restarted = fixture.Open();
        var current = Assert.Single(restarted.List([
            new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]), item => item.SkillId == discovered.SkillId);
        Assert.Equal(conflict.CurrentRevision, current.RevisionId);
        var imported = restarted.Import(discovered.SkillId, current.RevisionId!.Value, OperationId.New());
        Assert.Equal("later", System.Text.Encoding.UTF8.GetString(
            restarted.Read(imported.SkillId).GetFile("SKILL.md").Content.Span));
    }

    [Fact]
    public void EditAndPromotionAreExplicitDurableAndIdempotent()
    {
        using var fixture = new Fixture();
        var source = fixture.Skill("source", "original");
        var inventory = fixture.Open();
        var discovered = Assert.Single(inventory.List([
            new LocalSkillDiscovery(source, new TargetId("cursor"), LocalSkillOrigin.PersonalUnmanaged),
        ]));
        var importOperation = OperationId.New();
        var managed = inventory.Import(discovered.SkillId, discovered.RevisionId!.Value, importOperation);
        Assert.Equal(managed.SkillId, fixture.Open().Import(discovered.SkillId, discovered.RevisionId!.Value, importOperation).SkillId);

        var snapshot = PortableSkillSnapshot.Create(managed.SkillId, RevisionId.New(), "renamed", [
            new PortableSkillFile("SKILL.md", "local edit"u8.ToArray()),
            new PortableSkillFile("assets/icon.bin", [0, 255, 13, 10]),
        ], SkillScope.LocalOnly);
        var editOperation = OperationId.New();
        var edited = inventory.Edit(managed.SkillId, managed.RevisionId!.Value, editOperation, snapshot);
        Assert.Equal(edited.RevisionId, fixture.Open().Edit(managed.SkillId, managed.RevisionId!.Value, editOperation, snapshot).RevisionId);
        Assert.Equal("original", File.ReadAllText(Path.Combine(source, "SKILL.md")));
        Assert.Equal(new byte[] { 0, 255, 13, 10 }, inventory.Read(managed.SkillId).GetFile("assets/icon.bin").Content.ToArray());
        Assert.DoesNotContain("local edit", File.ReadAllText(Path.Combine(fixture.LocalRoot, "inventory.json")), StringComparison.Ordinal);

        var promoteOperation = OperationId.New();
        var promotion = inventory.Promote(managed.SkillId, edited.RevisionId!.Value, promoteOperation);
        Assert.Equal(SkillScope.Shared, promotion.Snapshot.Scope);
        Assert.NotEqual(managed.SkillId, promotion.Snapshot.SkillId);
        Assert.Equal(new byte[] { 0, 255, 13, 10 }, promotion.Snapshot.GetFile("assets/icon.bin").Content.ToArray());
        File.WriteAllText(Path.Combine(inventory.GetSourceDirectory(managed.SkillId), "SKILL.md"), "later edit");
        var replay = fixture.Open().Promote(managed.SkillId, edited.RevisionId.Value, promoteOperation);
        Assert.Equal(promotion.Snapshot.SkillId, replay.Snapshot.SkillId);
        Assert.Equal(promotion.Snapshot.RevisionId, replay.Snapshot.RevisionId);
        Assert.Equal("local edit", System.Text.Encoding.UTF8.GetString(replay.Snapshot.GetFile("SKILL.md").Content.Span));
        Assert.Throws<InvalidOperationException>(() => fixture.Open().Promote(managed.SkillId, edited.RevisionId.Value, editOperation));
    }

    [Fact]
    public void SeparateInventoryInstancesRejectAStaleExpectedBase()
    {
        using var fixture = new Fixture();
        var source = fixture.Skill("source", "original");
        var first = fixture.Open();
        var found = Assert.Single(first.List([
            new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]));
        var managed = first.Import(found.SkillId, found.RevisionId!.Value, OperationId.New());
        var second = fixture.Open();
        var proposal = PortableSkillSnapshot.Create(managed.SkillId, RevisionId.New(), "source", [
            new PortableSkillFile("SKILL.md", "first edit"u8.ToArray()),
        ], SkillScope.LocalOnly);
        var updated = first.Edit(managed.SkillId, managed.RevisionId!.Value, OperationId.New(), proposal);
        var conflict = Assert.Throws<LocalSkillRevisionConflictException>(() =>
            second.Edit(managed.SkillId, managed.RevisionId.Value, OperationId.New(), proposal));
        Assert.Equal(updated.RevisionId, conflict.CurrentRevision);
    }

    [Fact]
    public void PromotionReplayRejectsChangedRetainedBytes()
    {
        using var fixture = new Fixture();
        var source = fixture.Skill("source", "original");
        var inventory = fixture.Open();
        var discovered = Assert.Single(inventory.List([
            new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]));
        var managed = inventory.Import(discovered.SkillId, discovered.RevisionId!.Value, OperationId.New());
        var operation = OperationId.New();
        var original = inventory.Promote(managed.SkillId, managed.RevisionId!.Value, operation);
        var retained = Path.Combine(fixture.LocalRoot, "promotions", operation.ToString(), "SKILL.md");
        File.WriteAllText(retained, "changed retained bytes");

        Assert.Throws<InvalidDataException>(() => fixture.Open().Promote(
            managed.SkillId, managed.RevisionId.Value, operation));
        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(original.Snapshot.GetFile("SKILL.md").Content.Span));
        Assert.Equal("original", System.Text.Encoding.UTF8.GetString(inventory.Read(managed.SkillId).GetFile("SKILL.md").Content.Span));
    }

    [Fact]
    public void LinkedDiscoveryParentIsNotImported()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using var fixture = new Fixture();
        var source = fixture.Skill("source", "original");
        var alias = Path.Combine(Path.GetDirectoryName(source)!, "alias");
        Directory.CreateSymbolicLink(alias, Path.GetDirectoryName(source)!);
        var inventory = fixture.Open();
        var entry = Assert.Single(inventory.List([
            new LocalSkillDiscovery(Path.Combine(alias, "source"), new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]));
        Assert.Equal(LocalSkillInventoryStatus.Invalid, entry.Status);
        Assert.Throws<LocalSkillRevisionConflictException>(() =>
            inventory.Import(entry.SkillId, RevisionId.New(), OperationId.New()));
        Assert.Equal("original", File.ReadAllText(Path.Combine(source, "SKILL.md")));
    }

    [Fact]
    public void LinkedManagedSourceCannotBeReadEditedOrPromoted()
    {
        if (OperatingSystem.IsWindows()) return;

        using var fixture = new Fixture();
        var source = fixture.Skill("source", "original");
        var external = fixture.Skill("external", "external bytes");
        var inventory = fixture.Open();
        var discovered = Assert.Single(inventory.List([
            new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
        ]));
        var managed = inventory.Import(discovered.SkillId, discovered.RevisionId!.Value, OperationId.New());
        var managedPath = inventory.GetSourceDirectory(managed.SkillId);
        Directory.Move(managedPath, managedPath + ".retained");
        Directory.CreateSymbolicLink(managedPath, external);

        Assert.Equal(LocalSkillInventoryStatus.Invalid, inventory.Refresh(managed.SkillId).Status);
        Assert.Throws<InvalidOperationException>(() => inventory.Read(managed.SkillId));
        Assert.Throws<LocalSkillRevisionConflictException>(() =>
            inventory.Promote(managed.SkillId, managed.RevisionId!.Value, OperationId.New()));
        Assert.Equal("external bytes", File.ReadAllText(Path.Combine(external, "SKILL.md")));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "skillhold-local-fixture-" + Guid.NewGuid().ToString("N"));
        public string LocalRoot => Path.Combine(root, "local-only");

        public Fixture() => Directory.CreateDirectory(root);
        public LocalSkillInventory Open() => new(LocalRoot);

        public string Skill(string name, string contents)
        {
            var path = Path.Combine(root, name);
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "SKILL.md"), contents);
            return path;
        }

        public void Dispose()
        {
            try { Directory.Delete(root, recursive: true); }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
