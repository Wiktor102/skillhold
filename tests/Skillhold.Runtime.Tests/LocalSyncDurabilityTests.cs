using System.Text;
using Skillhold.Contracts;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class LocalSyncDurabilityTests
{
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
