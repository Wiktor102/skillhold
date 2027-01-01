using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSkillInventoryTests {
	[Fact]
	public void ExternalEditChangesMetadataRevisionAndRejectsStaleEdit() {
		using var fixture = new Fixture();
		var source = fixture.Skill("source", "first");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var old = item.RevisionId!.Value;
		File.WriteAllText(Path.Combine(source, "SKILL.md"), "outside edit");
		var refreshed = inventory.Refresh(item.SkillId);
		Assert.NotEqual(old, refreshed.RevisionId);
		Assert.Equal("outside edit", System.Text.Encoding.UTF8.GetString(inventory.Read(item.SkillId).GetFile("SKILL.md").Content.Span));
		var proposal = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), "edited", [
			new PortableSkillFile("SKILL.md", "remote edit"u8.ToArray()),
		], SkillScope.LocalOnly);
		var conflict = Assert.Throws<LocalSkillRevisionConflictException>(() =>
			inventory.Edit(item.SkillId, old, OperationId.New(), proposal));
		Assert.Equal(refreshed.RevisionId, conflict.CurrentRevision);
		Assert.Equal("outside edit", System.Text.Encoding.UTF8.GetString(inventory.Read(item.SkillId).GetFile("SKILL.md").Content.Span));
	}

	[Fact]
	public void StaleEditPersistsCurrentRevisionForRetryAcrossRestart() {
		using var fixture = new Fixture();
		var source = fixture.Skill("source", "first");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		File.WriteAllText(Path.Combine(source, "SKILL.md"), "external edit");
		var proposal = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), "source", [
			new PortableSkillFile("SKILL.md", "owner edit"u8.ToArray()),
		], SkillScope.LocalOnly);

		var conflict = Assert.Throws<LocalSkillRevisionConflictException>(() =>
			inventory.Edit(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposal));
		var restarted = fixture.Open();
		Assert.Equal(conflict.CurrentRevision, restarted.Refresh(item.SkillId).RevisionId);
		var edited = restarted.Edit(item.SkillId, conflict.CurrentRevision!.Value, OperationId.New(), proposal);
		Assert.NotEqual(conflict.CurrentRevision, edited.RevisionId);
		Assert.Equal("owner edit", System.Text.Encoding.UTF8.GetString(
			restarted.Read(item.SkillId).GetFile("SKILL.md").Content.Span));
	}

	[Fact]
	public void EditAndPromotionAreExplicitDurableAndIdempotent() {
		using var fixture = new Fixture();
		var source = fixture.Skill("source", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("cursor"), LocalSkillOrigin.PersonalUnmanaged),
		]));

		var snapshot = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), "renamed", [
			new PortableSkillFile("SKILL.md", "local edit"u8.ToArray()),
			new PortableSkillFile("run", "#!/bin/sh\n"u8.ToArray()),
			new PortableSkillFile("assets/icon.bin", [0, 255, 13, 10]),
		], SkillScope.LocalOnly);
		var editOperation = OperationId.New();
		var edited = inventory.Edit(item.SkillId, item.RevisionId!.Value, editOperation, snapshot);
		Assert.Equal(edited.RevisionId, fixture.Open().Edit(item.SkillId, item.RevisionId!.Value, editOperation, snapshot).RevisionId);
		Assert.Equal("local edit", File.ReadAllText(Path.Combine(source, "SKILL.md")));
		Assert.Equal(new byte[] { 0, 255, 13, 10 }, inventory.Read(item.SkillId).GetFile("assets/icon.bin").Content.ToArray());
		Assert.DoesNotContain("local edit", File.ReadAllText(Path.Combine(fixture.LocalRoot, "inventory.json")), StringComparison.Ordinal);

		var promoteOperation = OperationId.New();
		var promotion = inventory.Promote(item.SkillId, edited.RevisionId!.Value, promoteOperation);
		Assert.Equal(SkillScope.Shared, promotion.Snapshot.Scope);
		Assert.Equal(item.SkillId, promotion.Snapshot.SkillId);
		Assert.Equal(OperatingSystem.IsWindows(), promotion.Snapshot.GetFile("run").IsExecutable);
		Assert.False(promotion.Snapshot.GetFile("assets/icon.bin").IsExecutable);
		Assert.Equal(new byte[] { 0, 255, 13, 10 }, promotion.Snapshot.GetFile("assets/icon.bin").Content.ToArray());
		File.WriteAllText(Path.Combine(source, "SKILL.md"), "later edit");
		File.WriteAllText(Path.Combine(source, "run"), "changed");
		var replay = fixture.Open().Promote(item.SkillId, edited.RevisionId.Value, promoteOperation);
		Assert.Equal(promotion.Snapshot.ManifestSha256, replay.Snapshot.ManifestSha256);
		Assert.Equal(promotion.Snapshot.SkillId, replay.Snapshot.SkillId);
		Assert.Equal(promotion.Snapshot.RevisionId, replay.Snapshot.RevisionId);
		Assert.Equal("local edit", System.Text.Encoding.UTF8.GetString(replay.Snapshot.GetFile("SKILL.md").Content.Span));
		Assert.Throws<InvalidOperationException>(() => fixture.Open().Promote(item.SkillId, edited.RevisionId.Value, editOperation));
	}

	[Fact]
	public void SeparateInventoryInstancesRejectAStaleExpectedBase() {
		using var fixture = new Fixture();
		var source = fixture.Skill("source", "original");
		var first = fixture.Open();
		var item = Assert.Single(first.List([
			new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var second = fixture.Open();
		var proposal = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), "source", [
			new PortableSkillFile("SKILL.md", "first edit"u8.ToArray()),
		], SkillScope.LocalOnly);
		var updated = first.Edit(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposal);
		var conflict = Assert.Throws<LocalSkillRevisionConflictException>(() =>
			second.Edit(item.SkillId, item.RevisionId.Value, OperationId.New(), proposal));
		Assert.Equal(updated.RevisionId, conflict.CurrentRevision);
	}

	[Fact]
	public void PromotionReplayRejectsChangedRetainedBytes() {
		using var fixture = new Fixture();
		var source = fixture.Skill("source", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var operation = OperationId.New();
		var original = inventory.Promote(item.SkillId, item.RevisionId!.Value, operation);
		var retained = Path.Combine(fixture.LocalRoot, "promotions", operation.ToString(), "SKILL.md");
		File.WriteAllText(retained, "changed retained bytes");

		Assert.Throws<InvalidDataException>(() => fixture.Open().Promote(
			item.SkillId, item.RevisionId.Value, operation));
		Assert.Equal("original", System.Text.Encoding.UTF8.GetString(original.Snapshot.GetFile("SKILL.md").Content.Span));
		Assert.Equal("original", System.Text.Encoding.UTF8.GetString(inventory.Read(item.SkillId).GetFile("SKILL.md").Content.Span));
	}

	[UnixFact]
	public void LinkedDiscoveryParentCannotBePromoted() {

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
			inventory.Promote(entry.SkillId, RevisionId.New(), OperationId.New()));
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
		var edited = inventory.Edit(item.SkillId, item.RevisionId!.Value, operation, proposal);
		Assert.Equal(source, inventory.Refresh(item.SkillId).Directory);
		Assert.Equal("edited\r\n", File.ReadAllText(Path.Combine(source, "SKILL.md")));
		Assert.Equal(new byte[] { 0, 255, 13, 10 }, File.ReadAllBytes(Path.Combine(source, "asset.bin")));
		Assert.Equal(edited.RevisionId, fixture.Open().Edit(item.SkillId, item.RevisionId.Value, operation, proposal).RevisionId);
		var promotion = inventory.Promote(item.SkillId, edited.RevisionId!.Value, OperationId.New());
		Assert.Equal(item.SkillId, promotion.Snapshot.SkillId);
		Assert.Equal(SkillScope.Shared, promotion.Snapshot.Scope);
	}

	[Theory]
	[InlineData(LocalSkillOrigin.System)]
	public void ReadonlySourcesRejectEditAndSharing(LocalSkillOrigin origin) {
		using var fixture = new Fixture();
		var source = fixture.Skill("readonly", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("codex"), origin),
		]));
		var snapshot = inventory.Read(item.SkillId);
		Assert.Throws<InvalidOperationException>(() => inventory.Edit(item.SkillId, item.RevisionId!.Value, OperationId.New(), snapshot));
		Assert.Throws<InvalidOperationException>(() => inventory.Promote(item.SkillId, item.RevisionId!.Value, OperationId.New()));
		Assert.Throws<InvalidOperationException>(() => inventory.Delete(item.SkillId, item.RevisionId!.Value, OperationId.New()));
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
		AssertBlockedSave(() => inventory.Edit(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Assert.Equal("updated", File.ReadAllText(Path.Combine(source, "SKILL.md")));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		File.WriteAllText(Path.Combine(source, "SKILL.md"), "external");
		Assert.Throws<LocalSkillRevisionConflictException>(() => fixture.Open().Edit(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Assert.Equal("external", File.ReadAllText(Path.Combine(source, "SKILL.md")));
		File.WriteAllText(Path.Combine(source, "SKILL.md"), "updated");
		var saved = fixture.Open().Edit(item.SkillId, item.RevisionId!.Value, operation, proposed);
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
		AssertBlockedSave(() => inventory.Edit(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		var restarted = fixture.Open();
		var recovered = restarted.Read(item.SkillId);
		Assert.Equal("new-name", recovered.Name);
		Assert.Equal(new byte[] { 42 }, recovered.GetFile("zz.bin").Content.ToArray());
		Assert.Equal(recovered.RevisionId, restarted.Edit(item.SkillId, item.RevisionId!.Value, operation, proposed).RevisionId);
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
		AssertBlockedSave(() => inventory.Edit(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposed));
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
		AssertBlockedSave(() => inventory.Edit(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Assert.Equal(new byte[] { 255, 0, 10, 13 }, File.ReadAllBytes(Path.Combine(source, newPath)));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		if (externalEdit) {
			File.WriteAllBytes(Path.Combine(source, newPath), [99]);
			Assert.Throws<LocalSkillRevisionConflictException>(() => fixture.Open().Edit(item.SkillId, item.RevisionId!.Value, operation, proposed));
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
		Assert.Equal(recovered.RevisionId, fixture.Open().Edit(item.SkillId, item.RevisionId!.Value, operation, proposed).RevisionId);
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
		var saved = inventory.Edit(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposed);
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
		AssertBlockedSave(() => inventory.Edit(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Directory.Delete(Path.Combine(source, "zz.bin"));
		File.Delete(Path.Combine(source, "asset.bin"));
		Assert.Throws<LocalSkillRevisionConflictException>(() => fixture.Open().Edit(item.SkillId, item.RevisionId!.Value, operation, proposed));
		Assert.False(File.Exists(Path.Combine(source, "asset.bin")));
		Assert.False(File.Exists(Path.Combine(source, "zz.bin")));
		Assert.Equal("updated", File.ReadAllText(Path.Combine(source, "SKILL.md")));
	}

	[Theory]
	[InlineData(1, false)]
	[InlineData(1, true)]
	[InlineData(3, false)]
	[InlineData(3, true)]
	public void LegacyOriginsAreForgottenWithoutRecoveringOrChangingTheirFolders(int origin, bool pendingDelete) {
		using var fixture = new Fixture();
		var source = fixture.Skill("retained", "legacy bytes");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var indexPath = Path.Combine(fixture.LocalRoot, "inventory.json");
		var index = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(indexPath))!;
		var entry = index["entries"]!.AsObject().Single().Value!;
		entry["origin"] = origin; // Old PluginManaged = 1, Managed = 3.
		entry["sourceDiscoveryId"] = Guid.NewGuid().ToString();
		if (pendingDelete) entry["pendingDeletion"] = System.Text.Json.JsonSerializer.SerializeToNode(new {
			operationId = OperationId.New().ToString(),
			signature = $"delete:{item.SkillId}:{item.RevisionId}"
		});
		else entry["pendingEdit"] = System.Text.Json.JsonSerializer.SerializeToNode(new {
			operationId = OperationId.New().ToString(),
			signature = "interrupted legacy edit",
			previousRevision = item.RevisionId!.Value.ToString()
		});
		// Managed records used a different key and normally pointed into the retained content tree.
		if (origin == 3) {
			var retained = Path.Combine(fixture.LocalRoot, "content", item.SkillId.ToString(), item.RevisionId!.Value.ToString());
			Directory.CreateDirectory(Path.GetDirectoryName(retained)!);
			Directory.Move(source, retained);
			source = retained;
			entry["directory"] = retained;
			index["entries"] = new System.Text.Json.Nodes.JsonObject { ["managed:" + item.SkillId] = entry.DeepClone() };
		}
		File.WriteAllText(indexPath, index.ToJsonString());
		var restarted = fixture.Open();
		Assert.Empty(restarted.List([]));
		Assert.Throws<KeyNotFoundException>(() => restarted.Read(item.SkillId));
		var proposal = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), item.Name,
			[new PortableSkillFile("SKILL.md", "replacement"u8.ToArray())], SkillScope.LocalOnly);
		Assert.Throws<KeyNotFoundException>(() => restarted.Edit(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposal));
		Assert.Throws<KeyNotFoundException>(() => restarted.Delete(item.SkillId, item.RevisionId!.Value, OperationId.New()));
		Assert.Throws<KeyNotFoundException>(() => restarted.Promote(item.SkillId, item.RevisionId!.Value, OperationId.New()));
		Assert.Empty(fixture.Open().List([]));
		Assert.Equal("legacy bytes", File.ReadAllText(Path.Combine(source, "SKILL.md")));
	}

	[Fact]
	public void LegacySourceDiscoveryIdDoesNotPreventPersonalEditing() {
		using var fixture = new Fixture();
		var source = fixture.Skill("personal", "original");
		var inventory = fixture.Open();
		var item = Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("agents"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		var indexPath = Path.Combine(fixture.LocalRoot, "inventory.json");
		var index = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(indexPath))!;
		index["entries"]!.AsObject().Single().Value!["sourceDiscoveryId"] = Guid.NewGuid().ToString();
		File.WriteAllText(indexPath, index.ToJsonString());
		var proposal = PortableSkillSnapshot.Create(item.SkillId, RevisionId.New(), item.Name,
			[new PortableSkillFile("SKILL.md", "edited"u8.ToArray())], SkillScope.LocalOnly);
		fixture.Open().Edit(item.SkillId, item.RevisionId!.Value, OperationId.New(), proposal);
		Assert.Equal("edited", File.ReadAllText(Path.Combine(source, "SKILL.md")));
	}

	private static void AssertBlockedSave(Action save) =>
		Assert.True(Record.Exception(save) is IOException or UnauthorizedAccessException);

	[UnixFact]
	public async Task EditWithUnchangedLengthAndModificationTimeIsNoticedInALongUnchangedFolder() {
		using var fixture = new Fixture();
		var source = fixture.Skill("source", "first");
		var skill = Path.Combine(source, "SKILL.md");
		var modified = File.GetLastWriteTimeUtc(skill);
		var inventory = fixture.Open();
		LocalSkillInventoryItem List() => Assert.Single(inventory.List([
			new LocalSkillDiscovery(source, new TargetId("codex"), LocalSkillOrigin.PersonalUnmanaged),
			new LocalSkillDiscovery(source, new TargetId("cursor"), LocalSkillOrigin.PersonalUnmanaged),
		]));
		await Task.Delay(TimeSpan.FromSeconds(4));
		var revision = List().RevisionId;
		Assert.Equal(revision, List().RevisionId);

		File.WriteAllText(skill, "FIRST");
		File.SetLastWriteTimeUtc(skill, modified);
		var edited = List();
		Assert.NotEqual(revision, edited.RevisionId);
		Assert.Equal(edited.RevisionId, List().RevisionId);
	}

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