using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;
using Skillhold.Agent;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSyncDurabilityTests
{
    [Fact]
    public async Task RestartPreservesZeroByteSupportingFileInSnapshotAndOutbox()
    {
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
        await using (var database = new LocalSyncDatabase(databasePath))
        {
            await database.EnqueueAsync(new LocalOutboxRequest(operationId, skillId, null,
                LocalOperationKind.Create, snapshot));
        }

        var restartedStore = new LocalSnapshotStore(snapshotRoot);
        var restoredSnapshot = await restartedStore.ReadAsync(skillId, revisionId);
        await using var restartedDatabase = new LocalSyncDatabase(databasePath);
        var restoredOutbox = await restartedDatabase.GetOutboxAsync(operationId);
        Assert.NotNull(restoredOutbox);
        foreach (var restored in new[] { restoredSnapshot, restoredOutbox.Snapshot })
        {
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
    public void EmptyFileStillRejectsMissingOrInvalidEncodedContent(string? encodedContent)
    {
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
    public async Task ConflictRowAndIdentityCommitTogetherAcrossRestart()
    {
        using var root = new TemporaryDirectory();
        var path = Path.Combine(root.Path, "state.sqlite3");
        var skillId = SkillId.New();
        var revisionId = RevisionId.New();
        var operationId = OperationId.New();
        var conflictId = Guid.NewGuid().ToString("D");
        var snapshot = PortableSkillSnapshot.Create(skillId, revisionId, "conflict",
            [new PortableSkillFile("SKILL.md", "incoming"u8.ToArray())]);
        await using (var database = new LocalSyncDatabase(path))
        {
            await database.UpsertSkillStateAsync(new LocalSkillState(skillId, revisionId,
                revisionId, revisionId, null, null, "conflict", "working", true, DateTimeOffset.UtcNow));
            await database.EnqueueAsync(new LocalOutboxRequest(operationId, skillId, revisionId,
                LocalOperationKind.Publish, snapshot));
            await database.RecordOutboxConflictAsync(operationId, conflictId,
                "revision_conflict", "Server conflict");
        }

        await using var restarted = new LocalSyncDatabase(path);
        Assert.Equal(conflictId, (await restarted.GetSkillStateAsync(skillId))!.ConflictId);
        Assert.Equal(LocalOutboxState.Conflict, (await restarted.GetOutboxAsync(operationId))!.State);
    }

    [Fact]
    public async Task RestartRetiresConflictAfterPostResolutionEditWasPersisted()
    {
        using var root = new TemporaryDirectory();
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(root.Path, "config"), Path.Combine(root.Path, "data"));
        Directory.CreateDirectory(paths.SharedRoot);
        var skillId = SkillId.New();
        var oldRevision = RevisionId.New();
        var resolvedRevision = RevisionId.New();
        var editedRevision = RevisionId.New();
        var operationId = OperationId.New();
        var snapshot = PortableSkillSnapshot.Create(skillId, editedRevision, "conflict",
            [new PortableSkillFile("SKILL.md", "incoming"u8.ToArray())]);
        await using (var database = new LocalSyncDatabase(paths.StateDatabasePath))
        {
            await database.UpsertSkillStateAsync(new LocalSkillState(skillId, editedRevision,
                oldRevision, resolvedRevision, null, null, "conflict",
                Path.Combine(paths.SharedRoot, "missing"), true, DateTimeOffset.UtcNow));
            await database.EnqueueAsync(new LocalOutboxRequest(operationId, skillId, oldRevision,
                LocalOperationKind.Publish, snapshot));
            await database.MarkOutboxConflictAsync(operationId);
        }

        using var api = new BackgroundServiceApiClient(new Uri("http://127.0.0.1:1"));
        await using var restarted = new BackgroundServiceReconciler(paths, api);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => restarted.ReconcileAsync(CancellationToken.None));
        await using var saved = new LocalSyncDatabase(paths.StateDatabasePath);
        Assert.Equal(LocalOutboxState.Succeeded, (await saved.GetOutboxAsync(operationId))!.State);
        Assert.Equal(resolvedRevision, (await saved.GetSkillStateAsync(skillId))!.BaseRevisionId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InterruptedRestoreFromTombstoneRecoversWithoutPreviousSnapshot(
        bool retainedTree, bool sqliteCommitted)
    {
        using var root = new TemporaryDirectory();
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(root.Path, "config"), Path.Combine(root.Path, "data"));
        Directory.CreateDirectory(paths.SharedRoot);
        var skillId = SkillId.New();
        var tombstoneRevision = RevisionId.New();
        var restoredRevision = RevisionId.New();
        var directory = Path.Combine(paths.SharedRoot, "restored");
        var snapshots = new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
        await using (var database = new LocalSyncDatabase(paths.StateDatabasePath))
        {
            await database.UpsertSkillStateAsync(new LocalSkillState(skillId, tombstoneRevision,
                tombstoneRevision, tombstoneRevision, null, tombstoneRevision,
                "restored", directory, false, DateTimeOffset.UtcNow));
        }

        if (retainedTree)
        {
            Directory.CreateDirectory(directory);
            await WorkingTreeMaterializer.WriteIdentityAsync(directory, skillId.Value, CancellationToken.None);
            File.WriteAllText(Path.Combine(directory, "SKILL.md"), "local edit after deletion");
        }

        var restored = PortableSkillSnapshot.Create(skillId, restoredRevision, "restored",
            [new PortableSkillFile("SKILL.md", "remote restore"u8.ToArray())]);
        await snapshots.PublishAsync(restored);
        var materializer = new WorkingTreeMaterializer(paths.StateRoot);
        await materializer.ApplyAsync(restored, directory, CancellationToken.None, tombstoneRevision,
            previousWasTombstone: true);
        if (sqliteCommitted)
        {
            await using var database = new LocalSyncDatabase(paths.StateDatabasePath);
            await database.UpsertSkillStateAsync(new LocalSkillState(skillId, restoredRevision,
                restoredRevision, restoredRevision, null, null,
                "restored", directory, false, DateTimeOffset.UtcNow));
        }

        using var api = new BackgroundServiceApiClient(new Uri("http://127.0.0.1:1"));
        await using var restarted = new BackgroundServiceReconciler(paths, api);
        await restarted.InitializeAsync(CancellationToken.None);

        var state = Assert.Single(await restarted.ListSkillStatesAsync(CancellationToken.None));
        var pending = await restarted.ListPendingAsync(CancellationToken.None);
        if (retainedTree)
        {
            Assert.Equal("local edit after deletion", File.ReadAllText(Path.Combine(directory, "SKILL.md")));
            Assert.Equal(tombstoneRevision, state.BaseRevisionId);
            Assert.Equal(tombstoneRevision, state.TombstoneRevisionId);
            var queued = Assert.Single(pending);
            Assert.Equal(tombstoneRevision, queued.ExpectedBaseRevisionId);
            Assert.Equal("local edit after deletion", Encoding.UTF8.GetString(queued.Snapshot.GetFile("SKILL.md").Content.Span));
        }
        else
        {
            Assert.Equal("remote restore", File.ReadAllText(Path.Combine(directory, "SKILL.md")));
            Assert.Equal(restoredRevision, state.AppliedRevisionId);
            Assert.Equal(restoredRevision, state.BaseRevisionId);
            Assert.Null(state.TombstoneRevisionId);
            Assert.Empty(pending);
        }
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(paths.StateRoot, "apply-journals"), "*.json"));
    }

    [Fact]
    public async Task InterruptedApplyRejectsMissingOrdinaryPreviousSnapshot()
    {
        using var root = new TemporaryDirectory();
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(root.Path, "config"), Path.Combine(root.Path, "data"));
        Directory.CreateDirectory(paths.SharedRoot);
        var skillId = SkillId.New();
        var oldRevision = RevisionId.New();
        var newRevision = RevisionId.New();
        var directory = Path.Combine(paths.SharedRoot, "recovery");
        Directory.CreateDirectory(directory);
        await WorkingTreeMaterializer.WriteIdentityAsync(directory, skillId.Value, CancellationToken.None);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), "local edit");
        await using (var database = new LocalSyncDatabase(paths.StateDatabasePath))
        {
            await database.UpsertSkillStateAsync(new LocalSkillState(skillId, oldRevision,
                oldRevision, oldRevision, null, null, "recovery", directory, false, DateTimeOffset.UtcNow));
        }

        var restored = PortableSkillSnapshot.Create(skillId, newRevision, "recovery",
            [new PortableSkillFile("SKILL.md", "remote"u8.ToArray())]);
        var snapshots = new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
        await snapshots.PublishAsync(restored);
        await new WorkingTreeMaterializer(paths.StateRoot).ApplyAsync(restored, directory,
            CancellationToken.None, oldRevision);

        using var api = new BackgroundServiceApiClient(new Uri("http://127.0.0.1:1"));
        await using var restarted = new BackgroundServiceReconciler(paths, api);
        await Assert.ThrowsAnyAsync<IOException>(() => restarted.InitializeAsync(CancellationToken.None));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(paths.StateRoot, "apply-journals"), "*.json"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedApplyRepairsSqliteOfflineBeforeScanning(bool tombstone)
    {
        using var root = new TemporaryDirectory();
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(root.Path, "config"), Path.Combine(root.Path, "data"));
        Directory.CreateDirectory(paths.SharedRoot);
        var skillId = SkillId.New();
        var oldRevision = RevisionId.New();
        var newRevision = RevisionId.New();
        var directory = Path.Combine(paths.SharedRoot, "recovery");
        Directory.CreateDirectory(directory);
        await WorkingTreeMaterializer.WriteIdentityAsync(directory, skillId.Value, CancellationToken.None);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), "old");
        var oldSnapshot = new LocalSkillScanner().Scan(directory, skillId, "recovery", oldRevision);
        var snapshots = new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
        await snapshots.PublishAsync(oldSnapshot);
        await using (var database = new LocalSyncDatabase(paths.StateDatabasePath))
        {
            await database.UpsertSkillStateAsync(new LocalSkillState(skillId, oldRevision,
                oldRevision, oldRevision, null, null, "recovery", directory, false, DateTimeOffset.UtcNow));
        }

        var materializer = new WorkingTreeMaterializer(paths.StateRoot);
        if (tombstone)
        {
            await materializer.ApplyTombstoneAsync(skillId, newRevision, directory, CancellationToken.None);
        }
        else
        {
            var next = PortableSkillSnapshot.Create(skillId, newRevision, "recovery",
                [new PortableSkillFile("SKILL.md", "remote"u8.ToArray())]);
            await snapshots.PublishAsync(next);
            await materializer.ApplyAsync(next, directory, CancellationToken.None);
        }

        using var api = new BackgroundServiceApiClient(new Uri("http://127.0.0.1:1"));
        await using var restarted = new BackgroundServiceReconciler(paths, api);
        await restarted.InitializeAsync(CancellationToken.None);
        var state = Assert.Single(await restarted.ListSkillStatesAsync(CancellationToken.None));
        Assert.Equal(newRevision, state.AppliedRevisionId);
        Assert.Equal(newRevision, state.BaseRevisionId);
        Assert.Equal(tombstone ? newRevision : null, state.TombstoneRevisionId);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(paths.StateRoot, "apply-journals"), "*.json"));

        // A later local edit must start from the recovered remote revision.
        if (!tombstone)
        {
            File.WriteAllText(Path.Combine(directory, "SKILL.md"), "edited after crash");
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => restarted.ReconcileAsync(CancellationToken.None));
            var queued = Assert.Single(await restarted.ListPendingAsync(CancellationToken.None));
            Assert.Equal(newRevision, queued.ExpectedBaseRevisionId);
            Assert.Equal("edited after crash", Encoding.UTF8.GetString(queued.Snapshot.GetFile("SKILL.md").Content.Span));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task InterruptedApplyPreservesLateWritesToDisplacedTree(bool tombstone, bool sqliteCommitted)
    {
        using var root = new TemporaryDirectory();
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(root.Path, "config"), Path.Combine(root.Path, "data"));
        Directory.CreateDirectory(paths.SharedRoot);
        var skillId = SkillId.New();
        var oldRevision = RevisionId.New();
        var newRevision = RevisionId.New();
        var directory = Path.Combine(paths.SharedRoot, "recovery");
        Directory.CreateDirectory(directory);
        await WorkingTreeMaterializer.WriteIdentityAsync(directory, skillId.Value, CancellationToken.None);
        File.WriteAllText(Path.Combine(directory, "SKILL.md"), "old");
        var snapshots = new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
        await snapshots.PublishAsync(new LocalSkillScanner().Scan(directory, skillId, "recovery", oldRevision));
        await using (var database = new LocalSyncDatabase(paths.StateDatabasePath))
        {
            await database.UpsertSkillStateAsync(new LocalSkillState(skillId, oldRevision,
                oldRevision, oldRevision, null, null, "recovery", directory, false, DateTimeOffset.UtcNow));
        }

        var materializer = new WorkingTreeMaterializer(paths.StateRoot);
        var retained = tombstone
            ? await materializer.ApplyTombstoneAsync(skillId, newRevision, directory, CancellationToken.None,
                oldRevision)
            : await materializer.ApplyAsync(PortableSkillSnapshot.Create(skillId, newRevision, "recovery",
                [new PortableSkillFile("SKILL.md", "remote"u8.ToArray())]), directory, CancellationToken.None,
                oldRevision);
        Assert.NotNull(retained);
        File.WriteAllText(Path.Combine(retained!, "SKILL.md"), "late local edit");
        if (sqliteCommitted)
        {
            await using var database = new LocalSyncDatabase(paths.StateDatabasePath);
            await database.UpsertSkillStateAsync(new LocalSkillState(skillId, newRevision,
                newRevision, newRevision, null, tombstone ? newRevision : null,
                "recovery", directory, false, DateTimeOffset.UtcNow));
        }

        using var api = new BackgroundServiceApiClient(new Uri("http://127.0.0.1:1"));
        await using var restarted = new BackgroundServiceReconciler(paths, api);
        await restarted.InitializeAsync(CancellationToken.None);
        Assert.Equal("late local edit", File.ReadAllText(Path.Combine(directory, "SKILL.md")));
        var queued = Assert.Single(await restarted.ListPendingAsync(CancellationToken.None));
        Assert.Equal(oldRevision, queued.ExpectedBaseRevisionId);
        Assert.Equal("late local edit", Encoding.UTF8.GetString(queued.Snapshot.GetFile("SKILL.md").Content.Span));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(paths.StateRoot, "apply-journals"), "*.json"));
    }

    [Fact]
    public async Task OutboxSurvivesRestartDeduplicatesAndKeepsImmutableBytes()
    {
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

        await using (var database = new LocalSyncDatabase(Path.Combine(root.Path, "state.sqlite3")))
        {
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

        await using (var restarted = new LocalSyncDatabase(Path.Combine(root.Path, "state.sqlite3")))
        {
            var saved = await restarted.GetOutboxAsync(operationId);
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

        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite,
                File.GetUnixFileMode(Path.Combine(root.Path, "state.sqlite3")));
        }
    }

    [Fact]
    public async Task EventCursorAndOperationResultAreIdempotent()
    {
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
        var result = new LocalOperationResult(operationId, "accepted", "{\"revision\":1}", DateTimeOffset.UtcNow);
        Assert.Equal(result, await database.RecordOperationResultAsync(result));
        Assert.Equal(result, await database.RecordOperationResultAsync(result));
        Assert.Equal(result, await database.GetOperationResultAsync(operationId));
    }

    [Fact]
    public async Task SnapshotRecoveryFinishesAfterPublicationMoveInterruption()
    {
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
        if (!OperatingSystem.IsWindows())
        {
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

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"skillhold-local-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (DirectoryNotFoundException)
            {
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
