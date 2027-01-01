using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class OwnedDeploymentTests {
	[UnixTheory]
	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	[InlineData(true, false)]
	[InlineData(true, true)]
	[InlineData(false, true)]
	public async Task JoinAppliesSharedExecutePermissionAndHonorsExplicitChoice(bool executable, bool useShared) {
		using var fixture = new Fixture();
		var shared = PortableSkillSnapshot.Create(fixture.SkillId, RevisionId.New(), "example",
			[new PortableSkillFile("run", "#!/bin/sh\n"u8.ToArray(), executable)]);
		var path = Directory.CreateDirectory(Path.Combine(fixture.Target, "example")).FullName;
		var script = Path.Combine(path, "run");
		File.WriteAllText(script, "#!/bin/sh\n");
		if (!executable) File.SetUnixFileMode(script, File.GetUnixFileMode(script) | UnixFileMode.UserExecute);
		var local = new LocalSkillScanner().Scan(path, fixture.SkillId, "example", shared.RevisionId);
		await fixture.Engine().ApplyAsync(fixture.Request(shared) with {
			ExpectedExistingManifestSha256 = useShared ? local.ManifestSha256 : null
		});
		Assert.Equal(executable, File.GetUnixFileMode(script).HasFlag(UnixFileMode.UserExecute));
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "edited");
		Assert.Equal(executable, Assert.Single(await fixture.Engine().ScanEditsAsync()).Snapshot.GetFile("run").IsExecutable);
	}

	[Fact]
	public async Task CopyDetectsExternalEditAndKeepsItInPlaceUntilClean() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("original");
		var engine = fixture.Engine();
		var request = fixture.Request(first);
		var applied = await engine.ApplyAsync(request);

		File.WriteAllText(Path.Combine(applied.Deployment!.Path, "SKILL.md"), "outside edit");
		var edit = Assert.Single(await engine.ScanEditsAsync());
		Assert.Equal(first.RevisionId, edit.Deployment.AppliedRevision);
		Assert.Equal("outside edit", System.Text.Encoding.UTF8.GetString(edit.Snapshot.GetFile("SKILL.md").Content.Span));

		var next = fixture.Snapshot("server update");
		await Assert.ThrowsAsync<DeploymentDirtyException>(() => engine.ApplyAsync(fixture.Request(next)));
		Assert.Equal("outside edit", File.ReadAllText(Path.Combine(applied.Deployment.Path, "SKILL.md")));

		await Assert.ThrowsAsync<DeploymentDirtyException>(() => engine.ApplyAsync(fixture.Request(null, enabled: false)));
		Assert.Equal("outside edit", File.ReadAllText(Path.Combine(applied.Deployment.Path, "SKILL.md")));
		Assert.Single(await engine.ListAsync());

		File.WriteAllBytes(Path.Combine(applied.Deployment.Path, "SKILL.md"), new byte[PortableLibraryLimits.Default.MaxFileBytes + 1]);
		await Assert.ThrowsAsync<PortableLibraryLimitException>(() => engine.ApplyAsync(fixture.Request(null, enabled: false)));
		Assert.True(Directory.Exists(applied.Deployment.Path));

		// A clean copy is displaced outside discovery, so a late write still has somewhere to land.
		File.WriteAllText(Path.Combine(applied.Deployment.Path, "SKILL.md"), "original");
		var disabled = await engine.ApplyAsync(fixture.Request(null, enabled: false));
		Assert.False(Directory.Exists(applied.Deployment.Path));
		Assert.False(Path.GetFullPath(disabled.RetainedPath!).StartsWith(Path.GetFullPath(fixture.Target) + Path.DirectorySeparatorChar,
			StringComparison.Ordinal));
		Assert.Equal("original", File.ReadAllText(Path.Combine(disabled.RetainedPath!, "SKILL.md")));
		Assert.Empty(await engine.ListAsync());
		var reenabled = await fixture.Engine().ApplyAsync(fixture.Request(next));
		Assert.Equal("server update", File.ReadAllText(Path.Combine(reenabled.Deployment!.Path, "SKILL.md")));
	}

	[Fact]
	public async Task LongStagingPathPreservesFolderIdentityAcrossRestart() {
		using var fixture = new Fixture();
		var parent = Path.Combine(fixture.Root, new string('a', 100), new string('b', 100));
		var request = fixture.Request(fixture.Snapshot("installed")) with { TargetRoot = Path.Combine(parent, "skills") };
		var path = (await fixture.Engine().ApplyAsync(request)).Deployment!.Path;
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "ordinary edit");
		Assert.Single(await fixture.Engine().ScanEditsAsync());

		Directory.Move(path, Path.Combine(fixture.Outside, "moved"));
		Directory.CreateDirectory(path);
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "personal");
		var scan = await fixture.Engine().ScanDetailedAsync();
		Assert.Empty(scan.Edits);
		Assert.Single(scan.Issues);
	}

	[Fact]
	public async Task ReplacedFolderIsNeitherAnEditNorOverwrittenWithoutResolution() {
		using var fixture = new Fixture();
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(fixture.Snapshot("installed")));
		var path = applied.Deployment!.Path;
		var aside = Path.Combine(fixture.Outside, "moved");
		Directory.Move(path, aside);
		Directory.CreateDirectory(path);
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "unrelated");

		var scan = await fixture.Engine().ScanDetailedAsync();
		Assert.Empty(scan.Edits);
		Assert.Single(scan.Issues);
		var disabled = await fixture.Engine().ApplyAsync(fixture.Request(null, enabled: false));
		Assert.Null(disabled.RetainedPath);
		Assert.Empty(await fixture.Engine().ListAsync());
		var update = fixture.Snapshot("update");
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(update)));
		Assert.Equal("unrelated", File.ReadAllText(Path.Combine(path, "SKILL.md")));
		Assert.Equal("installed", File.ReadAllText(Path.Combine(aside, "SKILL.md")));

		// Only an explicit choice of the replacement's exact manifest installs over it.
		var expected = new LocalSkillScanner().Scan(path, fixture.SkillId, "example", update.RevisionId);
		var resolved = await fixture.Engine().ApplyAsync(fixture.Request(update) with { ExpectedExistingManifestSha256 = expected.ManifestSha256 });
		Assert.Equal("update", File.ReadAllText(Path.Combine(path, "SKILL.md")));
		Assert.Equal("unrelated", File.ReadAllText(Path.Combine(resolved.RetainedPath!, "SKILL.md")));

		// An identical replacement is simply adopted again.
		Directory.Move(path, Path.Combine(fixture.Outside, "second"));
		Directory.CreateDirectory(path);
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "update");
		Assert.Empty((await fixture.Engine().ScanDetailedAsync()).Edits);
		var adopted = await fixture.Engine().ApplyAsync(fixture.Request(update));
		Assert.Null(adopted.RetainedPath);
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "ordinary edit");
		Assert.Single(await fixture.Engine().ScanEditsAsync());

		// A folder deleted and created again may reuse the old inode number; it is still a different folder.
		Directory.Delete(path, recursive: true);
		Directory.CreateDirectory(path);
		File.WriteAllText(Path.Combine(path, "SKILL.md"), "recreated");
		Assert.Empty((await fixture.Engine().ScanDetailedAsync()).Edits);
	}

	[Fact]
	public async Task DotSkillholdFolderInsideASkillIsOrdinaryContent() {
		using var fixture = new Fixture();
		var snapshot = PortableSkillSnapshot.Create(fixture.SkillId, RevisionId.New(), "example", [
			new PortableSkillFile("SKILL.md", "skill"u8.ToArray()),
			new PortableSkillFile(".skillhold/state", "user file"u8.ToArray())]);
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
		var state = Path.Combine(applied.Deployment!.Path, ".skillhold", "state");
		Assert.Equal("user file", File.ReadAllText(state));
		Assert.Empty(await fixture.Engine().ScanEditsAsync());
		File.WriteAllText(state, "edited user file");
		Assert.Equal("edited user file"u8.ToArray(),
			Assert.Single(await fixture.Engine().ScanEditsAsync()).Snapshot.GetFile(".skillhold/state").Content.ToArray());
	}

	[Fact]
	public async Task PublishedExactCopyCanAdvanceBaselineAndSurvivesRestart() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("initial");
		var initial = await fixture.Engine().ApplyAsync(fixture.Request(first));
		File.WriteAllText(Path.Combine(initial.Deployment!.Path, "SKILL.md"), "published edit");
		var published = fixture.Snapshot("published edit");
		var advanced = await fixture.Engine().ApplyAsync(fixture.Request(published));
		Assert.Equal(published.RevisionId, advanced.Deployment!.AppliedRevision);
		Assert.Empty(await fixture.Engine().ScanEditsAsync());
		Assert.Single(await fixture.Engine().ListAsync());
	}

	[Fact]
	public async Task ResolvedConflictReplacesOnlyTheFrozenCopyAndRetainsItsBytes() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("original");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(first));
		var copiedFile = Path.Combine(applied.Deployment!.Path, "SKILL.md");
		File.WriteAllText(copiedFile, "conflicted edit");
		var frozen = Assert.Single(await fixture.Engine().ScanEditsAsync()).Snapshot;
		var canonical = fixture.Snapshot("canonical after resolution");
		var resolved = fixture.Request(canonical) with {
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

	[Theory]
	[InlineData(DeploymentCrashPoint.AfterJournal)]
	[InlineData(DeploymentCrashPoint.AfterDisplacement)]
	[InlineData(DeploymentCrashPoint.AfterInstallation)]
	[InlineData(DeploymentCrashPoint.AfterRegistrySave)]
	public async Task RecoversInterruptedCopyUpdate(DeploymentCrashPoint point) {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("original");
		await fixture.Engine().ApplyAsync(fixture.Request(first));
		var next = fixture.Snapshot("replacement");
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(point).ApplyAsync(fixture.Request(next)));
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
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(first));
		var renamed = fixture.Request(first) with { EntryName = "renamed" };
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

	[Fact]
	public async Task MissingOwnedEntryDoesNotHideAnotherCopiedEdit() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("first");
		var engine = fixture.Engine();
		var firstApplied = await engine.ApplyAsync(fixture.Request(first));
		var secondId = SkillId.New();
		var second = PortableSkillSnapshot.Create(secondId, RevisionId.New(), "second",
			[new PortableSkillFile("SKILL.md", System.Text.Encoding.UTF8.GetBytes("second"))]);
		var secondApplied = await engine.ApplyAsync(new(fixture.TargetId, secondId, OperationId.New(),
			fixture.Target, "second", true, second));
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
		await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterDisplacement)
			.ApplyAsync(fixture.Request(null, enabled: false)));
		var engine = fixture.Engine();
		await engine.RecoverAsync();
		var active = Assert.Single(await engine.ListAsync());
		Assert.Equal("safe", File.ReadAllText(Path.Combine(active.Path, "SKILL.md")));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RecoveryKeepsRecreatedFolderAndRetainedCopy(bool update) {
		using var fixture = new Fixture();
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(fixture.Snapshot("original")));
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterDisplacement)
			.ApplyAsync(fixture.Request(update ? fixture.Snapshot("replacement") : null, enabled: update)));
		var recreated = Directory.CreateDirectory(applied.Deployment!.Path).FullName;
		File.WriteAllText(Path.Combine(recreated, "SKILL.md"), "recreated");

		var engine = fixture.Engine();
		await engine.RecoverAsync();
		Assert.Single((await engine.ScanDetailedAsync()).Issues);
		Assert.Equal("recreated", File.ReadAllText(Path.Combine(recreated, "SKILL.md")));
		var retentionRoot = Assert.Single(Directory.GetDirectories(fixture.Root, ".skillhold-retained-*"));
		var retained = Assert.Single(Directory.GetDirectories(retentionRoot));
		Assert.Equal("original", File.ReadAllText(Path.Combine(retained, "SKILL.md")));
		Assert.Empty(Directory.GetDirectories(fixture.Root, ".skillhold-stage-*"));
		Assert.False(File.Exists(Path.Combine(fixture.Root, "state", "deployment-journal.json")));
	}

	[Fact]
	public async Task RecoveryRefusesChangedInstalledCopyAndPreservesBothFolders() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("original");
		await fixture.Engine().ApplyAsync(fixture.Request(first));
		var next = fixture.Snapshot("replacement");
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterInstallation)
			.ApplyAsync(fixture.Request(next)));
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
		await fixture.Engine().ApplyAsync(fixture.Request(first));
		var next = fixture.Snapshot("replacement");
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterDisplacement)
			.ApplyAsync(fixture.Request(next)));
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
		await fixture.Engine().ApplyAsync(fixture.Request(first));
		var next = fixture.Snapshot("replacement");
		await Assert.ThrowsAsync<DeploymentCrashException>(() => fixture.Engine(DeploymentCrashPoint.AfterDisplacement)
			.ApplyAsync(fixture.Request(next)));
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
		File.WriteAllText(Path.Combine(fixture.Outside, "SKILL.md"), "same");
		Directory.CreateSymbolicLink(path, fixture.Outside);
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(snapshot)));
		Assert.Empty(await fixture.Engine().ListAsync());
		Assert.Equal(fixture.Outside, new DirectoryInfo(path).LinkTarget);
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
	public async Task RelinquishLeavesIndependentSameNameBytes() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("original");
		var result = await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
		var detached = await fixture.Engine().RelinquishAsync(fixture.TargetId, fixture.SkillId);
		Assert.Equal(result.Deployment!.Path, detached.RetainedPath);
		Assert.Empty(await fixture.Engine().ListAsync());
		Assert.Equal(FileAttributes.None, File.GetAttributes(detached.RetainedPath!) & FileAttributes.ReparsePoint);
		Assert.Equal("original", File.ReadAllText(Path.Combine(detached.RetainedPath!, "SKILL.md")));
		Assert.False(Directory.Exists(Path.Combine(detached.RetainedPath!, ".skillhold")));
	}

	[Fact]
	public async Task DirtyCopyRenameRequiresResolutionAndRetainsTheEdit() {
		using var fixture = new Fixture();
		var first = fixture.Snapshot("base");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(first));
		File.WriteAllText(Path.Combine(applied.Deployment!.Path, "SKILL.md"), "unsent edit");
		var edit = Assert.Single(await fixture.Engine().ScanEditsAsync());
		Assert.Equal(first.RevisionId, edit.Deployment.AppliedRevision);
		var update = fixture.Snapshot("new shared");
		var request = fixture.Request(update) with { EntryName = "renamed" };
		await Assert.ThrowsAsync<DeploymentDirtyException>(() => fixture.Engine().ApplyAsync(request));
		var result = await fixture.Engine().ApplyAsync(request with { ResolvedDirtyManifestSha256 = edit.Snapshot.ManifestSha256 });
		Assert.False(Directory.Exists(applied.Deployment.Path));
		Assert.Equal("new shared", File.ReadAllText(Path.Combine(result.Deployment!.Path, "SKILL.md")));
		Assert.Equal("unsent edit", File.ReadAllText(Path.Combine(result.RetainedPath!, "SKILL.md")));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MissingInstallationCanBeDisabledOrReinstalled(bool reinstall) {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("base");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
		Directory.Delete(applied.Deployment!.Path, recursive: true);
		var result = await fixture.Engine().ApplyAsync(fixture.Request(reinstall ? snapshot : null, enabled: reinstall));
		Assert.Equal(reinstall, result.Enabled);
		if (reinstall) Assert.Equal("base", File.ReadAllText(Path.Combine(result.Deployment!.Path, "SKILL.md")));
		else Assert.Empty(await fixture.Engine().ListAsync());
	}

	[Fact]
	public async Task FileReplacingInstallationIsNeverForgottenAsMissing() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("base");
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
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
		var applied = await fixture.Engine().ApplyAsync(fixture.Request(snapshot));
		Directory.Delete(applied.Deployment!.Path, recursive: true);
		Directory.CreateSymbolicLink(applied.Deployment.Path, fixture.Outside);
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => fixture.Engine().ApplyAsync(fixture.Request(null, enabled: false)));
		Assert.Single(await fixture.Engine().ListAsync());
		Assert.Equal(fixture.Outside, new DirectoryInfo(applied.Deployment.Path).LinkTarget);
	}

	[Fact]
	public async Task EqualFolderAlreadyOwnedByAnotherSkillCannotJoinOrReplace() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("shared");
		var engine = fixture.Engine();
		var applied = await engine.ApplyAsync(fixture.Request(snapshot));
		var otherId = SkillId.New();
		var other = PortableSkillSnapshot.Create(otherId, RevisionId.New(), "example", snapshot.Files);
		var request = fixture.Request(other) with { SkillId = otherId };
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => engine.ApplyAsync(request));
		await Assert.ThrowsAsync<DeploymentOwnershipException>(() => engine.ApplyAsync(request with {
			ExpectedExistingManifestSha256 = snapshot.ManifestSha256
		}));
		Assert.Equal(applied.Deployment, Assert.Single(await engine.ListAsync()));
		Assert.Equal("shared", File.ReadAllText(Path.Combine(applied.Deployment!.Path, "SKILL.md")));
	}

	[Fact]
	public async Task DuplicatePathClaimCannotUploadOrMutateAndKeepLocalRelinquishesEveryClaim() {
		using var fixture = new Fixture();
		var snapshot = fixture.Snapshot("shared");
		var engine = fixture.Engine();
		var applied = await engine.ApplyAsync(fixture.Request(snapshot));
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
		await engine.RelinquishAsync(fixture.TargetId, fixture.SkillId);
		Assert.Empty(await engine.ListAsync());
		Assert.Empty(await engine.ScanEditsAsync());
		Assert.Equal("private edit", File.ReadAllText(path));
	}

	[UnixFact]
	public async Task UnchangedCopyIsUpToDateUntilAnythingInItChanges() {
		using var fixture = new Fixture();
		var engine = fixture.Engine();
		var request = fixture.Request(fixture.Snapshot("original"));
		var installed = (await engine.ApplyAsync(request)).Deployment!;
		var skill = Path.Combine(installed.Path, "SKILL.md");
		var modified = File.GetLastWriteTimeUtc(skill);
		bool IsUpToDate() => engine.IsUpToDate(installed, request.OperationId, installed.AppliedRevision, fixture.Target);

		// A copy counts as unchanged only once its last write is a few seconds old and a scan has read it.
		Assert.Empty(await engine.ScanEditsAsync());
		Assert.False(IsUpToDate());
		await Task.Delay(TimeSpan.FromSeconds(4));
		Assert.Empty(await engine.ScanEditsAsync());
		Assert.True(IsUpToDate());
		Assert.False(engine.IsUpToDate(installed, OperationId.New(), installed.AppliedRevision, fixture.Target));
		Assert.False(engine.IsUpToDate(installed, request.OperationId, RevisionId.New(), fixture.Target));
		Assert.False(engine.IsUpToDate(installed, request.OperationId, installed.AppliedRevision, fixture.Outside));

		// The same length and modification time do not hide an edit.
		File.WriteAllText(skill, "ORIGINAL");
		File.SetLastWriteTimeUtc(skill, modified);
		Assert.False(IsUpToDate());
		Assert.Equal("ORIGINAL", System.Text.Encoding.UTF8.GetString(
			Assert.Single(await engine.ScanEditsAsync()).Snapshot.GetFile("SKILL.md").Content.Span));

		File.WriteAllText(skill, "original");
		await Task.Delay(TimeSpan.FromSeconds(4));
		Assert.Empty(await engine.ScanEditsAsync());
		Assert.True(IsUpToDate());
		File.WriteAllText(Path.Combine(installed.Path, "added.md"), "added");
		Assert.False(IsUpToDate());
		Assert.Single(await engine.ScanEditsAsync());

		Directory.Delete(installed.Path, recursive: true);
		Assert.False(IsUpToDate());
	}

	private sealed class Fixture : IDisposable {
		public Fixture() {
			Root = Path.Combine(Path.GetTempPath(), "skillhold-deployment-" + Guid.NewGuid().ToString("N"));
			Outside = Path.Combine(Root, "unrelated");
			Target = Path.Combine(Root, "target");
			Directory.CreateDirectory(Outside);
			Directory.CreateDirectory(Target);
		}

		public string Root { get; }
		public string Outside { get; }
		public string Target { get; }
		public SkillId SkillId { get; } = SkillId.New();
		public TargetId TargetId { get; } = new("codex");
		public OwnedDeploymentEngine Engine(DeploymentCrashPoint? point = null) =>
			new(Path.Combine(Root, "state"), crashPoint: point);

		public PortableSkillSnapshot Snapshot(string content) =>
			 PortableSkillSnapshot.Create(SkillId, RevisionId.New(), "example",
				[new PortableSkillFile("SKILL.md", System.Text.Encoding.UTF8.GetBytes(content))]);

		public DeploymentRequest Request(PortableSkillSnapshot? snapshot, bool enabled = true) =>
			new(TargetId, SkillId, OperationId.New(), Target, "example", enabled, snapshot);

		public void Dispose() {
			try { Directory.Delete(Root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
		}
	}
}