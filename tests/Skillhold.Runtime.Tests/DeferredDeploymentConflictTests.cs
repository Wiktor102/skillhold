using System.Net.Http.Json;
using Skillhold.Agent;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class DeferredDeploymentConflictTests
{
    [Theory]
    [InlineData(LibraryConflictResolution.KeepCanonical)]
    [InlineData(LibraryConflictResolution.UseIncoming)]
    [InlineData(LibraryConflictResolution.KeepBoth)]
    public async Task ResolutionBeforeDeferredReplaySurvivesRestart(LibraryConflictResolution resolution)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Deferred copy device");
        var paths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "config"), Path.Combine(fixture.Root, "data"));
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills", new(Guid.NewGuid(), "Deferred copy", [File("base")], null));
        using var api = fixture.CreateApi(enrolled.Credential);
        var skillId = new SkillId(created.SkillId);
        var operationId = OperationId.New();
        var unrelatedOperation = OperationId.New();
        await using (var sync = new BackgroundServiceReconciler(paths, api))
        {
            _ = await sync.ReconcileAsync(CancellationToken.None);
            var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
                $"/api/library/skills/{created.SkillId:D}/revisions",
                new(Guid.NewGuid(), created.RevisionId!.Value, "Deferred copy", [File("winner")], null));
            await using var database = new LocalSyncDatabase(paths.StateDatabasePath);
            await database.EnqueueAsync(new(operationId, skillId, new RevisionId(created.RevisionId.Value),
                LocalOperationKind.DeploymentPublish, PortableSkillSnapshot.Create(skillId, RevisionId.New(),
                    "Deferred copy", [new("SKILL.md", "incoming"u8.ToArray())])));
            // The server accepts the operation, but its response does not reach the client.
            _ = await api.PublishAsync(created.SkillId,
                new(operationId.Value, created.RevisionId.Value, "Deferred copy", [File("incoming")], "background-service"), CancellationToken.None);
            await database.MarkOutboxRetryAsync(operationId, DateTimeOffset.UtcNow.AddHours(1), "offline", "Lost response");
            var conflict = Assert.Single((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>(
                "/api/library/conflicts"))!.Conflicts);
            await database.EnqueueAsync(new(unrelatedOperation, skillId, new RevisionId(created.RevisionId.Value),
                LocalOperationKind.DeploymentPublish, PortableSkillSnapshot.Create(skillId, RevisionId.New(),
                    "Deferred copy", [new("SKILL.md", "other incoming"u8.ToArray())])));
            _ = await api.PublishAsync(created.SkillId,
                new(unrelatedOperation.Value, created.RevisionId.Value, "Deferred copy", [File("other incoming")], "background-service"), CancellationToken.None);
            await database.MarkOutboxRetryAsync(unrelatedOperation, DateTimeOffset.UtcNow.AddHours(1), "offline", "Lost response");
            _ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
                $"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
                new(Guid.NewGuid(), winner.RevisionId!.Value, resolution,
                    resolution == LibraryConflictResolution.KeepBoth ? "Incoming copy" : null));
            _ = await sync.ReconcileAsync(CancellationToken.None);
            Assert.Equal(LocalOutboxState.Failed, (await database.GetOutboxAsync(operationId))!.State);
            Assert.True(await database.HasConflictResolutionAsync(skillId, conflict.ConflictId));
            Assert.False(await database.HasConflictResolutionAsync(skillId, Guid.NewGuid()));
            Assert.False(await database.HasConflictResolutionAsync(SkillId.New(), conflict.ConflictId));
        }

        await using (var database = new LocalSyncDatabase(paths.StateDatabasePath))
        {
            await database.MarkOutboxRetryAsync(operationId, DateTimeOffset.UtcNow.AddSeconds(-1), "offline", "Retry now");
            await database.MarkOutboxRetryAsync(unrelatedOperation, DateTimeOffset.UtcNow.AddSeconds(-1), "offline", "Retry now");
        }
        await using var restarted = new BackgroundServiceReconciler(paths, api);
        var result = await restarted.ReconcileAsync(CancellationToken.None);
        Assert.Equal(1, result.Conflicts);
        Assert.Contains(await restarted.ListPendingAsync(CancellationToken.None),
            row => row.OperationId == unrelatedOperation && row.State == LocalOutboxState.Conflict);
        Assert.DoesNotContain(await restarted.ListPendingAsync(CancellationToken.None), row => row.OperationId == operationId);
        await using var durable = new LocalSyncDatabase(paths.StateDatabasePath);
        Assert.Equal(LocalOutboxState.Succeeded, (await durable.GetOutboxAsync(operationId))!.State);
        Assert.Equal("deployment-resolved", (await durable.GetOperationResultAsync(operationId))!.Outcome);
    }

    private static LibraryFileInput File(string content) => new("SKILL.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(content)));
}
