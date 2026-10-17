using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class OwnedDeploymentTests {
	[Fact]
	public async Task CopyDetectsExternalEditAndRetainsItOnDisable() {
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
	public async Task PublishedExactCopyCanAdvanceBaselineAndSurvivesRestart() {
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
	public async Task ResolvedConflictReplacesOnlyTheFrozenCopyAndRetainsItsBytes() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("original");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
		var copiedFile = Path.Combine(applied.Deployment!.Path, "SKILL.md");
		File.WriteAllText(copiedFile, "conflicted edit");
		var frozen = Assert.Single(await fixture.Engine().ScanEditsAsync()).Snapshot;
		var canonical = fixture.Snapshot("canonical after resolution");
		var resolved = fixture.Request(canonical, preferLink: false) with {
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
	public async Task RefusesUnmanagedAndCaseCollisionWithoutChangingBytes() {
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

	[UnixFact]
	public async Task RefusesUnicodeEquivalentUnmanagedEntry() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("source");
		var unmanaged = Path.Combine(fixture.Target, "e\u0301");
		Directory.CreateDirectory(unmanaged);
		File.WriteAllText(Path.Combine(unmanaged, "keep"), "unmanaged");
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(
			fixture.Request(snapshot) with { EntryName = "é" }));
		Assert.Equal("unmanaged", File.ReadAllText(Path.Combine(unmanaged, "keep")));
	}

	[UnixFact]
	public async Task LinkUsesExactSourceAndRefusesReplacement() {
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

	[UnixFact]
	public async Task ExplicitCopyRequestReplacesAnUnchangedLink() {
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

	[UnixFact]
	public async Task DanglingOwnedLinkCanBeDisabledWithoutSource() {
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

	[UnixFact]
	public async Task RecoveryRestoresDanglingOwnedLink() {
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
	public async Task RecoversInterruptedCopyUpdate(DeploymentCrashPoint point) {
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
	public async Task RecoversInterruptedCopyRenameBeforeDisplacement() {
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
	public async Task RejectsTraversal() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("safe");
		await Assert.ThrowsAnyAsync<Exception>(() => fixture.Engine().ApplyAsync(
			fixture.Request(first) with { EntryName = "../outside" }));
		Assert.False(Directory.Exists(Path.Combine(fixture.Root, "outside")));
	}

	[UnixFact]
	public async Task RejectsEscapingSourceLink() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("safe");
		var outside = Path.Combine(fixture.Root, "outside-source");
		Directory.CreateDirectory(outside);
		var symlink = Path.Combine(fixture.Root, "source-link");
		Directory.CreateSymbolicLink(symlink, outside);
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(
			fixture.Request(first) with { SourceDirectory = symlink }));
	}

	[Fact]
	public async Task MissingSourceDoesNotClaimOrChangeTarget() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("safe");
		Directory.Delete(fixture.Source, recursive: true);
		await Assert.ThrowsAsync<DirectoryNotFoundException>(() => fixture.Engine().ApplyAsync(fixture.Request(snapshot)));
		Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Target));
		Assert.Empty(await fixture.Engine().ListAsync());
	}

	[Fact]
	public async Task MissingOwnedEntryDoesNotHideAnotherCopiedEdit() {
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
	public async Task DisableRecoveryRestoresPreviousCopy() {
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
	public async Task RecoveryRefusesChangedInstalledCopyAndPreservesBothFolders() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("original");
		await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
		var next = fixture.Snapshot("replacement");
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterInstallation)
			.ApplyAsync(fixture.Request(next, preferLink: false)));
		var destination = Path.Combine(fixture.Target, "example");
		Directory.Move(destination, destination + "-replaced");
		File.WriteAllText(destination, "unrelated file");
		File.WriteAllText(Path.Combine(destination + "-replaced", "unmanaged"), "keep");
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().RecoverAsync());
		Assert.Equal("keep", File.ReadAllText(Path.Combine(destination + "-replaced", "unmanaged")));
		var retentionRoot = Assert.Single(Directory.GetDirectories(fixture.Root, ".skillhold-retained-*"));
		var retained = Assert.Single(Directory.GetDirectories(retentionRoot));
		Assert.Equal("original", File.ReadAllText(Path.Combine(retained, "SKILL.md")));
	}

	[Fact]
	public async Task RecoveryRestoresLateEditInDisplacedCopy() {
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
	public async Task InterruptedStageStaysOutsideDiscoveryAndRetainsLateEdit() {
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

	[Fact]
	public async Task MatchingCompleteFolderJoinsWithoutWritingAndTracksEdits() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("equal");
		var path = Path.Combine(fixture.Target, "example");
		Directory.CreateDirectory(path);
		var file = Path.Combine(path, "SKILL.md");
		File.WriteAllText(file, "equal");
		var time = File.GetLastWriteTimeUtc(file);
		await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
		Assert.Equal(time, File.GetLastWriteTimeUtc(file));
		Assert.Single(Directory.EnumerateFileSystemEntries(path));
		File.WriteAllText(file, "edited");
		Assert.Single(await fixture.Engine().ScanEditsAsync());
	}

	[UnixFact]
	public async Task MatchingExistingSymlinkIsNeverAdopted() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("same");
		var path = Path.Combine(fixture.Target, "example");
		Directory.CreateSymbolicLink(path, fixture.Source);
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(snapshot)));
		Assert.Empty(await fixture.Engine().ListAsync());
		Assert.Equal(fixture.Source, new DirectoryInfo(path).LinkTarget);
	}

	[Fact]
	public async Task SupportingFileDifferenceRequiresExactCurrentManifestAndRetainsOriginal() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("same markdown");
		var path = Path.Combine(fixture.Target, "example");
		Directory.CreateDirectory(path);
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "same markdown");
		File.WriteAllText(Path.Combine(path, "support.txt"), "personal");
		var expected = new LocalSkillScanner().Scan(path, fixture.SkillId, "example", snapshot.RevisionId);
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(snapshot)));
		var request = fixture.Request(snapshot) with { ExpectedExistingManifestSha256 = expected.ManifestSha256 };
		File.WriteAllText(Path.Combine(path, "support.txt"), "later");
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(request));
		File.WriteAllText(Path.Combine(path, "support.txt"), "personal");
		var result = await fixture.Engine().ApplyAsync(request);
		Assert.Equal("personal", File.ReadAllText(Path.Combine(result.RetainedPath!, "support.txt")));
		Assert.False(File.Exists(Path.Combine(path, "support.txt")));
	}

	[Theory]
	[InlineData(DeploymentCrashPoint.AfterJournal)]
	[InlineData(DeploymentCrashPoint.AfterDisplacement)]
	[InlineData(DeploymentCrashPoint.AfterInstallation)]
	[InlineData(DeploymentCrashPoint.AfterRegistrySave)]
	public async Task InterruptedExplicitReplacementPreservesUnownedOriginal(DeploymentCrashPoint point) {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("shared");
		var path = Path.Combine(fixture.Target, "example");
		Directory.CreateDirectory(path);
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "personal");
		var expected = new LocalSkillScanner().Scan(path, fixture.SkillId, "example", snapshot.RevisionId);
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(point).ApplyAsync(
			fixture.Request(snapshot) with { ExpectedExistingManifestSha256 = expected.ManifestSha256 }));
		await fixture.Engine().RecoverAsync();
		if (point == DeploymentCrashPoint.AfterRegistrySave) {
			Assert.Equal("shared", File.ReadAllText(Path.Combine(path, "SKILL.md")));
			Assert.Single(await fixture.Engine().ListAsync());
			Assert.Contains(Directory.GetFiles(fixture.Root, "SKILL.md", SearchOption.AllDirectories),
				file => File.ReadAllText(file) == "personal");
		} else {
			Assert.Equal("personal", File.ReadAllText(Path.Combine(path, "SKILL.md")));
			Assert.Empty(await fixture.Engine().ListAsync());
		}
	}

	[Fact]
	public async Task LegacyMarkedCopyRelinquishesWithoutDiscoveryMetadata() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("legacy");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false));
		var registryPath = Path.Combine(fixture.Root, "state", "deployments.json");
		var registry = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(registryPath))!;
		var entry = registry[0]!;
		entry["markerless"] = false;
		var markerDirectory = Path.Combine(applied.Deployment!.Path, ".skillhold");
		Directory.CreateDirectory(markerDirectory);
		File.WriteAllText(Path.Combine(markerDirectory, "deployment.json"), System.Text.Json.JsonSerializer.Serialize(new {
			token = entry["token"]!.GetValue<string>(),
			skillId = fixture.SkillId.Value,
			targetId = fixture.TargetId.Value,
		}));
		File.WriteAllText(registryPath, registry.ToJsonString());
		var result = await fixture.Engine().RelinquishAsync(fixture.TargetId, fixture.SkillId);
		Assert.Equal(applied.Deployment.Path, result.RetainedPath);
		Assert.Equal("legacy", File.ReadAllText(Path.Combine(result.RetainedPath!, "SKILL.md")));
		Assert.False(Directory.Exists(Path.Combine(result.RetainedPath!, ".skillhold")));
		Assert.Empty(await fixture.Engine().ListAsync());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RelinquishLeavesIndependentSameNameBytes(bool link) {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("original");
		var result = await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: link));
		var detached = await fixture.Engine().RelinquishAsync(fixture.TargetId, fixture.SkillId);
		Assert.Equal(result.Deployment!.Path, detached.RetainedPath);
		Assert.Empty(await fixture.Engine().ListAsync());
		Assert.Equal(FileAttributes.None, File.GetAttributes(detached.RetainedPath!) & FileAttributes.ReparsePoint);
		File.WriteAllText(Path.Combine(fixture.Source, "SKILL.md"), "changed cache");
		Assert.Equal("original", File.ReadAllText(Path.Combine(detached.RetainedPath!, "SKILL.md")));
		Assert.False(Directory.Exists(Path.Combine(detached.RetainedPath!, ".skillhold")));
	}

	[Theory]
	[InlineData(DeploymentCrashPoint.AfterJournal)]
	[InlineData(DeploymentCrashPoint.AfterDisplacement)]
	[InlineData(DeploymentCrashPoint.AfterInstallation)]
	[InlineData(DeploymentCrashPoint.AfterRegistrySave)]
	public async Task InterruptedLinkRelinquishRecovers(DeploymentCrashPoint point) {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("original");
		await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(point).RelinquishAsync(fixture.TargetId, fixture.SkillId));
		await fixture.Engine().RecoverAsync();
		Assert.Equal("original", File.ReadAllText(Path.Combine(fixture.Target, "example", "SKILL.md")));
		if (point == DeploymentCrashPoint.AfterRegistrySave) Assert.Empty(await fixture.Engine().ListAsync());
		else Assert.Single(await fixture.Engine().ListAsync());
	}

	[Fact]
	public async Task ReassignTargetPreservesDirtyBaselineAndDoesNotRewriteFiles() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("base");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(first, preferLink: false));
		var file = Path.Combine(applied.Deployment!.Path, "SKILL.md");
		File.WriteAllText(file, "unsent edit");
		var time = File.GetLastWriteTimeUtc(file);
		var agents = new TargetId("agents");
		var migrated = await fixture.Engine().ReassignTargetAsync(fixture.TargetId, agents, fixture.SkillId);
		Assert.Equal(agents, migrated!.TargetId);
		Assert.Equal(applied.Deployment.Path, migrated.Path);
		Assert.Equal(applied.Deployment.AppliedRevision, migrated.AppliedRevision);
		Assert.Equal(time, File.GetLastWriteTimeUtc(file));
		Assert.Equal(migrated, await fixture.Engine().ReassignTargetAsync(fixture.TargetId, agents, fixture.SkillId));
		var edit = Assert.Single(await fixture.Engine().ScanEditsAsync());
		Assert.Equal(first.RevisionId, edit.Deployment.AppliedRevision);
		var update = fixture.Snapshot("new shared");
		var request = fixture.Request(update, preferLink: false) with { TargetId = agents, EntryName = "renamed" };
		await Assert.ThrowsAsync<DeploymentDirtyException>(() => fixture.Engine().ApplyAsync(request));
		var result = await fixture.Engine().ApplyAsync(request with { ResolvedDirtyManifestSha256 = edit.Snapshot.ManifestSha256 });
		Assert.False(Directory.Exists(applied.Deployment.Path));
		Assert.Equal("new shared", File.ReadAllText(Path.Combine(result.Deployment!.Path, "SKILL.md")));
		Assert.Equal("unsent edit", File.ReadAllText(Path.Combine(result.RetainedPath!, "SKILL.md")));
	}

	[Fact]
	public async Task LegacyMarkerRetainsOriginalTargetAfterReassignmentAndCanRename() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("legacy");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false));
		var registryPath = Path.Combine(fixture.Root, "state", "deployments.json");
		var registry = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(registryPath))!;
		var entry = registry[0]!;
		entry["markerless"] = false;
		var markerDirectory = Path.Combine(applied.Deployment!.Path, ".skillhold");
		Directory.CreateDirectory(markerDirectory);
		var markerPath = Path.Combine(markerDirectory, "deployment.json");
		File.WriteAllText(markerPath, System.Text.Json.JsonSerializer.Serialize(new {
			token = entry["token"]!.GetValue<string>(),
			skillId = fixture.SkillId.Value,
			targetId = fixture.TargetId.Value,
		}));
		File.WriteAllText(registryPath, registry.ToJsonString());
		var markerBytes = File.ReadAllBytes(markerPath);
		var time = File.GetLastWriteTimeUtc(markerPath);
		var agents = new TargetId("agents");
		await fixture.Engine().ReassignTargetAsync(fixture.TargetId, agents, fixture.SkillId);
		Assert.Empty(await fixture.Engine().ScanEditsAsync());
		Assert.Equal(markerBytes, File.ReadAllBytes(markerPath));
		Assert.Equal(time, File.GetLastWriteTimeUtc(markerPath));
		var renamed = await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false) with {
			TargetId = agents,
			EntryName = "renamed-legacy",
		});
		Assert.Equal("legacy", File.ReadAllText(Path.Combine(renamed.Deployment!.Path, "SKILL.md")));
		Assert.False(Directory.Exists(applied.Deployment.Path));
	}

	[UnixFact]
	public async Task ReassignedLinkConvertsToIndependentCopy() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("linked");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
		var agents = new TargetId("agents");
		await fixture.Engine().ReassignTargetAsync(fixture.TargetId, agents, fixture.SkillId);
		Assert.Equal(fixture.Source, new DirectoryInfo(applied.Deployment!.Path).LinkTarget);
		var copied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false) with { TargetId = agents });
		Assert.Equal(DeploymentMode.Copy, copied.Deployment!.Mode);
		File.WriteAllText(Path.Combine(fixture.Source, "SKILL.md"), "new source");
		Assert.Equal("linked", File.ReadAllText(Path.Combine(copied.Deployment.Path, "SKILL.md")));
	}

	[Fact]
	public async Task ReassignmentRefusesAnotherInstallationForNewTarget() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("base");
		await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false));
		var agents = new TargetId("agents");
		await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false) with { TargetId = agents, EntryName = "other" });
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ReassignTargetAsync(fixture.TargetId, agents, fixture.SkillId));
		Assert.Equal(2, (await fixture.Engine().ListAsync()).Count);
		Assert.Equal("base", File.ReadAllText(Path.Combine(fixture.Target, "example", "SKILL.md")));
		Assert.Equal("base", File.ReadAllText(Path.Combine(fixture.Target, "other", "SKILL.md")));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MissingInstallationCanBeDisabledOrReinstalled(bool reinstall) {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("base");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false));
		Directory.Delete(applied.Deployment!.Path, recursive: true);
		var result = await fixture.Engine().ApplyAsync(fixture.Request(reinstall ? snapshot : null, enabled: reinstall, preferLink: false));
		Assert.Equal(reinstall, result.Enabled);
		if (reinstall) Assert.Equal("base", File.ReadAllText(Path.Combine(result.Deployment!.Path, "SKILL.md")));
		else Assert.Empty(await fixture.Engine().ListAsync());
	}

	[Fact]
	public async Task FileReplacingInstallationIsNeverForgottenAsMissing() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("base");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false));
		Directory.Delete(applied.Deployment!.Path, recursive: true);
		File.WriteAllText(applied.Deployment.Path, "unrelated file");
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(null, enabled: false)));
		Assert.Single(await fixture.Engine().ListAsync());
		Assert.Equal("unrelated file", File.ReadAllText(applied.Deployment.Path));
	}

	[UnixFact]
	public async Task UnsafeReplacementIsNeverForgottenAsMissing() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("base");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot, preferLink: false));
		Directory.Delete(applied.Deployment!.Path, recursive: true);
		Directory.CreateSymbolicLink(applied.Deployment.Path, fixture.Source);
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(null, enabled: false)));
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ReassignTargetAsync(fixture.TargetId, new TargetId("agents"), fixture.SkillId));
		Assert.Single(await fixture.Engine().ListAsync());
		Assert.Equal(fixture.Source, new DirectoryInfo(applied.Deployment.Path).LinkTarget);
	}

	[Fact]
	public async Task EqualFolderAlreadyOwnedByAnotherSkillCannotJoinOrReplace() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("shared");
		var engine = fixture.Engine();
		var applied = await engine.ApplyAsync(fixture.Request(snapshot, preferLink: false));
		var otherId = SkillId.New();
		var other = PortableSkillSnapshot.Create(otherId, RevisionId.New(), "example", snapshot.Files);
		var request = fixture.Request(other, preferLink: false) with { SkillId = otherId };
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => engine.ApplyAsync(request));
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => engine.ApplyAsync(request with {
			ExpectedExistingManifestSha256 = snapshot.ManifestSha256
		}));
		Assert.Equal(applied.Deployment, Assert.Single(await engine.ListAsync()));
		Assert.Equal("shared", File.ReadAllText(Path.Combine(applied.Deployment!.Path, "SKILL.md")));
	}

	[Fact]
	public async Task LegacyDuplicatePathCannotUploadOrMutateAndKeepLocalRelinquishesEveryClaim() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("shared");
		var engine = fixture.Engine();
		var applied = await engine.ApplyAsync(fixture.Request(snapshot, preferLink: false));
		var registryPath = Path.Combine(fixture.Root, "state", "deployments.json");
		var registry = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(registryPath))!.AsArray();
		var duplicate = registry[0]!.DeepClone();
		var otherId = SkillId.New();
		duplicate["skillId"] = otherId.Value;
		duplicate["key"] = fixture.TargetId.Value + ":" + otherId.Value.ToString("D");
		registry.Add(duplicate);
		File.WriteAllText(registryPath, registry.ToJsonString());
		var path = Path.Combine(applied.Deployment!.Path, "SKILL.md");
		File.WriteAllText(path, "private edit");
		var scan = await engine.ScanDetailedAsync();
		Assert.Empty(scan.Edits);
		Assert.Equal(2, scan.Issues.Count);
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => engine.ApplyAsync(fixture.Request(null, enabled: false)));
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => engine.ReassignTargetAsync(fixture.TargetId, new TargetId("agents"), fixture.SkillId));
		await engine.RelinquishAsync(fixture.TargetId, fixture.SkillId);
		Assert.Empty(await engine.ListAsync());
		Assert.Empty(await engine.ScanEditsAsync());
		Assert.Equal("private edit", File.ReadAllText(path));
	}

	private sealed class Fixture : IDisposable {
		public Fixture() {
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

		public PortableSkillSnapshot Snapshot(string content) {
			File.WriteAllText(Path.Combine(Source, "SKILL.md"), content);
			return PortableSkillSnapshot.Create(SkillId, RevisionId.New(), "example",
				[new PortableSkillFile("SKILL.md", System.Text.Encoding.UTF8.GetBytes(content))]);
		}

		public DeploymentRequest Request(PortableSkillSnapshot? snapshot, bool enabled = true,
			bool preferLink = true) => new(TargetId, SkillId, OperationId.New(), Target, "example",
			enabled, enabled ? Source : null, snapshot, preferLink);

		public void Dispose() {
			try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
	}
}