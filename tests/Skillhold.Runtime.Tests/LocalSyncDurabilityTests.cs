using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;
using Skillhold.Agent;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSyncDurabilityTests {
	[Theory]
	[InlineData("stagePath")]
	[InlineData("destinationPath")]
	public async Task CorruptRecoveryJournalCannotRemoveUnownedDirectory(string field) {
		using var root = new TemporaryDirectory();
		var storeRoot = Path.Combine(root.Path, "snapshots");
		var snapshot = PortableSkillSnapshot.Create(SkillId.New(), RevisionId.New(), "fixture",
			[new PortableSkillFile("SKILL.md", "synthetic"u8.ToArray())]);
		var store = new LocalSnapshotStore(storeRoot, crashInjector:
			new LocalSnapshotCrashInjector(LocalSnapshotCrashPoint.AfterJournalWritten));
		await Assert.ThrowsAsync<LocalSnapshotCrashException>(() => store.PublishAsync(snapshot));
		var foreign = Path.Combine(root.Path, "unowned");
		Directory.CreateDirectory(foreign);
		var preserved = Path.Combine(foreign, "keep.bin");
		await File.WriteAllBytesAsync(preserved, [0, 128, 255]);
		var journalPath = Directory.GetFiles(Path.Combine(storeRoot, ".skillhold-journals")).Single();
		var journal = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(journalPath))!;
		journal[field] = foreign;
		await File.WriteAllTextAsync(journalPath, journal.ToJsonString());

		var recovered = await new LocalSnapshotStore(storeRoot).RecoverAsync();
		Assert.Equal(1, recovered.DiscardedPublicationCount);
		Assert.Equal(new byte[] { 0, 128, 255 }, await File.ReadAllBytesAsync(preserved));
		Assert.Equal(0, recovered.RemainingJournalCount);
	}

	[Fact]
	public async Task RestartPreservesZeroByteSupportingFileInSnapshotAndOutbox() {
		using var root = new TemporaryDirectory();
		var skillId = SkillId.New();
		var revisionId = RevisionId.New();
		var operationId = OperationId.New();
		var snapshot = PortableSkillSnapshot.Create(skillId, revisionId, "empty-reference",
			[new PortableSkillFile("SKILL.md", "# Synthetic skill"u8.ToArray()),
			 new PortableSkillFile("references/notes.md", [])]);
		var snapshotRoot = Path.Combine(root.Path, "snapshots");
		await new LocalSnapshotStore(snapshotRoot).PublishAsync(snapshot);
		var databasePath = Path.Combine(root.Path, "state.sqlite3");
		await using (var database = new LocalSyncDatabase(databasePath)) {
			await database.EnqueueAsync(new LocalOutboxRequest(operationId, skillId, null,
				LocalOperationKind.Create, snapshot));
		}

		var restartedStore = new LocalSnapshotStore(snapshotRoot);
		var restoredSnapshot = await restartedStore.ReadAsync(skillId, revisionId);
		await using var restartedDatabase = new LocalSyncDatabase(databasePath);
		var restoredOutbox = (await restartedDatabase.ListOutstandingOutboxAsync()).Single(entry => entry.OperationId == operationId);
		Assert.NotNull(restoredOutbox);
		foreach (var restored in new[] { restoredSnapshot, restoredOutbox.Snapshot }) {
			Assert.Equal(snapshot.ManifestSha256, restored.ManifestSha256);
			Assert.Equal(2, restored.Files.Count);
			Assert.Empty(restored.GetFile("references/notes.md").Content.ToArray());
			Assert.Equal(snapshot.GetFile("SKILL.md").Content.ToArray(),
				restored.GetFile("SKILL.md").Content.ToArray());
		}
	}

	[Theory]
	[InlineData(null)]
	[InlineData(" ")]
	[InlineData("invalid!")]
	public void EmptyFileStillRejectsMissingOrInvalidEncodedContent(string? encodedContent) {
		var snapshot = PortableSkillSnapshot.Create(SkillId.New(), RevisionId.New(), "empty-reference",
			[new PortableSkillFile("SKILL.md", "# Synthetic skill"u8.ToArray()),
			 new PortableSkillFile("references/notes.md", [])]);
		var document = System.Text.Json.Nodes.JsonNode.Parse(LocalSnapshot.FromPortable(snapshot).ToJson())!;
		var files = document["files"]!.AsArray();
		var emptyFile = files.Single(file => file!["relativePath"]!.GetValue<string>() == "references/notes.md")!;
		emptyFile["contentBase64"] = encodedContent;
		Assert.Throws<PortableLibraryValidationException>(() => LocalSnapshot.FromJson(document.ToJsonString()));
	}

	[Fact]
	public async Task ConflictRowKeepsItsServerConflictAcrossRestart() {
		using var root = new TemporaryDirectory();
		var path = Path.Combine(root.Path, "state.sqlite3");
		var skillId = SkillId.New();
		var revisionId = RevisionId.New();
		var operationId = OperationId.New();
		var conflictId = Guid.NewGuid().ToString("D");
		var snapshot = PortableSkillSnapshot.Create(skillId, revisionId, "conflict",
			[new PortableSkillFile("SKILL.md", "incoming"u8.ToArray())]);
		await using (var database = new LocalSyncDatabase(path)) {
			await database.EnqueueAsync(new LocalOutboxRequest(operationId, skillId, revisionId,
				LocalOperationKind.Publish, snapshot));
			await database.MarkOutboxConflictAsync(operationId, "revision_conflict", conflictId);
		}

		await using var restarted = new LocalSyncDatabase(path);
		var row = (await restarted.ListOutstandingOutboxAsync()).Single(entry => entry.OperationId == operationId);
		Assert.Equal(LocalOutboxState.Conflict, row.State);
		Assert.Equal(conflictId, row.LastErrorMessage);
		Assert.Equal(snapshot.ManifestSha256, row.Snapshot.ManifestSha256);
	}

	[Fact]
	public async Task OutboxSurvivesRestartDeduplicatesAndKeepsImmutableBytes() {
		using var root = new TemporaryDirectory();
		var source = Directory.CreateDirectory(Path.Combine(root.Path, "working"));
		var sourceFile = Path.Combine(source.FullName, "SKILL.md");
		var original = Encoding.UTF8.GetBytes("original\r\n");
		File.WriteAllBytes(sourceFile, original);
		var skillId = SkillId.New();
		var revisionId = RevisionId.New();
		var operationId = OperationId.New();
		var scanner = new LocalSkillScanner();
		var snapshot = scanner.Scan(source.FullName, skillId, "durable", revisionId);

		await using (var database = new LocalSyncDatabase(Path.Combine(root.Path, "state.sqlite3"))) {
			var first = await database.EnqueueAsync(new LocalOutboxRequest(
				operationId,
				skillId,
				ExpectedBaseRevisionId: null,
				LocalOperationKind.Publish,
				snapshot));
			Assert.Equal(original, first.Snapshot.GetFile("SKILL.md").Content.ToArray());

			File.WriteAllText(sourceFile, "edited after enqueue\n");
			var duplicate = await database.EnqueueAsync(new LocalOutboxRequest(
				operationId,
				skillId,
				ExpectedBaseRevisionId: null,
				LocalOperationKind.Publish,
				snapshot));
			Assert.Equal(first.OperationId, duplicate.OperationId);
		}

		await using (var restarted = new LocalSyncDatabase(Path.Combine(root.Path, "state.sqlite3"))) {
			var saved = (await restarted.ListOutstandingOutboxAsync()).Single(entry => entry.OperationId == operationId);
			Assert.NotNull(saved);
			Assert.Equal(original, saved!.Snapshot.GetFile("SKILL.md").Content.ToArray());
			await Assert.ThrowsAsync<InvalidOperationException>(() => restarted.EnqueueAsync(
				new LocalOutboxRequest(
					operationId,
					skillId,
					ExpectedBaseRevisionId: null,
					LocalOperationKind.Publish,
					PortableSkillSnapshot.Create(
						skillId,
						revisionId,
						"durable",
						[new PortableSkillFile("SKILL.md", Encoding.UTF8.GetBytes("different"))]))));
		}

		if (!OperatingSystem.IsWindows()) {
			Assert.Equal(
				UnixFileMode.UserRead | UnixFileMode.UserWrite,
				File.GetUnixFileMode(Path.Combine(root.Path, "state.sqlite3")));
		}
	}

	[Fact]
	public async Task EventCursorAndOperationResultAreIdempotent() {
		using var root = new TemporaryDirectory();
		await using var database = new LocalSyncDatabase(Path.Combine(root.Path, "state.sqlite3"));
		var eventId = Guid.NewGuid();
		var first = await database.RecordProcessedEventAsync(eventId, 12);
		var duplicate = await database.RecordProcessedEventAsync(eventId, 12);
		var older = await database.RecordProcessedEventAsync(Guid.NewGuid(), 7);
		Assert.True(first.IsNew);
		Assert.False(duplicate.IsNew);
		Assert.True(older.IsNew);
		Assert.Equal(12, await database.GetServerCursorAsync());

		var operationId = OperationId.New();
		var result = await database.CompleteOutboxAsync(operationId, "accepted", "{\"revision\":1}");
		Assert.Equal(result, await database.CompleteOutboxAsync(operationId, "accepted", "{\"revision\":1}"));
		Assert.Equal(result, await database.GetOperationResultAsync(operationId));
	}

	[Fact]
	public async Task SnapshotRecoveryFinishesAfterPublicationMoveInterruption() {
		using var root = new TemporaryDirectory();
		var skillId = SkillId.New();
		var revisionId = RevisionId.New();
		var snapshot = PortableSkillSnapshot.Create(
			skillId,
			revisionId,
			"recovery",
			[new PortableSkillFile("payload.bin", [0, 255, 1, 0])]);
		var crashing = new LocalSnapshotStore(
			Path.Combine(root.Path, "snapshots"),
			crashInjector: new LocalSnapshotCrashInjector(LocalSnapshotCrashPoint.AfterPublicationMove));
		await Assert.ThrowsAsync<LocalSnapshotCrashException>(() => crashing.PublishAsync(snapshot));

		var restarted = new LocalSnapshotStore(Path.Combine(root.Path, "snapshots"));
		var report = await restarted.RecoverAsync();
		Assert.Equal(1, report.RecoveredPublicationCount);
		var restored = await restarted.ReadAsync(skillId, revisionId);
		Assert.Equal(snapshot.ManifestSha256, restored.ManifestSha256);
		Assert.Equal(new byte[] { 0, 255, 1, 0 }, restored.GetFile("payload.bin").Content.ToArray());
		if (!OperatingSystem.IsWindows()) {
			var destination = Path.Combine(
				root.Path,
				"snapshots",
				skillId.ToString(),
				revisionId.ToString());
			Assert.Equal(
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
				File.GetUnixFileMode(destination));
			Assert.Equal(
				UnixFileMode.UserRead | UnixFileMode.UserWrite,
				File.GetUnixFileMode(Path.Combine(destination, "snapshot.json")));
		}
	}

	private sealed class TemporaryDirectory : IDisposable {
		public TemporaryDirectory() {
			Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"skillhold-local-{Guid.NewGuid():N}");
			Directory.CreateDirectory(Path);
		}

		public string Path { get; }

		public void Dispose() {
			try {
				Directory.Delete(Path, recursive: true);
			} catch (DirectoryNotFoundException) {
			} catch (IOException) {
			} catch (UnauthorizedAccessException) {
			}
		}
	}
}