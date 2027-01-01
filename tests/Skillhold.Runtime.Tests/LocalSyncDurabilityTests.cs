using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;
using Skillhold.Agent;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSyncDurabilityTests {
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RecoveryDiscardsStagingAndLegacyJournalsThenRedownloadReplacesIncompleteDestination(bool partialFile) {
		using var root = new TemporaryDirectory();
		var snapshot = PortableSkillSnapshot.Create(SkillId.New(), RevisionId.New(), "fixture",
			[new PortableSkillFile("SKILL.md", "synthetic"u8.ToArray())]);
		var stage = Path.Combine(root.Path, ".skillhold-staging", Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(stage);
		await File.WriteAllTextAsync(Path.Combine(stage, "snapshot.json"), "unfinished");
		var destination = Path.Combine(root.Path, snapshot.SkillId.ToString(), snapshot.RevisionId.ToString());
		Directory.CreateDirectory(destination);
		if (partialFile) await File.WriteAllTextAsync(Path.Combine(destination, "snapshot.json"), "{unfinished");
		var foreign = Path.Combine(root.Path, "unowned");
		Directory.CreateDirectory(foreign);
		var journals = Path.Combine(root.Path, ".skillhold-journals");
		Directory.CreateDirectory(journals);
		await File.WriteAllTextAsync(Path.Combine(journals, ".skillhold-snapshot-old.json"),
			System.Text.Json.JsonSerializer.Serialize(new { destinationPath = destination, stagePath = foreign }));
		await File.WriteAllTextAsync(Path.Combine(journals, ".skillhold-snapshot-old.json.tmp-old"), "unfinished");

		var store = new LocalSnapshotStore(root.Path);
		await store.RecoverAsync();
		Assert.False(Directory.Exists(stage));
		Assert.Empty(Directory.GetFiles(journals));
		Assert.True(Directory.Exists(foreign));
		Assert.Equal(partialFile, store.Exists(snapshot.SkillId, snapshot.RevisionId));
		await store.PublishAsync(snapshot);
		Assert.Equal(snapshot.ManifestSha256, (await store.ReadAsync(snapshot.SkillId, snapshot.RevisionId)).ManifestSha256);
	}

	[Fact]
	public async Task PublicationRejectsDifferentImmutableBytes() {
		using var root = new TemporaryDirectory();
		var snapshot = PortableSkillSnapshot.Create(SkillId.New(), RevisionId.New(), "fixture",
			[new PortableSkillFile("SKILL.md", "synthetic"u8.ToArray())]);
		var store = new LocalSnapshotStore(root.Path);
		await store.PublishAsync(snapshot);
		var different = PortableSkillSnapshot.Create(snapshot.SkillId, snapshot.RevisionId, "fixture",
			[new PortableSkillFile("SKILL.md", "different"u8.ToArray())]);
		await Assert.ThrowsAsync<IOException>(() => store.PublishAsync(different));
		Assert.Equal(snapshot.ManifestSha256, (await store.ReadAsync(snapshot.SkillId, snapshot.RevisionId)).ManifestSha256);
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
	public async Task WindowsPublicationRetryKeepsQueuedPermissionsAcrossUpgrade() {
		using var root = new TemporaryDirectory();
		await using var database = new LocalSyncDatabase(Path.Combine(root.Path, "state.sqlite3"));
		var skillId = SkillId.New();
		var revision = RevisionId.New();
		PortableSkillSnapshot Script(bool executable) => PortableSkillSnapshot.Create(skillId, revision, "example",
			[new PortableSkillFile("run", "#!/bin/sh\n"u8.ToArray(), executable)]);
		var request = new LocalOutboxRequest(OperationId.New(), skillId, revision, LocalOperationKind.Publish, Script(false));
		await database.EnqueueAsync(request);
		await database.MarkOutboxConflictAsync(request.OperationId, "revision_conflict", Guid.NewGuid().ToString("D"));
		var retry = request with { Snapshot = Script(true) };
		if (!OperatingSystem.IsWindows()) {
			await Assert.ThrowsAsync<InvalidOperationException>(() => database.EnqueueAsync(retry));
			return;
		}
		var result = await database.EnqueueAsync(retry);
		Assert.Equal(LocalOutboxState.Conflict, result.State);
		Assert.Equal(request.Snapshot.ManifestSha256, result.Snapshot.ManifestSha256);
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
	public async Task DroppingUnsentPublicationsRemovesOnlyThoseThatNeverReachedTheServer() {
		using var root = new TemporaryDirectory();
		await using var database = new LocalSyncDatabase(Path.Combine(root.Path, "state.sqlite3"));
		var listed = SkillId.New();
		var alsoListed = SkillId.New();
		async Task<OperationId> QueueAsync(SkillId skillId, LocalOperationKind kind = LocalOperationKind.Publish) {
			var operationId = OperationId.New();
			await database.EnqueueAsync(new LocalOutboxRequest(operationId, skillId, null, kind,
				PortableSkillSnapshot.Create(skillId, RevisionId.New(), "fixture",
					[new PortableSkillFile("SKILL.md", "synthetic"u8.ToArray())])));
			return operationId;
		}

		var pending = await QueueAsync(listed);
		var offline = await QueueAsync(alsoListed);
		await database.MarkOutboxRetryAsync(offline, DateTimeOffset.UtcNow, "offline");
		var refused = await QueueAsync(listed);
		await database.MarkOutboxRetryAsync(refused, DateTimeOffset.UtcNow, "server_error");
		var conflicted = await QueueAsync(listed);
		await database.MarkOutboxConflictAsync(conflicted);
		var creation = await QueueAsync(listed, LocalOperationKind.Create);
		var replacement = await QueueAsync(listed);
		var unlisted = await QueueAsync(SkillId.New());

		Assert.Equal(0, await database.DeleteUnsentPublicationsAsync([], null));
		Assert.Equal(2, await database.DeleteUnsentPublicationsAsync([listed, alsoListed], replacement));
		var kept = (await database.ListOutstandingOutboxAsync()).Select(entry => entry.OperationId).ToHashSet();
		Assert.True(kept.SetEquals([refused, conflicted, creation, replacement, unlisted]));
		Assert.DoesNotContain(pending, kept);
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
	public async Task RecoveryPreservesPublishedSnapshot() {
		using var root = new TemporaryDirectory();
		var skillId = SkillId.New();
		var revisionId = RevisionId.New();
		var snapshot = PortableSkillSnapshot.Create(
			skillId,
			revisionId,
			"recovery",
			[new PortableSkillFile("payload.bin", [0, 255, 1, 0])]);
		var restarted = new LocalSnapshotStore(Path.Combine(root.Path, "snapshots"));
		await restarted.PublishAsync(snapshot);
		await restarted.RecoverAsync();
		await restarted.PublishAsync(snapshot);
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