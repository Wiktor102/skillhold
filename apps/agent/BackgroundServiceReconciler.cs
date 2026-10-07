using System.Net;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.Notifications;
using Skillhold.SyncCore;

namespace Skillhold.Agent;

public sealed record ReconciliationResult(
    int UploadedOperations,
    int AppliedChanges,
    int Conflicts,
    int PendingOperations,
    int FailedOperations,
    long Cursor);

public sealed class BackgroundServiceReconciler : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly BackgroundServicePaths paths;
    private readonly BackgroundServiceApiClient api;
    private readonly LocalSyncDatabase database;
    private readonly LocalSnapshotStore snapshots;
    private readonly LocalSkillScanner scanner = new();
    private readonly PortableLibraryLimits limits = PortableLibraryLimits.Default;
    private readonly WorkingTreeMaterializer materializer;
    private readonly NotificationJournal notifications;
    private readonly Guid? deviceId;
    private readonly string? deviceName;
    private readonly SemaphoreSlim gate = new(1, 1);

    public BackgroundServiceReconciler(
        BackgroundServicePaths paths,
        BackgroundServiceApiClient api,
        Guid? deviceId = null,
        string? deviceName = null)
    {
        this.paths = paths;
        this.api = api;
        this.deviceId = deviceId;
        this.deviceName = deviceName;
        database = new LocalSyncDatabase(paths.StateDatabasePath);
        snapshots = new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
        materializer = new WorkingTreeMaterializer(paths.StateRoot);
        notifications = new NotificationJournal(Path.Combine(paths.StateRoot, "notifications.sqlite3"));
    }

    public NotificationJournal NotificationJournal => notifications;
    internal Guid? NotificationDeviceId => deviceId;
    internal string? NotificationDeviceName => deviceName;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.SharedRoot);
        await notifications.InitializeAsync(cancellationToken);
        await database.InitializeAsync(cancellationToken);
        await snapshots.RecoverAsync(cancellationToken);
        foreach (var pending in await materializer.RecoverAsync(cancellationToken))
        {
            await RecoverAppliedStateAsync(pending, cancellationToken);
        }
    }

    public async Task<ReconciliationResult> ReconcileAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await InitializeAsync(cancellationToken);
            await RetireResolvedOutboxAsync(cancellationToken);
            await CaptureWorkingTreeChangesAsync(cancellationToken);
            var (uploaded, _) = await UploadPendingAsync(cancellationToken);
            var (applied, _) = await PullChangesAsync(cancellationToken);
            var outstanding = await database.ListOutstandingOutboxAsync(cancellationToken);
            return new(
                uploaded,
                applied,
                outstanding.Count(entry => entry.State == LocalOutboxState.Conflict),
                outstanding.Count(entry => entry.State is LocalOutboxState.Pending or LocalOutboxState.InFlight or LocalOutboxState.Failed),
                outstanding.Count(entry => entry.State == LocalOutboxState.Rejected),
                await database.GetServerCursorAsync(cancellationToken));
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<IReadOnlyList<LocalSkillState>> ListSkillStatesAsync(CancellationToken cancellationToken) =>
        database.ListSkillStatesAsync(cancellationToken);

    public Task<IReadOnlyList<LocalOutboxEntry>> ListPendingAsync(CancellationToken cancellationToken) =>
        database.ListOutstandingOutboxAsync(cancellationToken);

    public async Task CaptureLocalChangesAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            await RetireResolvedOutboxAsync(cancellationToken);
            await CaptureWorkingTreeChangesAsync(cancellationToken);
        }
        finally { gate.Release(); }
    }

    public async Task QueueDeploymentEditAsync(OperationId operationId, RevisionId expectedRevision,
        PortableSkillSnapshot snapshot, CancellationToken ct)
    {
        await database.EnqueueAsync(new LocalOutboxRequest(operationId, snapshot.SkillId,
            expectedRevision, LocalOperationKind.DeploymentPublish, snapshot), ct);
    }

    public async Task<bool> IsDeploymentEditReplaceableAsync(OperationId operationId, CancellationToken ct) =>
        (await database.GetOperationResultAsync(operationId, ct))?.Outcome is "deployment-resolved" or "published";

    public async Task QueuePromotionAsync(OperationId operationId, PortableSkillSnapshot snapshot, CancellationToken ct)
    {
        await database.EnqueueAsync(new LocalOutboxRequest(operationId, snapshot.SkillId,
            null, LocalOperationKind.Create, snapshot), ct);
    }

    private async Task RetireResolvedOutboxAsync(CancellationToken cancellationToken)
    {
        foreach (var entry in await database.ListOutstandingOutboxAsync(cancellationToken))
        {
            if (entry.State != LocalOutboxState.Conflict || entry.Kind == LocalOperationKind.DeploymentPublish)
            {
                continue;
            }

            var state = await database.GetSkillStateAsync(entry.SkillId, cancellationToken);
            if (state is not null && state.ConflictId is null &&
                state.BaseRevisionId is { } resolvedBase &&
                resolvedBase != entry.ExpectedBaseRevisionId)
            {
                await database.CompleteOutboxAsync(entry.OperationId, "resolved", cancellationToken: cancellationToken);
            }
        }
    }

    private async Task CaptureWorkingTreeChangesAsync(CancellationToken cancellationToken)
    {
        var states = (await database.ListSkillStatesAsync(cancellationToken))
            .ToDictionary(state => state.SkillId);
        var seen = new HashSet<SkillId>();
        foreach (var directory in Directory.EnumerateDirectories(paths.SharedRoot).Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existingId = await WorkingTreeMaterializer.ReadIdentityAsync(directory, cancellationToken);
            var skillId = existingId ?? SkillId.New();
            if (existingId is null)
            {
                await WorkingTreeMaterializer.WriteIdentityAsync(directory, skillId.Value, cancellationToken);
            }
            if (!seen.Add(skillId))
            {
                throw new InvalidDataException($"More than one working directory claims skill {skillId}.");
            }

            states.TryGetValue(skillId, out var state);
            var name = WorkingName(directory, skillId, state);
            var scanned = await scanner.ScanAsync(directory, skillId, name, cancellationToken: cancellationToken);
            if (await MatchesAppliedAsync(scanned, state, cancellationToken))
            {
                continue;
            }

            if (state?.IsDirty == true && state.WorkingDirectory == directory)
            {
                continue;
            }

            var kind = state is null ? LocalOperationKind.Create : LocalOperationKind.Publish;
            var operationId = OperationId.New();
            await snapshots.PublishAsync(scanned, cancellationToken);
            await database.EnqueueAsync(
                new LocalOutboxRequest(operationId, skillId, state?.BaseRevisionId, kind, scanned),
                cancellationToken);
            await database.UpsertSkillStateAsync(new LocalSkillState(
                skillId,
                scanned.RevisionId,
                state?.AppliedRevisionId,
                state?.BaseRevisionId,
                state?.ConflictId,
                state?.TombstoneRevisionId,
                name,
                directory,
                IsDirty: true,
                DateTimeOffset.UtcNow), cancellationToken);
        }

        foreach (var state in states.Values.Where(state => !seen.Contains(state.SkillId)))
        {
            if (state.TombstoneRevisionId is not null || state.IsDirty || state.BaseRevisionId is null)
            {
                continue;
            }

            var relocated = await ConfirmMissingWorkingDirectoryAsync(state.SkillId, cancellationToken);
            if (relocated is not null)
            {
                await database.UpsertSkillStateAsync(state with
                {
                    WorkingDirectory = relocated,
                    UpdatedAt = DateTimeOffset.UtcNow,
                }, cancellationToken);
                continue;
            }

            var tombstone = PortableSkillSnapshot.Create(
                state.SkillId,
                RevisionId.New(),
                state.Name ?? state.SkillId.ToString(),
                [],
                SkillScope.Shared);
            var operationId = OperationId.New();
            await snapshots.PublishAsync(tombstone, cancellationToken);
            await database.EnqueueAsync(
                new LocalOutboxRequest(
                    operationId,
                    state.SkillId,
                    state.BaseRevisionId,
                    LocalOperationKind.Delete,
                    tombstone),
                cancellationToken);
            await database.UpsertSkillStateAsync(state with
            {
                LocalRevisionId = tombstone.RevisionId,
                IsDirty = true,
                UpdatedAt = DateTimeOffset.UtcNow,
            }, cancellationToken);
        }
    }

    private async Task RecoverAppliedStateAsync(
        WorkingTreeMaterializer.PendingApply pending, CancellationToken cancellationToken)
    {
        if (pending.RevisionId is not { } revisionId)
        {
            throw new InvalidDataException("An application journal has no revision.");
        }

        var state = await database.GetSkillStateAsync(pending.SkillId, cancellationToken);
        var expectedRetained = pending.ExpectedRetainedRevisionId is { } expectedRevision
            ? await snapshots.ReadAsync(pending.SkillId, expectedRevision, cancellationToken)
            : null;
        // Older journals have no prior-tombstone marker. Their absent snapshot
        // is ambiguous after SQLite has committed, so retain any displaced tree.
        var previousSnapshotMissing = pending.PreviousRevisionId is { } previousRevisionId &&
            !snapshots.Exists(pending.SkillId, previousRevisionId);
        var previousWasTombstone = pending.PreviousWasTombstone == true ||
            (pending.PreviousWasTombstone is null && previousSnapshotMissing);
        var previousSnapshot = expectedRetained ?? (!previousWasTombstone && pending.PreviousRevisionId is { } previousRevision
            ? await snapshots.ReadAsync(pending.SkillId, previousRevision, cancellationToken)
            : null);
        var previousState = state is not null && pending.PreviousRevisionId is { } previous
            ? state with
            {
                AppliedRevisionId = previous,
                BaseRevisionId = previous,
                TombstoneRevisionId = previousWasTombstone ? previous : null,
                Name = previousSnapshot?.Name ?? state.Name,
            }
            : state is not null && previousSnapshot is not null
                ? state with { Name = previousSnapshot.Name }
                : state;
        if (previousState is not null && Directory.Exists(pending.RetainedPath) &&
            (expectedRetained is null
                ? previousWasTombstone || await RetainedTreeChangedAsync(previousState, pending.RetainedPath, cancellationToken)
                : await RetainedTreeChangedAsync(previousState, pending.RetainedPath, expectedRetained, cancellationToken)))
        {
            await materializer.RestoreRetainedAsync(
                pending.DestinationPath, pending.RetainedPath, cancellationToken);
            if (expectedRetained is not null)
            {
                var current = await scanner.ScanAsync(pending.DestinationPath, pending.SkillId,
                    expectedRetained.Name, cancellationToken: cancellationToken);
                var conflict = (await database.ListOutstandingOutboxAsync(cancellationToken))
                    .FirstOrDefault(entry => entry.SkillId == pending.SkillId &&
                        entry.State == LocalOutboxState.Conflict && entry.Snapshot.RevisionId == expectedRetained.RevisionId);
                if (conflict is not null)
                {
                    await QueuePostResolutionEditAsync(previousState, current, revisionId,
                        pending.DestinationPath, conflict, cancellationToken);
                }
                else
                {
                    _ = await PreserveDirtyWorkingTreeAsync(previousState with
                    {
                        AppliedRevisionId = revisionId,
                        BaseRevisionId = revisionId,
                        ConflictId = null,
                    }, pending.DestinationPath, cancellationToken);
                }
            }
            else
            {
                _ = await PreserveDirtyWorkingTreeAsync(previousState, pending.DestinationPath, cancellationToken);
            }
            materializer.Complete(pending.SkillId, revisionId);
            return;
        }
        if (state?.AppliedRevisionId != revisionId)
        {
            var name = pending.IsTombstone
                ? state?.Name ?? ReadWorkingName(pending.DestinationPath, pending.SkillId)
                : (await snapshots.ReadAsync(pending.SkillId, revisionId, cancellationToken)).Name;
            await database.UpsertSkillStateAsync(new LocalSkillState(
                pending.SkillId, revisionId, revisionId, revisionId, null,
                pending.IsTombstone ? revisionId : null, name, pending.DestinationPath,
                IsDirty: false, DateTimeOffset.UtcNow), cancellationToken);
        }

        // The journal survives the SQLite commit. A later scan compares the
        // working tree with the applied snapshot and queues any subsequent edit.
        materializer.Complete(pending.SkillId, revisionId);
    }

    private async Task<string?> FindWorkingDirectoryAsync(
        SkillId skillId,
        CancellationToken cancellationToken)
    {
        foreach (var directory in Directory.EnumerateDirectories(paths.SharedRoot).Order(StringComparer.Ordinal))
        {
            if (await WorkingTreeMaterializer.ReadIdentityAsync(directory, cancellationToken) == skillId)
            {
                return directory;
            }
        }

        return null;
    }

    private async Task<string?> ConfirmMissingWorkingDirectoryAsync(
        SkillId skillId,
        CancellationToken cancellationToken)
    {
        // The initial full scan already observed the directory as missing. Two
        // delayed full rescans keep an atomic rename or editor save from being
        // mistaken for an intentional deletion.
        for (var scan = 0; scan < 2; scan++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            var relocated = await FindWorkingDirectoryAsync(skillId, cancellationToken);
            if (relocated is not null)
            {
                return relocated;
            }
        }

        return null;
    }

    private async Task<bool> MatchesAppliedAsync(
        PortableSkillSnapshot scanned,
        LocalSkillState? state,
        CancellationToken cancellationToken)
    {
        if (state?.AppliedRevisionId is not { } applied || !snapshots.Exists(state.SkillId, applied))
        {
            return false;
        }

        var snapshot = await snapshots.ReadAsync(state.SkillId, applied, cancellationToken);
        return FilesEqual(snapshot, scanned);
    }

    private async Task<(int Uploaded, int Conflicts)> UploadPendingAsync(CancellationToken cancellationToken)
    {
        var uploaded = 0;
        var conflicts = 0;
        foreach (var entry in await database.ClaimPendingOutboxAsync(cancellationToken: cancellationToken))
        {
            try
            {
                var files = entry.Snapshot.Files
                    .Select(file => new LibraryFileInput(
                        file.RelativePath,
                        Convert.ToBase64String(file.Content.Span),
                        file.IsExecutable))
                    .ToArray();
                LibraryMutationResponse response = entry.Kind switch
                {
                    LocalOperationKind.Create => await api.CreateAsync(
                        new DeviceCreateSkillRequest(
                            entry.OperationId.Value,
                            entry.SkillId.Value,
                            entry.Snapshot.Name,
                            files,
                            "background-service"),
                        cancellationToken),
                    LocalOperationKind.Publish or LocalOperationKind.DeploymentPublish => await api.PublishAsync(
                        entry.SkillId.Value,
                        new PublishSkillRevisionRequest(
                            entry.OperationId.Value,
                            entry.ExpectedBaseRevisionId?.Value ?? Guid.Empty,
                            entry.Snapshot.Name,
                            files,
                            "background-service"),
                        cancellationToken),
                    LocalOperationKind.Delete => await api.DeleteAsync(
                        entry.SkillId.Value,
                        new DeleteSkillRequest(
                            entry.OperationId.Value,
                            entry.ExpectedBaseRevisionId?.Value ?? Guid.Empty),
                        cancellationToken),
                    _ => throw new NotSupportedException($"Local operation {entry.Kind} is not supported by protocol 1."),
                };
                if (response.Outcome == "conflict")
                {
                    conflicts++;
                    if (entry.Kind == LocalOperationKind.DeploymentPublish)
                    {
                        var deploymentConflictId = response.ConflictId ??
                            throw new InvalidDataException("A deployment conflict requires an ID.");
                        // The resolution can precede replay of a publication whose response was lost.
                        if (await database.HasConflictResolutionAsync(entry.SkillId, deploymentConflictId, cancellationToken))
                        {
                            await database.CompleteOutboxAsync(entry.OperationId, "deployment-resolved",
                                cancellationToken: cancellationToken);
                            continue;
                        }
                        await database.MarkOutboxConflictAsync(entry.OperationId, "revision_conflict",
                            deploymentConflictId.ToString("D"),
                            cancellationToken);
                    }
                    else
                    {
                        await database.RecordOutboxConflictAsync(
                            entry.OperationId,
                            response.ConflictId?.ToString("D") ??
                                throw new InvalidDataException("A conflict response requires a conflict ID."),
                            "revision_conflict",
                            $"Server conflict {response.ConflictId:D}",
                            cancellationToken);
                    }
                    var state = await database.GetSkillStateAsync(entry.SkillId, cancellationToken);

                    await notifications.AppendAsync(new NotificationEvent(
                        response.ConflictId is { } conflictId
                            ? $"conflict:{conflictId:D}"
                            : $"operation:{entry.OperationId.Value:D}:conflict",
                        NotificationKind.Conflict,
                        NotificationOrigin.BackgroundService,
                        deviceId,
                        deviceName,
                        entry.SkillId.Value,
                        state?.Name,
                        response.RevisionId,
                        response.ConflictId ?? entry.SkillId.Value,
                        "revision_conflict"), cancellationToken);

                    await api.AcknowledgeAsync(new(
                        entry.OperationId.Value,
                        entry.SkillId.Value,
                        state?.AppliedRevisionId?.Value,
                        "conflict",
                        "revision_conflict",
                        "The local edit was preserved as a server conflict."), cancellationToken);
                    continue;
                }

                if (response.RevisionId is { } responseRevisionId)
                {
                    await notifications.ResolveEntityAsync(entry.OperationId.Value, cancellationToken);
                    var serverSnapshot = PortableSkillSnapshot.Create(
                        entry.SkillId,
                        new RevisionId(responseRevisionId),
                        entry.Snapshot.Name,
                        entry.Snapshot.Files,
                        SkillScope.Shared);
                    await snapshots.PublishAsync(serverSnapshot, cancellationToken);
                    var state = await database.GetSkillStateAsync(entry.SkillId, cancellationToken);
                    if (state is not null && entry.Kind != LocalOperationKind.DeploymentPublish)
                    {
                        var hasNewerDirtySnapshot = state.IsDirty && state.LocalRevisionId != entry.Snapshot.RevisionId;
                        var nextState = hasNewerDirtySnapshot
                            ? state with
                            {
                                AppliedRevisionId = new RevisionId(responseRevisionId),
                                BaseRevisionId = new RevisionId(responseRevisionId),
                                UpdatedAt = DateTimeOffset.UtcNow,
                            }
                            : state with
                            {
                                LocalRevisionId = new RevisionId(responseRevisionId),
                                AppliedRevisionId = new RevisionId(responseRevisionId),
                                BaseRevisionId = new RevisionId(responseRevisionId),
                                IsDirty = false,
                                UpdatedAt = DateTimeOffset.UtcNow,
                            };
                        if (!hasNewerDirtySnapshot &&
                            state.WorkingDirectory is { } workingDirectory &&
                            Directory.Exists(workingDirectory))
                        {
                            var current = await scanner.ScanAsync(
                                workingDirectory,
                                entry.SkillId,
                                WorkingName(workingDirectory, entry.SkillId, state),
                                cancellationToken: cancellationToken);
                            if (!FilesEqual(current, entry.Snapshot))
                            {
                                await snapshots.PublishAsync(current, cancellationToken);
                                await database.EnqueueAsync(new LocalOutboxRequest(
                                    OperationId.New(),
                                    entry.SkillId,
                                    new RevisionId(responseRevisionId),
                                    LocalOperationKind.Publish,
                                    current), cancellationToken);
                                nextState = nextState with
                                {
                                    LocalRevisionId = current.RevisionId,
                                    IsDirty = true,
                                };
                            }
                        }

                        await database.UpsertSkillStateAsync(nextState, cancellationToken);
                    }

                    if (entry.Kind != LocalOperationKind.DeploymentPublish)
                    {
                        await api.AcknowledgeAsync(new(
                            entry.OperationId.Value,
                            entry.SkillId.Value,
                            responseRevisionId,
                            "applied"), cancellationToken);
                    }
                }

                await database.CompleteOutboxAsync(
                    entry.OperationId,
                    response.Outcome,
                    JsonSerializer.Serialize(response, JsonOptions),
                    cancellationToken);

                uploaded++;
            }
            catch (BackgroundServiceApiException exception) when (IsRetryable(exception.StatusCode))
            {
                await database.MarkOutboxRetryAsync(
                    entry.OperationId,
                    DateTimeOffset.UtcNow + RetryDelay(entry.AttemptCount),
                    exception.Code,
                    exception.Message,
                    cancellationToken);
            }
            catch (BackgroundServiceApiException exception) when (
                exception.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            {
                await database.MarkOutboxRejectedAsync(
                    entry.OperationId,
                    exception.Code,
                    exception.Message,
                    cancellationToken);
                await notifications.AppendAsync(new NotificationEvent(
                    $"operation:{entry.OperationId.Value:D}:failure",
                    NotificationKind.Failure,
                    NotificationOrigin.BackgroundService,
                    deviceId,
                    deviceName,
                    entry.SkillId.Value,
                    (await database.GetSkillStateAsync(entry.SkillId, cancellationToken))?.Name,
                    EntityId: entry.OperationId.Value,
                    Code: exception.Code), cancellationToken);
                if (entry.ExpectedBaseRevisionId is { } failedBase)
                {
                    await api.AcknowledgeAsync(new(
                        entry.OperationId.Value,
                        entry.SkillId.Value,
                        failedBase.Value,
                        "failed",
                        exception.Code,
                        exception.Message), cancellationToken);
                }
            }
            catch (HttpRequestException exception)
            {
                await database.MarkOutboxRetryAsync(
                    entry.OperationId,
                    DateTimeOffset.UtcNow + RetryDelay(entry.AttemptCount),
                    "offline",
                    exception.Message,
                    cancellationToken);
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                await database.MarkOutboxRetryAsync(
                    entry.OperationId,
                    DateTimeOffset.UtcNow + RetryDelay(entry.AttemptCount),
                    "timeout",
                    exception.Message,
                    cancellationToken);
            }
        }

        return (uploaded, conflicts);
    }

    private async Task<(int Applied, int Conflicts)> PullChangesAsync(CancellationToken cancellationToken)
    {
        var applied = 0;
        var conflicts = 0;
        var cursor = await database.GetServerCursorAsync(cancellationToken);
        while (true)
        {
            var page = await api.ListChangesAsync(cursor, 100, cancellationToken);
            foreach (var change in page.Changes.OrderBy(change => change.Cursor))
            {
                if (change.Cursor <= cursor)
                {
                    continue;
                }

                if (change.Kind == "conflict-detected")
                {
                    await RecordLibraryNotificationAsync(change, conflict: true, cancellationToken);
                    await database.RecordProcessedEventAsync(change.EventId, change.Cursor, cancellationToken: cancellationToken);
                    cursor = change.Cursor;
                    continue;
                }

                await RecordLibraryNotificationAsync(change, conflict: false, cancellationToken);
                (bool Applied, bool Conflict) changed;
                try
                {
                    changed = await ApplyRemoteChangeAsync(change, cancellationToken);
                }
                catch (BackgroundServiceApiException exception) when (
                    exception.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
                {
                    await notifications.AppendAsync(new NotificationEvent(
                        $"event:{change.EventId:D}:failure",
                        NotificationKind.Failure,
                        NotificationOrigin.BackgroundService,
                        deviceId,
                        deviceName,
                        change.SkillId,
                        null,
                        change.RevisionId,
                        change.SkillId,
                        exception.Code,
                        change.CommittedAt), cancellationToken);
                    throw;
                }
                catch (HttpRequestException)
                {
                    await notifications.AppendAsync(new NotificationEvent(
                        $"event:{change.EventId:D}:failure",
                        NotificationKind.Failure,
                        NotificationOrigin.BackgroundService,
                        deviceId,
                        deviceName,
                        change.SkillId,
                        null,
                        change.RevisionId,
                        change.SkillId,
                        "offline",
                        change.CommittedAt), cancellationToken);
                    throw;
                }
                await notifications.ResolveAsync($"event:{change.EventId:D}:failure", cancellationToken);
                if (change.Kind == "conflict-resolved" && change.ConflictId is { } resolvedId)
                {
                    await notifications.ResolveEntityAsync(resolvedId, cancellationToken);
                    // Persist the exact identity before advancing the event cursor, including
                    // when the delayed publication has not yet revealed its conflict ID.
                    await database.RecordConflictResolutionAsync(new SkillId(change.SkillId), resolvedId, cancellationToken);
                    foreach (var external in (await database.ListOutstandingOutboxAsync(cancellationToken)).Where(e =>
                        e.Kind == LocalOperationKind.DeploymentPublish && e.State == LocalOutboxState.Conflict &&
                        e.SkillId.Value == change.SkillId && e.LastErrorMessage == resolvedId.ToString("D")))
                        await database.CompleteOutboxAsync(external.OperationId, "deployment-resolved",
                            cancellationToken: cancellationToken);
                }
                applied += changed.Applied ? 1 : 0;
                conflicts += changed.Conflict ? 1 : 0;
                await database.RecordProcessedEventAsync(change.EventId, change.Cursor, cancellationToken: cancellationToken);
                cursor = change.Cursor;
            }

            if (page.Changes.Count == 0 || page.NextCursor <= cursor)
            {
                await database.AdvanceServerCursorAsync(page.NextCursor, cancellationToken);
                break;
            }
        }

        return (applied, conflicts);
    }

    internal async Task RecordLibraryNotificationAsync(
        LibraryChange change,
        bool conflict,
        CancellationToken cancellationToken)
    {
        var sourceDeviceId = ParseSourceDeviceId(change.Source);
        var isWebEditor = string.Equals(change.Source, "owner", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(change.Source, "path-import", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(change.Source, "archive-import", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(change.Source, "conflict-resolution", StringComparison.OrdinalIgnoreCase);
        var origin = sourceDeviceId is not null
            ? NotificationOrigin.ExternalDevice
            : isWebEditor ? NotificationOrigin.WebEditor : NotificationOrigin.Unknown;
        await notifications.AppendAsync(new NotificationEvent(
            conflict && change.ConflictId is { } conflictId
                ? $"conflict:{conflictId:D}"
                : change.EventId.ToString("D"),
            conflict ? NotificationKind.Conflict : NotificationKind.SharedChange,
            origin,
            sourceDeviceId,
            null,
            change.SkillId,
            null,
            change.RevisionId,
            conflict ? change.ConflictId ?? change.SkillId : change.SkillId,
            conflict ? "revision_conflict" : null,
            change.CommittedAt,
            NormalSuccess: !conflict && isWebEditor),
            cancellationToken);
    }

    private static Guid? ParseSourceDeviceId(string? source)
    {
        const string prefix = "device:";
        return source is not null && source.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            Guid.TryParse(source[prefix.Length..], out var deviceId)
            ? deviceId
            : null;
    }

    private async Task<(bool Applied, bool Conflict)> ApplyRemoteChangeAsync(
        LibraryChange change,
        CancellationToken cancellationToken)
    {
        var skillId = new SkillId(change.SkillId);
        var revisionId = new RevisionId(change.RevisionId);
        var state = await database.GetSkillStateAsync(skillId, cancellationToken);
        var resolvingConflict = state?.ConflictId is not null && change.Kind == "conflict-resolved" &&
            change.ConflictId is { } conflictId &&
            string.Equals(state.ConflictId, conflictId.ToString("D"), StringComparison.OrdinalIgnoreCase);
        if (state?.ConflictId is not null && !resolvingConflict)
        {
            return (false, true);
        }

        if (state?.IsDirty == true && !resolvingConflict)
        {
            return (false, false);
        }

        var conflictedOperation = resolvingConflict
            ? (await database.ListOutstandingOutboxAsync(cancellationToken))
                .FirstOrDefault(entry => entry.SkillId == skillId && entry.State == LocalOutboxState.Conflict)
            : null;
        if (resolvingConflict && conflictedOperation is null)
        {
            // A prior run may have applied the resolution before advancing its cursor.
            resolvingConflict = false;
            if (state?.IsDirty == true)
            {
                return (false, false);
            }
        }

        var downloaded = await api.DownloadSnapshotAsync(change.SkillId, change.RevisionId, cancellationToken);
        if (downloaded.SkillId != change.SkillId || downloaded.RevisionId != change.RevisionId)
        {
            throw new InvalidDataException("The downloaded snapshot identity does not match the requested change.");
        }

        var workingDirectory = state?.WorkingDirectory ?? WorkingPath(downloaded.Name, skillId);
        if (resolvingConflict && state is not null && Directory.Exists(workingDirectory))
        {
            var current = await scanner.ScanAsync(
                workingDirectory, skillId, WorkingName(workingDirectory, skillId, state),
                cancellationToken: cancellationToken);
            var matchesResolved = !downloaded.IsTombstone &&
                FilesEqual(current, DecodeSnapshot(downloaded, skillId, revisionId));
            if (!FilesEqual(current, conflictedOperation!.Snapshot) && !matchesResolved)
            {
                await QueuePostResolutionEditAsync(state, current, revisionId, workingDirectory, conflictedOperation, cancellationToken);
                materializer.Complete(skillId, revisionId);
                return (false, false);
            }
        }

        if (!resolvingConflict && state is not null && Directory.Exists(workingDirectory) &&
            await PreserveDirtyWorkingTreeAsync(state, workingDirectory, cancellationToken))
        {
            return (false, false);
        }

        string? displacedPath;
        if (downloaded.IsTombstone)
        {
            if (downloaded.Files is null || downloaded.Files.Count != 0)
            {
                throw new InvalidDataException("A tombstone response must not contain files.");
            }

            try
            {
                _ = PortableSkillSnapshot.Create(
                    skillId,
                    revisionId,
                    downloaded.Name,
                    [],
                    SkillScope.Shared,
                    limits);
            }
            catch (PortableLibraryValidationException exception)
            {
                throw new InvalidDataException("The downloaded tombstone failed portable validation.", exception);
            }
            displacedPath = await materializer.ApplyTombstoneAsync(skillId, revisionId, workingDirectory,
                cancellationToken, state?.AppliedRevisionId,
                resolvingConflict ? conflictedOperation!.Snapshot.RevisionId : null);
            if (resolvingConflict && state is not null && displacedPath is not null &&
                await RetainedTreeChangedAsync(state, displacedPath, conflictedOperation!.Snapshot, cancellationToken))
            {
                await materializer.RestoreRetainedAsync(workingDirectory, displacedPath, cancellationToken);
                var current = await scanner.ScanAsync(workingDirectory, skillId,
                    WorkingName(workingDirectory, skillId, state), cancellationToken: cancellationToken);
                await QueuePostResolutionEditAsync(state, current, revisionId, workingDirectory, conflictedOperation, cancellationToken);
                return (false, false);
            }
            if (!resolvingConflict && state is not null && displacedPath is not null &&
                await RetainedTreeChangedAsync(state, displacedPath, cancellationToken))
            {
                await materializer.RestoreRetainedAsync(workingDirectory, displacedPath, cancellationToken);
                _ = await PreserveDirtyWorkingTreeAsync(state, workingDirectory, cancellationToken);
                materializer.Complete(skillId, revisionId);
                return (false, false);
            }

            await database.UpsertSkillStateAsync(new LocalSkillState(
                skillId,
                revisionId,
                revisionId,
                revisionId,
                null,
                revisionId,
                downloaded.Name,
                workingDirectory,
                IsDirty: false,
                DateTimeOffset.UtcNow), cancellationToken);
            materializer.Complete(skillId, revisionId);
        }
        else
        {
            var snapshot = DecodeSnapshot(downloaded, skillId, revisionId);
            await snapshots.PublishAsync(snapshot, cancellationToken);
            displacedPath = await materializer.ApplyAsync(snapshot, workingDirectory, cancellationToken,
                state?.AppliedRevisionId,
                resolvingConflict ? conflictedOperation!.Snapshot.RevisionId : null,
                state?.TombstoneRevisionId == state?.AppliedRevisionId && state?.AppliedRevisionId is not null);
            if (resolvingConflict && state is not null && displacedPath is not null &&
                await RetainedTreeChangedAsync(state, displacedPath, conflictedOperation!.Snapshot, cancellationToken))
            {
                await materializer.RestoreRetainedAsync(workingDirectory, displacedPath, cancellationToken);
                var current = await scanner.ScanAsync(workingDirectory, skillId,
                    WorkingName(workingDirectory, skillId, state), cancellationToken: cancellationToken);
                await QueuePostResolutionEditAsync(state, current, revisionId, workingDirectory, conflictedOperation, cancellationToken);
                materializer.Complete(skillId, revisionId);
                return (false, false);
            }
            if (!resolvingConflict && state is not null && displacedPath is not null &&
                await RetainedTreeChangedAsync(state, displacedPath, cancellationToken))
            {
                await materializer.RestoreRetainedAsync(workingDirectory, displacedPath, cancellationToken);
                _ = await PreserveDirtyWorkingTreeAsync(state, workingDirectory, cancellationToken);
                materializer.Complete(skillId, revisionId);
                return (false, false);
            }

            await database.UpsertSkillStateAsync(new LocalSkillState(
                skillId,
                revisionId,
                revisionId,
                revisionId,
                null,
                null,
                downloaded.Name,
                workingDirectory,
                IsDirty: false,
                DateTimeOffset.UtcNow), cancellationToken);
            materializer.Complete(skillId, revisionId);
        }

        await api.AcknowledgeAsync(new(
            change.OperationId,
            change.SkillId,
            change.RevisionId,
            "applied"), cancellationToken);
        if (conflictedOperation is not null)
        {
            await database.CompleteOutboxAsync(conflictedOperation.OperationId, "resolved", cancellationToken: cancellationToken);
        }
        return (true, false);
    }

    private PortableSkillSnapshot DecodeSnapshot(
        DeviceLibrarySnapshotResponse downloaded,
        SkillId skillId,
        RevisionId revisionId)
    {
        try
        {
            if (downloaded.Files is null || downloaded.Files.Count > limits.MaxFileCount)
            {
                throw new InvalidDataException("The downloaded snapshot has an invalid file count.");
            }

            var files = new List<PortableSkillFile>(downloaded.Files.Count);
            long encodedTotal = 0;
            foreach (var file in downloaded.Files)
            {
                if (file is null || file.ContentBase64 is null)
                {
                    throw new InvalidDataException("The downloaded snapshot has an incomplete file entry.");
                }

                encodedTotal = checked(encodedTotal + file.ContentBase64.Length);
                var maximumEncodedFile = checked((limits.MaxFileBytes * 4 / 3) + 4);
                var maximumEncodedTotal = checked((limits.MaxTotalBytes * 4 / 3) + (limits.MaxFileCount * 4L));
                if (file.ContentBase64.Length > maximumEncodedFile || encodedTotal > maximumEncodedTotal)
                {
                    throw new InvalidDataException("The downloaded snapshot exceeds the content limit.");
                }

                byte[] content;
                try
                {
                    content = Convert.FromBase64String(file.ContentBase64);
                }
                catch (FormatException exception)
                {
                    throw new InvalidDataException(
                        $"The downloaded file '{file.RelativePath}' is not valid base64 content.",
                        exception);
                }

                files.Add(new PortableSkillFile(file.RelativePath, content, file.IsExecutable, limits));
            }

            return PortableSkillSnapshot.Create(
                skillId,
                revisionId,
                downloaded.Name,
                files,
                SkillScope.Shared,
                limits);
        }
        catch (PortableLibraryValidationException exception)
        {
            throw new InvalidDataException("The downloaded snapshot failed portable validation.", exception);
        }
    }

    private async Task<bool> PreserveDirtyWorkingTreeAsync(
        LocalSkillState state,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var current = await scanner.ScanAsync(
            workingDirectory,
            state.SkillId,
            WorkingName(workingDirectory, state.SkillId, state),
            cancellationToken: cancellationToken);
        if (state.AppliedRevisionId is { } applied && snapshots.Exists(state.SkillId, applied))
        {
            var expected = await snapshots.ReadAsync(state.SkillId, applied, cancellationToken);
            if (FilesEqual(current, expected))
            {
                return false;
            }
        }

        await snapshots.PublishAsync(current, cancellationToken);
        await database.EnqueueAsync(new LocalOutboxRequest(
            OperationId.New(),
            state.SkillId,
            state.BaseRevisionId,
            LocalOperationKind.Publish,
            current), cancellationToken);
        await database.UpsertSkillStateAsync(state with
        {
            LocalRevisionId = current.RevisionId,
            WorkingDirectory = workingDirectory,
            IsDirty = true,
            UpdatedAt = DateTimeOffset.UtcNow,
        }, cancellationToken);
        return true;
    }

    private async Task QueuePostResolutionEditAsync(
        LocalSkillState state,
        PortableSkillSnapshot current,
        RevisionId resolvedRevisionId,
        string workingDirectory,
        LocalOutboxEntry conflictedOperation,
        CancellationToken cancellationToken)
    {
        await snapshots.PublishAsync(current, cancellationToken);
        await database.EnqueueAsync(new LocalOutboxRequest(
            OperationId.New(), state.SkillId, resolvedRevisionId, LocalOperationKind.Publish, current),
            cancellationToken);
        await database.UpsertSkillStateAsync(state with
        {
            LocalRevisionId = current.RevisionId,
            BaseRevisionId = resolvedRevisionId,
            ConflictId = null,
            WorkingDirectory = workingDirectory,
            IsDirty = true,
            UpdatedAt = DateTimeOffset.UtcNow,
        }, cancellationToken);
        await database.CompleteOutboxAsync(conflictedOperation.OperationId, "resolved", cancellationToken: cancellationToken);
    }

    private async Task<bool> RetainedTreeChangedAsync(
        LocalSkillState state,
        string retainedPath,
        CancellationToken cancellationToken)
    {
        if (state.AppliedRevisionId is not { } applied || !snapshots.Exists(state.SkillId, applied))
        {
            return true;
        }

        var expected = await snapshots.ReadAsync(state.SkillId, applied, cancellationToken);
        return await RetainedTreeChangedAsync(state, retainedPath, expected, cancellationToken);
    }

    private async Task<bool> RetainedTreeChangedAsync(
        LocalSkillState state,
        string retainedPath,
        PortableSkillSnapshot expected,
        CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        var retained = await scanner.ScanAsync(
            retainedPath,
            state.SkillId,
            expected.Name,
            cancellationToken: cancellationToken);
        return !FilesEqual(retained, expected);
    }

    private string WorkingPath(string name, SkillId skillId)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var safe = new string(name.Normalize()
            .Select(character => invalid.Contains(character) || character is '/' or '\\' ? '_' : character)
            .ToArray()).Trim().TrimEnd('.', ' ');
        if (safe.Length == 0)
        {
            safe = "skill";
        }

        if (safe.Length > 96)
        {
            safe = safe[..96];
        }

        return Path.Combine(paths.SharedRoot, $"{safe}--{skillId.Value:N}");
    }

    private static string ReadWorkingName(string directory, SkillId skillId)
    {
        var name = new DirectoryInfo(directory).Name;
        var suffix = $"--{skillId.Value:N}";
        return name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? name[..^suffix.Length]
            : name;
    }

    private static string WorkingName(string directory, SkillId skillId, LocalSkillState? state) =>
        state?.WorkingDirectory is { } knownDirectory &&
        Path.GetFullPath(knownDirectory).Equals(Path.GetFullPath(directory), PathComparison())
            ? state.Name ?? ReadWorkingName(directory, skillId)
            : ReadWorkingName(directory, skillId);

    private static bool FilesEqual(PortableSkillSnapshot left, PortableSkillSnapshot right)
    {
        if (!string.Equals(left.Name, right.Name, StringComparison.Ordinal) || left.Files.Count != right.Files.Count)
        {
            return false;
        }

        return left.Files.Zip(right.Files).All(pair =>
            string.Equals(pair.First.RelativePath, pair.Second.RelativePath, StringComparison.Ordinal) &&
            string.Equals(pair.First.Sha256, pair.Second.Sha256, StringComparison.Ordinal) &&
            pair.First.IsExecutable == pair.Second.IsExecutable);
    }

    private static StringComparison PathComparison() =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsRetryable(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)statusCode >= 500;

    private static TimeSpan RetryDelay(int attemptCount)
    {
        var exponent = Math.Min(Math.Max(attemptCount, 0), 8);
        return TimeSpan.FromSeconds(Math.Min(300, Math.Pow(2, exponent)));
    }

    public async ValueTask DisposeAsync()
    {
        gate.Dispose();
        await database.DisposeAsync();
    }
}
