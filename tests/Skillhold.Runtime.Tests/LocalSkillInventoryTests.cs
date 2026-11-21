using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSkillInventoryTests {
	[Fact]
	public void InventoryAndImportKeepUnmanagedOriginalAndSharedCacheUntouched() {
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
		Assert.Equal(SkillScope.LocalOnly, inventory.Read(pluginEntry.SkillId).Scope);

		var imported = inventory.Import(unmanaged.SkillId, unmanaged.RevisionId!.Value, OperationId.New());
		Assert.Throws<InvalidOperationException>(() => inventory.Import(pluginEntry.SkillId, pluginEntry.RevisionId!.Value, OperationId.New()));
		Assert.NotEqual(unmanaged.SkillId, imported.SkillId);
		Assert.Equal(LocalSkillOrigin.Managed, imported.Origin);
		Assert.Equal(unmanaged.SkillId, imported.SourceDiscoveryId);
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
	public void ExternalEditChangesMetadataRevisionAndRejectsStaleEdit() {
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
	public void StaleEditPersistsCurrentRevisionForRetryAcrossRestart() {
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
	public void StaleImportPersistsCurrentUnmanagedRevisionAcrossRestart() {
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
	public void EditAndPromotionAreExplicitDurableAndIdempotent() {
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
		Assert.Equal(managed.SkillId, promotion.Snapshot.SkillId);
		Assert.Equal(new byte[] { 0, 255, 13, 10 }, promotion.Snapshot.GetFile("assets/icon.bin").Content.ToArray());
		File.WriteAllText(Path.Combine(inventory.GetSourceDirectory(managed.SkillId), "SKILL.md"), "later edit");
		var replay = fixture.Open().Promote(managed.SkillId, edited.RevisionId.Value, promoteOperation);
		Assert.Equal(promotion.Snapshot.SkillId, replay.Snapshot.SkillId);
		Assert.Equal(promotion.Snapshot.RevisionId, replay.Snapshot.RevisionId);
		Assert.Equal("local edit", System.Text.Encoding.UTF8.GetString(replay.Snapshot.GetFile("SKILL.md").Content.Span));
		Assert.Throws<InvalidOperationException>(() => fixture.Open().Promote(managed.SkillId, edited.RevisionId.Value, editOperation));
	}

	[Fact]
	public void SeparateInventoryInstancesRejectAStaleExpectedBase() {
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
	public void PromotionReplayRejectsChangedRetainedBytes() {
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

	[UnixFact]
	public void LinkedDiscoveryParentIsNotImported() {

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

	[UnixFact]
	public void LinkedSkillRootCanBeReadAndPromotedWithoutChangingTheLink() {
		using var fixture = new Fixture();
		var source = fixture.Skill("physical", "original\r\n");
		var alias = Path.Combine(Path.GetDirectoryName(source)!, "alias");
		Directory.CreateSymbolicLink(alias, source);
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(alias + Path.DirectorySeparatorChar, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		Assert.Equal(LocalSkillInventoryStatus.Available, item.Status);
		Assert.Equal("alias", item.Name);
		Assert.Null(item.Error);
		var snapshot = inventory.Read(item.SkillId);
		Assert.Equal("original\r\n"u8.ToArray(), snapshot.GetFile("SKILL.md").Content.ToArray());
		var promoted = inventory.Promote(item.SkillId, snapshot.RevisionId, OperationId.New());
		Assert.Equal("original\r\n"u8.ToArray(), promoted.Snapshot.GetFile("SKILL.md").Content.ToArray());
		Assert.Throws<PortableLibraryValidationException>(() => inventory.Edit(item.SkillId, snapshot.RevisionId, OperationId.New(), snapshot));
		Assert.Throws<PortableLibraryValidationException>(() => inventory.Delete(item.SkillId, snapshot.RevisionId, OperationId.New()));
		Assert.Equal(snapshot.RevisionId, fixture.Open().Read(item.SkillId).RevisionId);
		Assert.Equal(source, new DirectoryInfo(alias).LinkTarget);
		Assert.Equal("original\r\n", File.ReadAllText(Path.Combine(source, "SKILL.md")));
	}

	[UnixFact]
	public void LinkedInventoryStatePathsAreRejected() {
		using var fixture = new Fixture();
		var external = fixture.Skill("external", "external bytes");
		Directory.CreateSymbolicLink(fixture.LocalRoot, external);
		AssertLinkedStateRejected(fixture.Open);
		Directory.Delete(fixture.LocalRoot);
		Directory.CreateDirectory(fixture.LocalRoot);
		foreach (var name in new[] { "content", "promotions" }) {
			var path = Path.Combine(fixture.LocalRoot, name);
			if (Directory.Exists(path)) Directory.Delete(path);
			Directory.CreateSymbolicLink(path, external);
			AssertLinkedStateRejected(fixture.Open);
			Directory.Delete(path);
		}

		File.CreateSymbolicLink(Path.Combine(fixture.LocalRoot, "inventory.json"), Path.Combine(external, "SKILL.md"));
		AssertLinkedStateRejected(fixture.Open);
	}

	private static void AssertLinkedStateRejected(Func<LocalSkillInventory> open) {
		var error = Assert.Throws<PortableLibraryValidationException>(() => open());
		Assert.Equal(PortableLibraryErrorCode.Symlink, error.Code);
	}

	[UnixFact]
	public void LinkedManagedSourceCannotBeReadEditedOrPromoted() {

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

	[Fact]
	public void PersonalSkillsCanBeReadEditedAndSharedWithoutImport() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		File.WriteAllBytes(Path.Combine(source, "asset.bin"), [0, 255, 13, 10]);
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
			new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		Assert.Equal(2, item.Targets.Count);
		Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(fixture.LocalRoot, "content")));
		var current = inventory.Read(item.SkillId);
		var proposal = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), current.Name,
			[new PortableSkillFile("SKILL.md", "edited\r\n"u8.ToArray()), current.GetFile("asset.bin")], SkillScope.LocalOnly);
		var operation = OperationId.New();
		var edited = inventory.Save(item.SkillId, item.RevisionId!.Value, operation, proposal);
		Assert.Equal(source, inventory.GetSourceDirectory(item.SkillId));
		Assert.Equal("edited\r\n", File.ReadAllText(Path.Combine(source, "SKILL.md")));
		Assert.Equal(new byte[] { 0, 255, 13, 10 }, File.ReadAllBytes(Path.Combine(source, "asset.bin")));
		Assert.Equal(edited.RevisionId, fixture.Open().Save(item.SkillId, item.RevisionId.Value, operation, proposal).RevisionId);
		var promotion = inventory.PreparePromotion(item.SkillId, edited.RevisionId!.Value, OperationId.New());
		Assert.Equal(item.SkillId, promotion.Snapshot.SkillId);
		Assert.Equal(SkillScope.Shared, promotion.Snapshot.Scope);
	}

	[Theory]
	[InlineData(LocalSkillOrigin.System)]
	[InlineData(LocalSkillOrigin.PluginManaged)]
	public void ReadonlySourcesRejectEditAndSharing(LocalSkillOrigin origin) {
		using var fixture = new Fixture();
		var source = fixture.Skill("readonly", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("codex"), origin),
		]));
		var snapshot = inventory.Read(item.SkillId);
		Assert.Throws<InvalidOperationException>(() => inventory.Save(item.SkillId, item.RevisionId!.Value, OperationId.New(), snapshot));
		Assert.Throws<InvalidOperationException>(() => inventory.PreparePromotion(item.SkillId, item.RevisionId!.Value, OperationId.New()));
		Assert.Throws<InvalidOperationException>(() => inventory.Delete(item.SkillId, item.RevisionId!.Value, OperationId.New()));
		Assert.Throws<InvalidOperationException>(() => inventory.Import(item.SkillId, item.RevisionId!.Value, OperationId.New()));
		Assert.Equal("original", File.ReadAllText(Path.Combine(source, "SKILL.md")));
	}

	[Fact]
	public void InterruptedPersonalSaveResumesAndRejectsInterveningEdits() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var proposed = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), item.Name,
			[new PortableSkillFile("SKILL.md", "updated"u8.ToArray()), new PortableSkillFile("zz.bin", [42])], SkillScope.LocalOnly);
		Directory.CreateDirectory(Path.Combine(source, "zz.bin"));
		var operation = OperationId.New();
		AssertBlockedSave(() => inventory.Save(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Assert.Equal("updated", File.ReadAllText(Path.Combine(source, "SKILL.md")));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		File.WriteAllText(Path.Combine(source, "SKILL.md"), "external");
		Assert.Throws<LocalSkillRevisionConflictException>(() => fixture.Open().Save(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Assert.Equal("external", File.ReadAllText(Path.Combine(source, "SKILL.md")));
		File.WriteAllText(Path.Combine(source, "SKILL.md"), "updated");
		var saved = fixture.Open().Save(item.SkillId, item.RevisionId!.Value, operation, proposed);
		Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(Path.Combine(source, "zz.bin")));
		Assert.Equal(saved.RevisionId, fixture.Open().Read(item.SkillId).RevisionId);
	}

	[UnixFact]
	public void PhysicalDiscoveryAliasesAreDeduplicatedWithoutEditingThroughLinks() {
		using var fixture = new Fixture();
		var source = fixture.Skill("physical", "original");
		var alias = Path.Combine(Path.GetDirectoryName(source)!, "alias");
		Directory.CreateSymbolicLink(alias, source);
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(alias, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		Assert.Equal(LocalSkillInventoryStatus.Available, item.Status);
		Assert.Equal(source, item.Directory);
		Assert.Equal(2, item.Targets.Count);
		Assert.Equal("original", System.Text.Encoding.UTF8.GetString(inventory.Read(item.SkillId).GetFile("SKILL.md").Content.Span));
	}

	[Fact]
	public void DeleteRetainsCompleteBytesAndReplaysAfterRestart() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original\r\n");
		File.WriteAllBytes(Path.Combine(source, ".asset"), [0, 255, 13, 10]);
		Directory.CreateDirectory(Path.Combine(source, ".skillhold"));
		File.WriteAllText(Path.Combine(source, ".skillhold", "personal.txt"), "supporting file");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var operation = OperationId.New();
		var deleted = inventory.Delete(item.SkillId, item.RevisionId!.Value, operation);
		Assert.Equal(LocalSkillInventoryStatus.Missing, deleted.Status);
		Assert.False(Directory.Exists(source));
		var retained = Path.Combine(fixture.LocalRoot, "deletions", operation.ToString());
		Assert.Equal("original\r\n", File.ReadAllText(Path.Combine(retained, "SKILL.md")));
		Assert.Equal(new byte[] { 0, 255, 13, 10 }, File.ReadAllBytes(Path.Combine(retained, ".asset")));
		Assert.Equal("supporting file", File.ReadAllText(Path.Combine(retained, ".skillhold", "personal.txt")));
		Assert.Equal(deleted.RevisionId, fixture.Open().Delete(item.SkillId, item.RevisionId.Value, operation).RevisionId);
		Assert.Equal(LocalSkillInventoryStatus.Missing, fixture.Open().Refresh(item.SkillId).Status);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void FailedDeleteLeavesUntouchedPersonalSourceReadableAndEditable(bool interrupted) {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original\r\n");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var operation = OperationId.New();
		// A file blocking the retirement parent makes Directory.CreateDirectory fail on every OS.
		File.WriteAllText(Path.Combine(fixture.LocalRoot, "deletions"), "blocking file");
		if (interrupted) {
			var indexPath = Path.Combine(fixture.LocalRoot, "inventory.json");
			var index = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(indexPath))!;
			var entry = index["entries"]!.AsObject().Single().Value!;
			entry["status"] = (int)LocalSkillInventoryStatus.Invalid;
			entry["pendingDeletion"] = System.Text.Json.JsonSerializer.SerializeToNode(new {
				operationId = operation.ToString(),
				signature = $"delete:{item.SkillId}:{item.RevisionId!.Value}"
			});
			File.WriteAllText(indexPath, index.ToJsonString());
		} else {
			Assert.Throws<IOException>(() => inventory.Delete(item.SkillId, item.RevisionId!.Value, operation));
			Assert.Equal(LocalSkillInventoryStatus.Available, inventory.Refresh(item.SkillId).Status);
		}
		AssertFailedDeletionStillEditable(fixture.Open(), item, source);
		Assert.Equal("blocking file", File.ReadAllText(Path.Combine(fixture.LocalRoot, "deletions")));
	}

	[Fact]
	public void CrossFilesystemDeleteFailureLeavesOriginalBytesAndModesAndAllowsEditingAfterRestart() {
		if (!OperatingSystem.IsLinux() || !Directory.Exists("/dev/shm")) return;
		using var fixture = new Fixture();
		var source = Path.Combine("/dev/shm", "skillhold-delete-test-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(source);
		try {
			File.WriteAllText(Path.Combine(source, "SKILL.md"), "original\r\n");
			File.WriteAllBytes(Path.Combine(source, "asset.bin"), [0, 255, 13, 10]);
			var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead;
			File.SetUnixFileMode(Path.Combine(source, "asset.bin"), mode);
			var inventory = fixture.Open();
			var item = Assert.Single(inventory.List([
				new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
			]));
			var operation = OperationId.New();
			Assert.Throws<IOException>(() => inventory.Delete(item.SkillId, item.RevisionId!.Value, operation));
			Assert.False(Path.Exists(Path.Combine(fixture.LocalRoot, "deletions", operation.ToString())));
			Assert.Equal(new byte[] { 0, 255, 13, 10 }, File.ReadAllBytes(Path.Combine(source, "asset.bin")));
			Assert.Equal(mode, File.GetUnixFileMode(Path.Combine(source, "asset.bin")));
			Assert.Equal(LocalSkillInventoryStatus.Available, inventory.Refresh(item.SkillId).Status);
			AssertFailedDeletionStillEditable(fixture.Open(), item, source);
			Assert.Equal(new byte[] { 0, 255, 13, 10 }, File.ReadAllBytes(Path.Combine(source, "asset.bin")));
		} finally {
			Directory.Delete(source, recursive: true);
		}
	}

	private static void AssertFailedDeletionStillEditable(LocalSkillInventory inventory, LocalSkillInventoryItem item, string source) {
		var refreshed = inventory.Refresh(item.SkillId);
		Assert.Equal(LocalSkillInventoryStatus.Available, refreshed.Status);
		Assert.Null(refreshed.Error);
		Assert.Equal(item.RevisionId, refreshed.RevisionId);
		var current = inventory.Read(item.SkillId);
		Assert.Equal("original\r\n", System.Text.Encoding.UTF8.GetString(current.GetFile("SKILL.md").Content.Span));
		var proposal = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), current.Name,
			current.Files.Where(file => file.RelativePath != "SKILL.md")
				.Append(new PortableSkillFile("SKILL.md", "edited\r\n"u8.ToArray())), SkillScope.LocalOnly);
		Assert.Equal(LocalSkillInventoryStatus.Available,
			inventory.Edit(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposal).Status);
		Assert.Equal("edited\r\n", File.ReadAllText(Path.Combine(source, "SKILL.md")));
	}

	[Fact]
	public void DeleteRejectsStaleRevisionAndPreservesExternalBytes() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		File.WriteAllText(Path.Combine(source, "SKILL.md"), "external");
		Assert.Throws<LocalSkillRevisionConflictException>(() => inventory.Delete(item.SkillId, item.RevisionId!.Value, OperationId.New()));
		Assert.Equal("external", File.ReadAllText(Path.Combine(source, "SKILL.md")));
	}

	[Fact]
	public void DiscoveryIdentitiesAreDeviceLocalAndStableAcrossRestart() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		LocalSkillDiscovery[] discoveries = [
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		];
		var first = Assert.Single(fixture.Open().List(discoveries));
		var otherRoot = Path.Combine(Path.GetDirectoryName(fixture.LocalRoot)!, "another-device");
		var second = Assert.Single(new LocalSkillInventory(otherRoot).List(discoveries));
		Assert.NotEqual(first.SkillId, second.SkillId);
		Assert.Equal(first.SkillId, Assert.Single(fixture.Open().List(discoveries)).SkillId);
		Assert.Equal(second.SkillId, Assert.Single(new LocalSkillInventory(otherRoot).List(discoveries)).SkillId);
	}

	[Fact]
	public void RestartRecoversPersonalSaveWithoutTheBrowserRequest() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var proposed = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), "new-name",
			[new PortableSkillFile("SKILL.md", "updated"u8.ToArray()), new PortableSkillFile("zz.bin", [42])], SkillScope.LocalOnly);
		Directory.CreateDirectory(Path.Combine(source, "zz.bin"));
		var operation = OperationId.New();
		AssertBlockedSave(() => inventory.Save(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		var restarted = fixture.Open();
		var recovered = restarted.Read(item.SkillId);
		Assert.Equal("new-name", recovered.Name);
		Assert.Equal(new byte[] { 42 }, recovered.GetFile("zz.bin").Content.ToArray());
		Assert.Equal(recovered.RevisionId, restarted.Save(item.SkillId, item.RevisionId!.Value, operation, proposed).RevisionId);
		Assert.DoesNotContain("updated", File.ReadAllText(Path.Combine(fixture.LocalRoot, "inventory.json")), StringComparison.Ordinal);
	}

	[Fact]
	public void ReadRecoversPendingPersonalSaveWithoutItsOriginalRequest() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var proposed = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), item.Name,
			[new PortableSkillFile("SKILL.md", "updated"u8.ToArray()), new PortableSkillFile("zz.bin", [42])], SkillScope.LocalOnly);
		Directory.CreateDirectory(Path.Combine(source, "zz.bin"));
		AssertBlockedSave(() => inventory.Save(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposed));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		Assert.Equal(new byte[] { 42 }, inventory.Read(item.SkillId).GetFile("zz.bin").Content.ToArray());
	}

	[Fact]
	public void RestartCompletesDeleteInterruptedAfterTheDirectoryMove() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var operation = OperationId.New();
		var result = inventory.Delete(item.SkillId, item.RevisionId!.Value, operation);
		// Recreate the durable journal state at the point after rename and before receipt publication.
		var indexPath = Path.Combine(fixture.LocalRoot, "inventory.json");
		var index = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(indexPath))!;
		index["operations"]!.AsObject().Remove(operation.ToString());
		var entry = index["entries"]!.AsObject().Single().Value!;
		entry["revisionId"] = item.RevisionId.Value.ToString();
		entry["status"] = (int)LocalSkillInventoryStatus.Invalid;
		entry["pendingDeletion"] = System.Text.Json.JsonSerializer.SerializeToNode(new {
			operationId = operation.ToString(),
			signature = $"delete:{item.SkillId}:{item.RevisionId.Value}"
		});
		File.WriteAllText(indexPath, index.ToJsonString());
		var restarted = fixture.Open();
		Assert.Equal(LocalSkillInventoryStatus.Missing, restarted.Refresh(item.SkillId).Status);
		Assert.Equal(result.RevisionId, restarted.Delete(item.SkillId, item.RevisionId.Value, operation).RevisionId);
		Assert.Equal("original", File.ReadAllText(Path.Combine(fixture.LocalRoot, "deletions", operation.ToString(), "SKILL.md")));
	}

	[Fact]
	public void LegacyPromotionProvenanceReadsOnlyStrictRecordedDifferentIdentities() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		inventory.PreparePromotion(item.SkillId, item.RevisionId!.Value, OperationId.New());
		Assert.Empty(inventory.ListLegacyPromotions());
		var sharedId = SkillId.New();
		var indexPath = Path.Combine(fixture.LocalRoot, "inventory.json");
		var index = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(indexPath))!;
		var operations = index["operations"]!.AsObject();
		operations[OperationId.New().ToString()] = System.Text.Json.JsonSerializer.SerializeToNode(new {
			signature = $"promote:{item.SkillId}:{item.RevisionId.Value}",
			resultSkillId = sharedId.ToString(),
			resultRevisionId = RevisionId.New().ToString(),
			resultName = item.Name
		});
		operations[OperationId.New().ToString()] = System.Text.Json.JsonSerializer.SerializeToNode(new {
			signature = $"promote:{item.SkillId}:invalid-revision",
			resultSkillId = SkillId.New().ToString(),
			resultRevisionId = RevisionId.New().ToString(),
			resultName = item.Name
		});
		File.WriteAllText(indexPath, index.ToJsonString());
		// The metadata query does not need access to the personal or frozen content.
		Directory.Move(source, source + "-unavailable");
		Directory.Delete(Path.Combine(fixture.LocalRoot, "promotions"), recursive: true);
		var provenance = Assert.Single(fixture.Open().ListLegacyPromotions());
		Assert.Equal(item.SkillId, provenance.LocalSkillId);
		Assert.Equal(sharedId, provenance.SharedSkillId);
		Assert.Equal("original", File.ReadAllText(Path.Combine(source + "-unavailable", "SKILL.md")));
	}

	[Theory]
	[InlineData(false, false, false)]
	[InlineData(true, false, false)]
	[InlineData(false, true, false)]
	[InlineData(true, true, false)]
	[InlineData(false, false, true)]
	[InlineData(true, false, true)]
	public void StructuralSaveRecoversAndPreservesInterveningEdits(bool directoryToFile, bool externalEdit, bool interruptedAfterRemoval) {
		using var fixture = new Fixture();
		var source = fixture.Skill("structural", "original");
		var oldPath = directoryToFile ? "assets/nested/old.bin" : "assets";
		var newPath = directoryToFile ? "assets" : "assets/nested/new.bin";
		Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source, oldPath))!);
		File.WriteAllBytes(Path.Combine(source, oldPath), [0, 255, 13, 10]);
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var proposed = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), item.Name,
			[new PortableSkillFile("SKILL.md", "updated"u8.ToArray()),
			 new PortableSkillFile(newPath, [255, 0, 10, 13], !OperatingSystem.IsWindows()), new PortableSkillFile("zz.bin", [42])], SkillScope.LocalOnly);
		Directory.CreateDirectory(Path.Combine(source, "zz.bin"));
		var operation = OperationId.New();
		AssertBlockedSave(() => inventory.Save(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Assert.Equal(new byte[] { 255, 0, 10, 13 }, File.ReadAllBytes(Path.Combine(source, newPath)));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		if (externalEdit) {
			File.WriteAllBytes(Path.Combine(source, newPath), [99]);
			Assert.Throws<LocalSkillRevisionConflictException>(() => fixture.Open().Save(item.SkillId, item.RevisionId!.Value, operation, proposed));
			Assert.Equal(new byte[] { 99 }, File.ReadAllBytes(Path.Combine(source, newPath)));
			File.WriteAllBytes(Path.Combine(source, newPath), [255, 0, 10, 13]);
		}
		if (interruptedAfterRemoval) {
			// Recreate the durable filesystem state after deleting obsolete files,
			// before publishing their replacement. No old file remains to scan.
			if (directoryToFile) {
				File.Delete(Path.Combine(source, newPath));
				Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(source, oldPath))!);
			} else {
				Directory.Delete(Path.Combine(source, "assets"), recursive: true);
			}
		}
		var recovered = fixture.Open().Read(item.SkillId);
		Assert.Equal(recovered.RevisionId, fixture.Open().Save(item.SkillId, item.RevisionId!.Value, operation, proposed).RevisionId);
		Assert.Equal(new byte[] { 255, 0, 10, 13 }, recovered.GetFile(newPath).Content.ToArray());
		if (!OperatingSystem.IsWindows()) Assert.True(recovered.GetFile(newPath).IsExecutable);
		Assert.Equal(new byte[] { 42 }, recovered.GetFile("zz.bin").Content.ToArray());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void PersonalSaveSupportsLongFilenamesAndExactBytes(bool changeLongFile) {
		using var fixture = new Fixture();
		var source = fixture.Skill("long-name", "original");
		var name = new string('a', 224);
		File.WriteAllBytes(Path.Combine(source, name), [0, 255, 13, 10]);
		if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(Path.Combine(source, name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var current = inventory.Read(item.SkillId);
		var bytes = changeLongFile ? new byte[] { 255, 0, 10, 13, 128 } : current.GetFile(name).Content.ToArray();
		var proposed = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), item.Name,
			[new PortableSkillFile("SKILL.md", "updated"u8.ToArray()), new PortableSkillFile(name, bytes, !OperatingSystem.IsWindows())], SkillScope.LocalOnly);
		var saved = inventory.Save(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposed);
		Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(source, name)));
		Assert.Equal(saved.RevisionId, fixture.Open().Read(item.SkillId).RevisionId);
		if (!OperatingSystem.IsWindows()) Assert.True((File.GetUnixFileMode(Path.Combine(source, name)) & UnixFileMode.UserExecute) != 0);
		Assert.Equal(2, Directory.GetFiles(source).Length);
	}

	[Fact]
	public void InterruptedPersonalSavePreservesExternalDeletion() {
		using var fixture = new Fixture();
		var source = fixture.Skill("external-deletion", "original");
		File.WriteAllBytes(Path.Combine(source, "asset.bin"), [0, 255, 13, 10]);
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var proposed = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), item.Name,
			[new PortableSkillFile("SKILL.md", "updated"u8.ToArray()), new PortableSkillFile("asset.bin", [42]),
			 new PortableSkillFile("zz.bin", [99])], SkillScope.LocalOnly);
		Directory.CreateDirectory(Path.Combine(source, "zz.bin"));
		var operation = OperationId.New();
		AssertBlockedSave(() => inventory.Save(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		File.Delete(Path.Combine(source, "asset.bin"));
		Assert.Throws<LocalSkillRevisionConflictException>(() => fixture.Open().Save(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Assert.False(File.Exists(Path.Combine(source, "asset.bin")));
		Assert.False(File.Exists(Path.Combine(source, "zz.bin")));
		Assert.Equal("updated", File.ReadAllText(Path.Combine(source, "SKILL.md")));
	}

	private static void AssertBlockedSave(Action save) =>
		Assert.True(Record.Exception(save) is IOException or UnauthorizedAccessException);

	private sealed class Fixture : IDisposable {
		private readonly string root = Path.Combine(Path.GetTempPath(), "skillhold-local-fixture-" + Guid.NewGuid().ToString("N"));
		public string LocalRoot => Path.Combine(root, "local-only");

		public Fixture() => Directory.CreateDirectory(root);
		public LocalSkillInventory Open() => new(LocalRoot);

		public string Skill(string name, string contents) {
			var path = Path.Combine(root, name);
			Directory.CreateDirectory(path);
			File.WriteAllText(Path.Combine(path, "SKILL.md"), contents);
			return path;
		}

		public void Dispose() {
			try { Directory.Delete(root, recursive: true); } catch (DirectoryNotFoundException) { } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
	}
}