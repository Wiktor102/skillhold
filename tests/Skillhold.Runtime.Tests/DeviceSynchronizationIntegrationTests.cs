using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Events;
using Skillhold.Contracts.Transport;
using Skillhold.Server;
using Skillhold.Agent;

namespace Skillhold.Runtime.Tests;

public sealed class DeviceSynchronizationIntegrationTests
{
    private const string BootstrapSecret = "fixture-device-sync-bootstrap-secret";
    private const string OwnerPassword = "fixture-device-sync-owner-password";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CrashAfterRenameCommitComparesRetainedTreeWithPreviousName(bool laterEdit)
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Rename crash device");
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "rename-crash-config"), Path.Combine(fixture.Root, "rename-crash-data"));
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Original name", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(device.Credential);
        await using (var service = new BackgroundServiceReconciler(paths, api))
        {
            _ = await service.ReconcileAsync(CancellationToken.None);
        }

        var skillId = new Skillhold.Contracts.SkillId(created.SkillId);
        await using var database = new Skillhold.SyncCore.LocalSyncDatabase(paths.StateDatabasePath);
        var state = (await database.GetSkillStateAsync(skillId))!;
        var renamed = await fixture.SendOwnerMutationAsync<RenameSkillRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/rename",
            new(Guid.NewGuid(), created.RevisionId!.Value, "Renamed skill"));
        var revisionId = new Skillhold.Contracts.RevisionId(renamed.RevisionId!.Value);
        var snapshot = Skillhold.SyncCore.PortableSkillSnapshot.Create(skillId, revisionId,
            "Renamed skill", [new Skillhold.SyncCore.PortableSkillFile("SKILL.md", "base"u8.ToArray())],
            Skillhold.Contracts.SkillScope.Shared);
        var snapshots = new Skillhold.SyncCore.LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
        await snapshots.PublishAsync(snapshot, CancellationToken.None);
        var materializer = new WorkingTreeMaterializer(paths.StateRoot);
        var retained = await materializer.ApplyAsync(snapshot, state.WorkingDirectory!, CancellationToken.None,
            state.AppliedRevisionId);
        Assert.NotNull(retained);
        await database.UpsertSkillStateAsync(state with
        {
            LocalRevisionId = revisionId,
            AppliedRevisionId = revisionId,
            BaseRevisionId = revisionId,
            Name = "Renamed skill",
        });
        if (laterEdit)
        {
            await File.WriteAllTextAsync(Path.Combine(retained!, "SKILL.md"), "late edit");
        }

        await using var restarted = new BackgroundServiceReconciler(paths, api);
        await restarted.InitializeAsync(CancellationToken.None);
        var pending = await restarted.ListPendingAsync(CancellationToken.None);
        if (laterEdit)
        {
            var queued = Assert.Single(pending);
            Assert.Equal(created.RevisionId.Value, queued.ExpectedBaseRevisionId?.Value);
            Assert.Equal("Original name", queued.Snapshot.Name);
            Assert.Equal("late edit", System.Text.Encoding.UTF8.GetString(queued.Snapshot.Files.Single().Content.Span));
        }
        else
        {
            Assert.Empty(pending);
            Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(state.WorkingDirectory!, "SKILL.md")));
        }
    }

    [Theory]
    [InlineData(LibraryConflictResolution.KeepCanonical, false)]
    [InlineData(LibraryConflictResolution.UseIncoming, false)]
    [InlineData(LibraryConflictResolution.KeepBoth, false)]
    [InlineData(LibraryConflictResolution.KeepCanonical, true)]
    [InlineData(LibraryConflictResolution.UseIncoming, true)]
    [InlineData(LibraryConflictResolution.KeepBoth, true)]
    public async Task CrashDuringConflictResolutionUsesIncomingTreeAsRetainedBaseline(
        LibraryConflictResolution resolution, bool laterEdit)
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Crash recovery device");
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "crash-config"), Path.Combine(fixture.Root, "crash-data"));
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Crash fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(device.Credential);
        await using (var service = new BackgroundServiceReconciler(paths, api))
        {
            _ = await service.ReconcileAsync(CancellationToken.None);
            var file = Directory.GetFiles(paths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
            await File.WriteAllTextAsync(file, "incoming");
            var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
                $"/api/library/skills/{created.SkillId:D}/revisions",
                new(Guid.NewGuid(), created.RevisionId!.Value, "Crash fixture",
                    [new("SKILL.md", Convert.ToBase64String("winner"u8.ToArray()))], null));
            Assert.Equal(1, (await service.ReconcileAsync(CancellationToken.None)).Conflicts);
            var conflict = Assert.Single((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>(
                "/api/library/conflicts"))!.Conflicts);
            _ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
                $"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
                new(Guid.NewGuid(), winner.RevisionId!.Value, resolution,
                    resolution == LibraryConflictResolution.KeepBoth ? "Kept incoming" : null));
        }

        var skillId = new Skillhold.Contracts.SkillId(created.SkillId);
        await using var database = new Skillhold.SyncCore.LocalSyncDatabase(paths.StateDatabasePath);
        var state = (await database.GetSkillStateAsync(skillId))!;
        var conflictRow = Assert.Single(await database.ListOutstandingOutboxAsync(),
            row => row.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
        var current = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>(
            $"/api/library/skills/{created.SkillId:D}"))!.Skill;
        var resolvedRevision = new Skillhold.Contracts.RevisionId(current.RevisionId);
        var resolvedBytes = resolution == LibraryConflictResolution.UseIncoming ? "incoming" : "winner";
        var snapshot = Skillhold.SyncCore.PortableSkillSnapshot.Create(skillId, resolvedRevision,
            "Crash fixture", [new Skillhold.SyncCore.PortableSkillFile("SKILL.md", System.Text.Encoding.UTF8.GetBytes(resolvedBytes))],
            Skillhold.Contracts.SkillScope.Shared);
        var snapshots = new Skillhold.SyncCore.LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots"));
        await snapshots.PublishAsync(snapshot, CancellationToken.None);
        var materializer = new WorkingTreeMaterializer(paths.StateRoot);
        var retained = await materializer.ApplyAsync(snapshot, state.WorkingDirectory!, CancellationToken.None,
            state.AppliedRevisionId, conflictRow.Snapshot.RevisionId);
        Assert.NotNull(retained);
        var journalPath = Directory.GetFiles(Path.Combine(paths.StateRoot, "apply-journals"), "*.json").Single();
        using (var journal = JsonDocument.Parse(await File.ReadAllTextAsync(journalPath)))
        {
            Assert.Equal(conflictRow.Snapshot.RevisionId.Value,
                journal.RootElement.GetProperty("expectedRetainedRevisionId").GetGuid());
        }
        if (laterEdit)
        {
            await File.WriteAllTextAsync(Path.Combine(retained!, "SKILL.md"), "later edit");
        }

        await using var restarted = new BackgroundServiceReconciler(paths, api);
        await restarted.InitializeAsync(CancellationToken.None);
        var fileAfter = Directory.GetFiles(paths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
        Assert.Equal(laterEdit ? "later edit" : resolvedBytes, await File.ReadAllTextAsync(fileAfter));
        var pending = await restarted.ListPendingAsync(CancellationToken.None);
        if (laterEdit)
        {
            Assert.Contains(pending, row => row.State == Skillhold.SyncCore.LocalOutboxState.Pending &&
                row.ExpectedBaseRevisionId == resolvedRevision &&
                System.Text.Encoding.UTF8.GetString(row.Snapshot.Files.Single().Content.Span) == "later edit");
        }
        else
        {
            Assert.DoesNotContain(pending, row => row.State == Skillhold.SyncCore.LocalOutboxState.Pending);
            var reconciled = await restarted.ReconcileAsync(CancellationToken.None);
            Assert.Equal(0, reconciled.UploadedOperations);
            Assert.Equal(0, reconciled.Conflicts);
            Assert.DoesNotContain(await restarted.ListPendingAsync(CancellationToken.None),
                row => row.OperationId == conflictRow.OperationId);
            Assert.Equal(resolvedBytes, await File.ReadAllTextAsync(fileAfter));
        }
    }

    [Fact]
    public async Task IdleReconciliationDoesNotWakeTheWorkingTreeWatcher()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Idle device");
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "idle-config"),
            Path.Combine(fixture.Root, "idle-data"));
        var directory = Path.Combine(paths.SharedRoot, "Idle fixture");
        Directory.CreateDirectory(directory);
        var skillPath = Path.Combine(directory, "SKILL.md");
        await File.WriteAllTextAsync(skillPath, "# idle fixture\n");

        using var api = fixture.CreateApi(device.Credential);
        await using var service = new BackgroundServiceReconciler(paths, api);
        _ = await service.ReconcileAsync(CancellationToken.None);
        var identityPath = Path.Combine(directory, ".skillhold", "identity");
        var identityWriteTime = File.GetLastWriteTimeUtc(identityPath);
        var identityBytes = await File.ReadAllBytesAsync(identityPath);
        var hints = new ConcurrentQueue<string>();
        using var watcher = new FileSystemWatcher(paths.SharedRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        void RecordHint(object sender, FileSystemEventArgs args)
        {
            if (BackgroundServiceRunner.ShouldSignalFileSystemHint(paths.SharedRoot, args))
            {
                hints.Enqueue(args.FullPath);
            }
        }
        watcher.Changed += RecordHint;
        watcher.Created += RecordHint;
        watcher.Deleted += RecordHint;
        watcher.Renamed += RecordHint;
        watcher.EnableRaisingEvents = true;

        var idle = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(0, idle.UploadedOperations);
        Assert.Equal(0, idle.AppliedChanges);
        await Task.Delay(500);
        Assert.Equal(identityWriteTime, File.GetLastWriteTimeUtc(identityPath));
        Assert.Equal(identityBytes, await File.ReadAllBytesAsync(identityPath));
        Assert.DoesNotContain(hints, path => path == identityPath);

        await File.AppendAllTextAsync(identityPath, "\n");
        await Task.Delay(500);
        Assert.DoesNotContain(hints, path => path == identityPath);
        await File.AppendAllTextAsync(skillPath, "external edit\n");
        Assert.True(SpinWait.SpinUntil(() => hints.Contains(skillPath), TimeSpan.FromSeconds(5)));
        Assert.True(BackgroundServiceRunner.ShouldSignalFileSystemHint(
            paths.SharedRoot,
            new RenamedEventArgs(WatcherChangeTypes.Renamed, paths.SharedRoot, "Renamed fixture", "Idle fixture")));
    }

    [Fact]
    public async Task DeviceMutationReplaysDownloadsByteIdenticallyAndAcknowledges()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.EnrollAsync("Device A");
        var second = await fixture.EnrollAsync("Device B");
        var promptReceived = new TaskCompletionSource<LibrarySyncPrompt>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        await using var connection = fixture.CreateHubConnection(second.Credential);
        connection.On<LibrarySyncPrompt>("LibraryChanged", prompt => promptReceived.TrySetResult(prompt));
        await connection.StartAsync();

        var binary = new byte[] { 0, 1, 2, 127, 128, 254, 255 };
        var request = new DeviceCreateSkillRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Device fixture",
            [
                new LibraryFileInput("SKILL.md", Convert.ToBase64String("# device"u8.ToArray())),
                new LibraryFileInput("assets/blob.bin", Convert.ToBase64String(binary)),
            ],
            "device-test");
        var created = await fixture.SendDeviceAsync<DeviceCreateSkillRequest, LibraryMutationResponse>(
            first.Credential,
            HttpMethod.Post,
            "/api/devices/me/library/skills",
            request);
        var replay = await fixture.SendDeviceAsync<DeviceCreateSkillRequest, LibraryMutationResponse>(
            first.Credential,
            HttpMethod.Post,
            "/api/devices/me/library/skills",
            request);
        Assert.Equal(created, replay);

        var prompt = await promptReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(created.SkillId, prompt.SkillId);
        Assert.Equal(created.RevisionId, prompt.RevisionId);

        var snapshot = await fixture.SendDeviceAsync<object, DeviceLibrarySnapshotResponse>(
            second.Credential,
            HttpMethod.Get,
            $"/api/devices/me/library/skills/{created.SkillId:D}?revisionId={created.RevisionId:D}",
            null);
        Assert.False(snapshot.IsTombstone);
        Assert.Equal(binary, Convert.FromBase64String(snapshot.Files.Single(file => file.RelativePath == "assets/blob.bin").ContentBase64));

        await fixture.SendDeviceNoContentAsync(
            second.Credential,
            "/api/devices/me/library/acknowledgements",
            new DeviceLibraryAcknowledgementRequest(
                created.OperationId,
                created.SkillId,
                created.RevisionId,
                "applied"));
        await fixture.SendDeviceNoContentAsync(
            second.Credential,
            "/api/devices/me/library/acknowledgements",
            new DeviceLibraryAcknowledgementRequest(
                created.OperationId,
                created.SkillId,
                null,
                "pending"));
        var observations = await fixture.SendDeviceAsync<object, DeviceLibraryObservationListResponse>(
            second.Credential,
            HttpMethod.Get,
            "/api/devices/me/library/observations",
            null);
        var observed = Assert.Single(observations.Skills);
        Assert.Equal(created.RevisionId, observed.LocalStoredRevisionId);
        Assert.Equal("applied", observed.Status);

        await fixture.RevokeAsync(second.DeviceId);
        using var revokedRequest = Fixture.DeviceRequest(
            second.Credential,
            HttpMethod.Get,
            "/api/devices/me/library/changes?after=0");
        using var revokedResponse = await fixture.Client.SendAsync(revokedRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
    }

    [Fact]
    public async Task TwoIsolatedBackgroundServicesConvergeAndPreserveSimultaneousEdits()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.EnrollAsync("Device A");
        var second = await fixture.EnrollAsync("Device B");
        var firstPaths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "a-config"),
            Path.Combine(fixture.Root, "a-data"));
        var secondPaths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "b-config"),
            Path.Combine(fixture.Root, "b-data"));
        Directory.CreateDirectory(Path.Combine(firstPaths.SharedRoot, "Portable fixture"));
        var firstFile = Path.Combine(firstPaths.SharedRoot, "Portable fixture", "SKILL.md");
        await File.WriteAllBytesAsync(firstFile, "base\r\n"u8.ToArray());

        using var firstApi = fixture.CreateApi(first.Credential);
        using var secondApi = fixture.CreateApi(second.Credential);
        await using (var firstService = new BackgroundServiceReconciler(firstPaths, firstApi))
        await using (var secondService = new BackgroundServiceReconciler(secondPaths, secondApi))
        {
            var firstResult = await firstService.ReconcileAsync(CancellationToken.None);
            var secondResult = await secondService.ReconcileAsync(CancellationToken.None);
            Assert.Equal(1, firstResult.UploadedOperations);
            Assert.Equal(1, secondResult.AppliedChanges);
        }

        firstFile = Directory.GetFiles(firstPaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
        var secondFile = Directory.GetFiles(secondPaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
        Assert.Equal(await File.ReadAllBytesAsync(firstFile), await File.ReadAllBytesAsync(secondFile));

        // Restart both services from their durable SQLite roots, then edit from
        // the same base on each side.  One revision wins and the other remains
        // byte-for-byte in a server conflict and in the local working tree.
        await File.WriteAllTextAsync(firstFile, "winner\n");
        await File.WriteAllTextAsync(secondFile, "preserved conflict\n");
        await using (var restartedFirst = new BackgroundServiceReconciler(firstPaths, firstApi))
        {
            var result = await restartedFirst.ReconcileAsync(CancellationToken.None);
            Assert.Equal(1, result.UploadedOperations);
        }

        await using (var restartedSecond = new BackgroundServiceReconciler(secondPaths, secondApi))
        {
            var result = await restartedSecond.ReconcileAsync(CancellationToken.None);
            Assert.True(result.Conflicts >= 1);
        }

        Assert.Equal("preserved conflict\n", await File.ReadAllTextAsync(secondFile));
        var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        Assert.Single(conflicts!.Conflicts);
    }

    [Fact]
    public async Task InterruptedConflictRecordDoesNotRetireUnresolvedOutbox()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Interrupted conflict device");
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "interrupted-config"),
            Path.Combine(fixture.Root, "interrupted-data"));
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Interrupted conflict", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(device.Credential);
        await using var service = new BackgroundServiceReconciler(paths, api);
        _ = await service.ReconcileAsync(CancellationToken.None);
        var file = Directory.GetFiles(paths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
        await File.WriteAllTextAsync(file, "incoming");
        _ = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), created.RevisionId!.Value, "Interrupted conflict",
                [new("SKILL.md", Convert.ToBase64String("winner"u8.ToArray()))], null));
        Assert.Equal(1, (await service.ReconcileAsync(CancellationToken.None)).Conflicts);

        // Reproduce a database created by the old two-write path after its first commit.
        await using var database = new Skillhold.SyncCore.LocalSyncDatabase(paths.StateDatabasePath);
        var state = Assert.Single(await database.ListSkillStatesAsync());
        await database.UpsertSkillStateAsync(state with { ConflictId = null });
        var result = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(1, result.Conflicts);
        Assert.Equal(Skillhold.SyncCore.LocalOutboxState.Conflict,
            Assert.Single(await service.ListPendingAsync(CancellationToken.None)).State);
        Assert.Equal("incoming", await File.ReadAllTextAsync(file));
    }

    [Theory]
    [InlineData(LibraryConflictResolution.KeepCanonical)]
    [InlineData(LibraryConflictResolution.UseIncoming)]
    [InlineData(LibraryConflictResolution.KeepBoth)]
    public async Task ServerResolutionReleasesConflictedDeviceForLaterChanges(LibraryConflictResolution resolution)
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Conflicted device");
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "conflict-config"),
            Path.Combine(fixture.Root, "conflict-data"));
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Resolution fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(device.Credential);
        await using var service = new BackgroundServiceReconciler(paths, api);
        _ = await service.ReconcileAsync(CancellationToken.None);
        var file = Directory.GetFiles(paths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
        await File.WriteAllTextAsync(file, "incoming");
        var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), created.RevisionId!.Value, "Resolution fixture",
                [new("SKILL.md", Convert.ToBase64String("winner"u8.ToArray()))], null));
        var conflicted = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(1, conflicted.Conflicts);
        var conflictedOutbox = Assert.Single(
            await service.ListPendingAsync(CancellationToken.None),
            entry => entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
        var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
        var conflict = Assert.Single(conflicts!.Conflicts);

        _ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
            $"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
            new(Guid.NewGuid(), winner.RevisionId!.Value, resolution,
                resolution == LibraryConflictResolution.KeepBoth ? "Preserved incoming" : null));
        var reconciled = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(0, reconciled.Conflicts);
        Assert.Equal(resolution == LibraryConflictResolution.UseIncoming ? "incoming" : "winner",
            await File.ReadAllTextAsync(file));

        // Simulate a stop after persisting the resolved skill state but before
        // retiring its old conflict row.
        var database = new Skillhold.SyncCore.LocalSyncDatabase(paths.StateDatabasePath);
        await database.MarkOutboxConflictAsync(conflictedOutbox.OperationId);
        var recovered = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(0, recovered.Conflicts);

        var current = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>(
            $"/api/library/skills/{created.SkillId:D}");
        _ = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), current!.Skill.RevisionId, "Resolution fixture",
                [new("SKILL.md", Convert.ToBase64String("later"u8.ToArray()))], null));
        var later = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(0, later.Conflicts);
        Assert.Equal("later", await File.ReadAllTextAsync(file));

        await File.WriteAllTextAsync(file, "device resumes");
        var uploaded = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(1, uploaded.UploadedOperations);
        Assert.Equal(0, uploaded.Conflicts);
        Assert.Equal("device resumes", await fixture.Client.GetStringAsync(
            $"/api/library/skills/{created.SkillId:D}/files/SKILL.md"));
    }

    [Theory]
    [InlineData(LibraryConflictResolution.KeepCanonical)]
    [InlineData(LibraryConflictResolution.UseIncoming)]
    [InlineData(LibraryConflictResolution.KeepBoth)]
    public async Task ResolutionOfAnotherDevicesConflictDoesNotReleaseLocalConflict(LibraryConflictResolution resolution)
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.EnrollAsync("First conflicted device");
        var second = await fixture.EnrollAsync("Second conflicted device");
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Shared conflict", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))]));
        var firstPaths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "first-config"), Path.Combine(fixture.Root, "first-data"));
        var secondPaths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "second-config"), Path.Combine(fixture.Root, "second-data"));
        using var firstApi = fixture.CreateApi(first.Credential);
        using var secondApi = fixture.CreateApi(second.Credential);
        await using var firstService = new BackgroundServiceReconciler(firstPaths, firstApi);
        await using var secondService = new BackgroundServiceReconciler(secondPaths, secondApi);
        _ = await firstService.ReconcileAsync(CancellationToken.None);
        _ = await secondService.ReconcileAsync(CancellationToken.None);
        var firstFile = Directory.GetFiles(firstPaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
        var secondFile = Directory.GetFiles(secondPaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
        await File.WriteAllTextAsync(firstFile, "first incoming");
        await File.WriteAllTextAsync(secondFile, "second incoming");
        var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), created.RevisionId!.Value, "Shared conflict",
                [new("SKILL.md", Convert.ToBase64String("winner"u8.ToArray()))]));
        Assert.Equal(1, (await firstService.ReconcileAsync(CancellationToken.None)).Conflicts);
        Assert.Equal(1, (await secondService.ReconcileAsync(CancellationToken.None)).Conflicts);
        var conflicts = (await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts;
        Assert.Equal(2, conflicts.Count);
        var firstConflict = Assert.Single(await firstService.ListPendingAsync(CancellationToken.None),
            entry => entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
        await using var firstDatabase = new Skillhold.SyncCore.LocalSyncDatabase(firstPaths.StateDatabasePath);
        var firstState = await firstDatabase.GetSkillStateAsync(new Skillhold.Contracts.SkillId(created.SkillId));
        var ownConflict = Guid.Parse(firstState!.ConflictId!);
        var otherConflict = Assert.Single(conflicts, conflict => conflict.ConflictId != ownConflict);
        _ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
            $"/api/library/conflicts/{otherConflict.ConflictId:D}/resolve",
            new(Guid.NewGuid(), winner.RevisionId!.Value, resolution,
                resolution == LibraryConflictResolution.KeepBoth ? "Other incoming" : null));
        var stillConflicted = await firstService.ReconcileAsync(CancellationToken.None);
        Assert.True(stillConflicted.Conflicts >= 1);
        Assert.Equal("first incoming", await File.ReadAllTextAsync(firstFile));
        Assert.Contains(await firstService.ListPendingAsync(CancellationToken.None),
            entry => entry.OperationId == firstConflict.OperationId && entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
        var current = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{created.SkillId:D}");
        _ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
            $"/api/library/conflicts/{ownConflict:D}/resolve",
            new(Guid.NewGuid(), current!.Skill.RevisionId, LibraryConflictResolution.KeepCanonical));
        Assert.Equal(0, (await firstService.ReconcileAsync(CancellationToken.None)).Conflicts);
        Assert.DoesNotContain(await firstService.ListPendingAsync(CancellationToken.None),
            entry => entry.OperationId == firstConflict.OperationId && entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
    }

    [Fact]
    public async Task ForegroundServiceStartedOfflineReconnectsWhenServerReturns()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-offline-start-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var serverUri = new Uri($"http://127.0.0.1:{ReservePort()}");
        Process? server = null;
        Process? service = null;
        Task<string>? serverOutput = null;
        Task<string>? serverError = null;
        Task<string>? serviceOutput = null;
        Task<string>? serviceError = null;
        try
        {
            server = StartServerProcess(root, serverUri);
            serverOutput = server.StandardOutput.ReadToEndAsync();
            serverError = server.StandardError.ReadToEndAsync();
            using var client = new HttpClient { BaseAddress = serverUri };
            await WaitForServerAsync(client, server, serverOutput, serverError);
            var session = await SetupOwnerAsync(client);
            var device = await EnrollAsync(client, session.CsrfToken!, "Offline start");
            using var create = new HttpRequestMessage(HttpMethod.Post, "/api/library/skills")
            {
                Content = JsonContent.Create(new CreateSkillRequest(
                    Guid.NewGuid(), "Reconnect fixture",
                    [new LibraryFileInput("SKILL.md", Convert.ToBase64String("reconnected\n"u8.ToArray()))], null)),
            };
            create.Headers.Add("X-CSRF-Token", session.CsrfToken!);
            using var created = await client.SendAsync(create);
            created.EnsureSuccessStatusCode();
            var paths = BackgroundServicePaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data"));
            await BackgroundServiceConfigStore.SaveAsync(paths,
                new(serverUri, device.DeviceId, "Offline start", device.Credential,
                    device.CredentialExpiresAt, device.NegotiatedProtocol, AllowInsecureHttp: true),
                CancellationToken.None);

            server.Kill(entireProcessTree: true);
            await server.WaitForExitAsync();
            await Task.WhenAll(serverOutput, serverError);
            server.Dispose();
            server = null;
            serverOutput = null;
            serverError = null;

            // Run from the app output, which carries the SignalR dependencies used by continuous mode.
            var agentAssembly = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "../../../../../apps/agent/bin",
                new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name,
                "net10.0/Skillhold.Agent.dll"));
            var start = DotnetProcess(agentAssembly);
            start.Environment["SKILLHOLD_TARGET_HOME"] = Path.Combine(paths.DataRoot, "target-home");
            start.ArgumentList.Add("run");
            start.ArgumentList.Add("--config-root");
            start.ArgumentList.Add(paths.ConfigRoot);
            start.ArgumentList.Add("--data-root");
            start.ArgumentList.Add(paths.DataRoot);
            service = Process.Start(start)!;
            serviceOutput = service.StandardOutput.ReadToEndAsync();
            serviceError = service.StandardError.ReadToEndAsync();
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.False(service.HasExited, "Service exited while the server was offline.");

            server = StartServerProcess(root, serverUri);
            serverOutput = server.StandardOutput.ReadToEndAsync();
            serverError = server.StandardError.ReadToEndAsync();
            await WaitForServerAsync(client, server, serverOutput, serverError);
            var deadline = Stopwatch.StartNew();
            string[] downloaded;
            do
            {
                Assert.False(service.HasExited, service.HasExited ? await serviceError : "Service exited after restart.");
                downloaded = Directory.Exists(paths.SharedRoot)
                    ? Directory.GetFiles(paths.SharedRoot, "SKILL.md", SearchOption.AllDirectories)
                    : [];
                if (downloaded.Length > 0) break;
                await Task.Delay(100);
            } while (deadline.Elapsed < TimeSpan.FromSeconds(15));

            var skillFile = Assert.Single(downloaded);
            Assert.Equal("reconnected\n", await File.ReadAllTextAsync(skillFile));
        }
        finally
        {
            if (service is not null)
            {
                if (!service.HasExited) service.Kill(entireProcessTree: true);
                await service.WaitForExitAsync();
                if (serviceOutput is not null && serviceError is not null)
                    await Task.WhenAll(serviceOutput, serviceError);
                service.Dispose();
            }
            if (server is not null)
            {
                if (!server.HasExited) server.Kill(entireProcessTree: true);
                await server.WaitForExitAsync();
                if (serverOutput is not null && serverError is not null)
                    await Task.WhenAll(serverOutput, serverError);
                server.Dispose();
            }
            var cleanupTimer = Stopwatch.StartNew();
            while (Directory.Exists(root))
            {
                try
                {
                    Directory.Delete(root, recursive: true);
                    break;
                }
                catch (IOException) when (OperatingSystem.IsWindows() && cleanupTimer.Elapsed < TimeSpan.FromSeconds(5))
                {
                    await Task.Delay(100);
                }
            }
        }
    }

    [Fact]
    public async Task TwoForegroundProcessesConvergeAcrossRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-process-sync-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var port = ReservePort();
        var serverUri = new Uri($"http://127.0.0.1:{port}");
        using var server = StartServerProcess(root, serverUri);
        var serverOutput = server.StandardOutput.ReadToEndAsync();
        var serverError = server.StandardError.ReadToEndAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = serverUri };
            await WaitForServerAsync(client, server, serverOutput, serverError);
            var session = await SetupOwnerAsync(client);
            var first = await EnrollAsync(client, session.CsrfToken!, "Process A");
            var second = await EnrollAsync(client, session.CsrfToken!, "Process B");
            var firstPaths = BackgroundServicePaths.Resolve(
                Path.Combine(root, "a-config"),
                Path.Combine(root, "a-data"));
            var secondPaths = BackgroundServicePaths.Resolve(
                Path.Combine(root, "b-config"),
                Path.Combine(root, "b-data"));
            await BackgroundServiceConfigStore.SaveAsync(
                firstPaths,
                new(serverUri, first.DeviceId, "Process A", first.Credential, first.CredentialExpiresAt, first.NegotiatedProtocol, AllowInsecureHttp: true),
                CancellationToken.None);
            await BackgroundServiceConfigStore.SaveAsync(
                secondPaths,
                new(serverUri, second.DeviceId, "Process B", second.Credential, second.CredentialExpiresAt, second.NegotiatedProtocol, AllowInsecureHttp: true),
                CancellationToken.None);
            var sourceDirectory = Path.Combine(firstPaths.SharedRoot, "Process fixture");
            Directory.CreateDirectory(sourceDirectory);
            await File.WriteAllBytesAsync(
                Path.Combine(sourceDirectory, "SKILL.md"),
                new byte[] { 0, 1, 2, 13, 10, 128, 254, 255 });

            var firstRun = await RunBackgroundServiceProcessAsync(firstPaths);
            Assert.True(firstRun.ExitCode == 0, firstRun.Output + firstRun.Error);
            var restart = await RunBackgroundServiceProcessAsync(firstPaths);
            Assert.True(restart.ExitCode == 0, restart.Output + restart.Error);
            var secondRun = await RunBackgroundServiceProcessAsync(secondPaths);
            Assert.True(secondRun.ExitCode == 0, secondRun.Output + secondRun.Error);

            var source = Directory.GetFiles(firstPaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
            var target = Directory.GetFiles(secondPaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
            Assert.Equal(await File.ReadAllBytesAsync(source), await File.ReadAllBytesAsync(target));
        }
        finally
        {
            if (!server.HasExited)
            {
                server.Kill(entireProcessTree: true);
            }

            await server.WaitForExitAsync();
            await Task.WhenAll(serverOutput, serverError);

            var cleanupTimer = Stopwatch.StartNew();
            while (Directory.Exists(root))
            {
                try
                {
                    Directory.Delete(root, recursive: true);
                    break;
                }
                catch (IOException) when (OperatingSystem.IsWindows() && cleanupTimer.Elapsed < TimeSpan.FromSeconds(5))
                {
                    // Windows can briefly retain file handles after the external server exits.
                    await Task.Delay(100);
                }
            }
        }
    }

    [Fact]
    public async Task RenameAndDeleteAgainstOfflineEditsPreserveBothLocalVersionsAsConflicts()
    {
        await using var fixture = await Fixture.CreateAsync();
        var source = await fixture.EnrollAsync("Source");
        var renameTarget = await fixture.EnrollAsync("Rename target");
        var deleteTarget = await fixture.EnrollAsync("Delete target");
        using var sourceApi = fixture.CreateApi(source.Credential);
        var renamedSkill = await sourceApi.CreateAsync(new DeviceCreateSkillRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Rename fixture",
            [new("SKILL.md", Convert.ToBase64String("base rename\n"u8.ToArray()))]), CancellationToken.None);
        var deletedSkill = await sourceApi.CreateAsync(new DeviceCreateSkillRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "Delete fixture",
            [new("SKILL.md", Convert.ToBase64String("base delete\n"u8.ToArray()))]), CancellationToken.None);

        var renamePaths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "rename-config"),
            Path.Combine(fixture.Root, "rename-data"));
        using var renameApi = fixture.CreateApi(renameTarget.Credential);
        await using var renameService = new BackgroundServiceReconciler(renamePaths, renameApi);
        _ = await renameService.ReconcileAsync(CancellationToken.None);
        var renameFile = Directory.GetFiles(renamePaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories)
            .Single(path => File.ReadAllText(path) == "base rename\n");
        await File.WriteAllTextAsync(renameFile, "offline rename edit\n");
        _ = await fixture.SendOwnerMutationAsync<RenameSkillRequest, LibraryMutationResponse>(
            $"/api/library/skills/{renamedSkill.SkillId:D}/rename",
            new(Guid.NewGuid(), renamedSkill.RevisionId!.Value, "Renamed on server"));
        var renameResult = await renameService.ReconcileAsync(CancellationToken.None);
        Assert.True(renameResult.Conflicts >= 1);
        Assert.Equal("offline rename edit\n", await File.ReadAllTextAsync(renameFile));

        var deletePaths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "delete-config"),
            Path.Combine(fixture.Root, "delete-data"));
        using var deleteApi = fixture.CreateApi(deleteTarget.Credential);
        await using var deleteService = new BackgroundServiceReconciler(deletePaths, deleteApi);
        _ = await deleteService.ReconcileAsync(CancellationToken.None);
        var deleteFile = Directory.GetFiles(deletePaths.SharedRoot, "SKILL.md", SearchOption.AllDirectories)
            .Single(path => File.ReadAllText(path) == "base delete\n");
        await File.WriteAllTextAsync(deleteFile, "offline delete edit\n");
        _ = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
            $"/api/library/skills/{deletedSkill.SkillId:D}/delete",
            new(Guid.NewGuid(), deletedSkill.RevisionId!.Value));
        var deleteResult = await deleteService.ReconcileAsync(CancellationToken.None);
        Assert.True(deleteResult.Conflicts >= 1);
        Assert.Equal("offline delete edit\n", await File.ReadAllTextAsync(deleteFile));
    }

    [Fact]
    public async Task RemoteRenameKeepsTrackedDirectoryCleanThroughLaterChanges()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Rename observer");
        var paths = BackgroundServicePaths.Resolve(
            Path.Combine(fixture.Root, "remote-rename-config"),
            Path.Combine(fixture.Root, "remote-rename-data"));
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills",
            new(Guid.NewGuid(), "Original name",
                [new("SKILL.md", Convert.ToBase64String("base\n"u8.ToArray()))], null));
        using var api = fixture.CreateApi(device.Credential);
        await using var service = new BackgroundServiceReconciler(paths, api);
        _ = await service.ReconcileAsync(CancellationToken.None);
        var file = Directory.GetFiles(paths.SharedRoot, "SKILL.md", SearchOption.AllDirectories).Single();
        var workingDirectory = Path.GetDirectoryName(file)!;

        var renamed = await fixture.SendOwnerMutationAsync<RenameSkillRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/rename",
            new(Guid.NewGuid(), created.RevisionId!.Value, "Synchronized name"));
        var renameResult = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(1, renameResult.AppliedChanges);
        Assert.Equal(0, renameResult.Conflicts);
        Assert.Empty(await service.ListPendingAsync(CancellationToken.None));
        Assert.True(Directory.Exists(workingDirectory));

        var published = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/revisions",
            new(Guid.NewGuid(), renamed.RevisionId!.Value, "Synchronized name",
                [new("SKILL.md", Convert.ToBase64String("remote update\n"u8.ToArray()))], null));
        var publishResult = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(1, publishResult.AppliedChanges);
        Assert.Equal(0, publishResult.Conflicts);
        Assert.Empty(await service.ListPendingAsync(CancellationToken.None));
        Assert.Equal("remote update\n", await File.ReadAllTextAsync(file));

        await File.WriteAllTextAsync(file, "local edit\n");
        var uploadResult = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(1, uploadResult.UploadedOperations);
        Assert.Equal(0, uploadResult.Conflicts);
        Assert.Empty(await service.ListPendingAsync(CancellationToken.None));
        Assert.Equal("Synchronized name", (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>(
            $"/api/library/skills/{created.SkillId:D}"))!.Skill.Name);
        Assert.Equal("local edit\n", await fixture.Client.GetStringAsync(
            $"/api/library/skills/{created.SkillId:D}/files/SKILL.md"));

        var deleted = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
            $"/api/library/skills/{created.SkillId:D}/delete",
            new(Guid.NewGuid(), (await service.ListSkillStatesAsync(CancellationToken.None)).Single().BaseRevisionId!.Value.Value));
        var deleteResult = await service.ReconcileAsync(CancellationToken.None);
        Assert.Equal(1, deleteResult.AppliedChanges);
        Assert.Equal(0, deleteResult.Conflicts);
        Assert.Empty(await service.ListPendingAsync(CancellationToken.None));
        Assert.False(Directory.Exists(workingDirectory));
        Assert.NotNull(deleted.RevisionId);
        Assert.NotNull(published.RevisionId);
    }

    private static async Task<SessionResponse> SetupOwnerAsync(HttpClient client)
    {
        using var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
        {
            Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
        };
        setup.Headers.Add("X-Skillhold-Bootstrap", BootstrapSecret);
        using var response = await client.SendAsync(setup);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
    }

    private static async Task<ClaimPairingResponse> EnrollAsync(
        HttpClient client,
        string csrfToken,
        string name)
    {
        using var begin = await client.PostAsJsonAsync(
            "/api/pairings",
            new BeginPairingRequest(
                name,
                "fixture-process",
                "0.3.0-test",
                new ProtocolRange(1, 1, 1),
                ["shared-library-sync-v1"]));
        begin.EnsureSuccessStatusCode();
        var pairing = (await begin.Content.ReadFromJsonAsync<BeginPairingResponse>())!;
        using var approve = new HttpRequestMessage(HttpMethod.Post, $"/api/pairings/{pairing.PairingId:D}/approve");
        approve.Headers.Add("X-CSRF-Token", csrfToken);
        using var approved = await client.SendAsync(approve);
        approved.EnsureSuccessStatusCode();
        using var claim = Fixture.DeviceRequest(
            pairing.PendingSecret,
            HttpMethod.Post,
            $"/api/pairings/{pairing.PairingId:D}/claim");
        using var claimed = await client.SendAsync(claim);
        claimed.EnsureSuccessStatusCode();
        return (await claimed.Content.ReadFromJsonAsync<ClaimPairingResponse>())!;
    }

    private static Process StartServerProcess(string root, Uri serverUri)
    {
        var start = DotnetProcess(typeof(Skillhold.Server.Program).Assembly.Location);
        start.ArgumentList.Add("--urls");
        start.ArgumentList.Add(serverUri.ToString());
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["Authority__DatabasePath"] = Path.Combine(root, "authority.sqlite3");
        start.Environment["Authority__BootstrapSecret"] = BootstrapSecret;
        start.Environment["Authority__AllowInsecureCookies"] = "true";
        start.Environment["Library__StoreRoot"] = Path.Combine(root, "store");
        start.Environment["Library__CanonicalRoot"] = Path.Combine(root, "canonical");
        start.Environment["Library__ReconcileSeconds"] = "3600";
        return Process.Start(start) ?? throw new InvalidOperationException("The server process did not start.");
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunBackgroundServiceProcessAsync(
        BackgroundServicePaths paths)
    {
        var start = DotnetProcess(typeof(Skillhold.Agent.Program).Assembly.Location);
        start.Environment["SKILLHOLD_TARGET_HOME"] = Path.Combine(paths.DataRoot, "target-home");
        start.ArgumentList.Add("run");
        start.ArgumentList.Add("--once");
        start.ArgumentList.Add("--config-root");
        start.ArgumentList.Add(paths.ConfigRoot);
        start.ArgumentList.Add("--data-root");
        start.ArgumentList.Add(paths.DataRoot);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("The background service process did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        return (process.ExitCode, await output, await error);
    }

    private static ProcessStartInfo DotnetProcess(string assemblyPath)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ??
            Environment.ProcessPath ??
            "dotnet";
        var start = new ProcessStartInfo(host)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(assemblyPath)!,
        };
        start.ArgumentList.Add(assemblyPath);
        return start;
    }

    private static int ReservePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task WaitForServerAsync(
        HttpClient client,
        Process server,
        Task<string> output,
        Task<string> error)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (server.HasExited)
            {
                throw new InvalidOperationException(
                    $"Server exited with {server.ExitCode}. Output: {await output} Error: {await error}");
            }

            try
            {
                using var response = await client.GetAsync("/api/bootstrap");
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The server process did not become ready.");
    }

    internal sealed class Fixture : IAsyncDisposable
    {
        private readonly string root;
        private readonly Factory factory;

        private Fixture(string root, Factory factory, HttpClient client, string csrfToken)
        {
            this.root = root;
            this.factory = factory;
            Client = client;
            CsrfToken = csrfToken;
        }

        public HttpClient Client { get; }

        public string Root => root;

        public string CsrfToken { get; }

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), $"skillhold-device-sync-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var factory = new Factory(root);
            var client = factory.CreateClient();
            using var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
            {
                Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
            };
            setup.Headers.Add("X-Skillhold-Bootstrap", BootstrapSecret);
            using var setupResponse = await client.SendAsync(setup);
            setupResponse.EnsureSuccessStatusCode();
            var session = await setupResponse.Content.ReadFromJsonAsync<SessionResponse>();
            return new(root, factory, client, session!.CsrfToken!);
        }

        public async Task<ClaimPairingResponse> EnrollAsync(string name)
        {
            using var beginResponse = await Client.PostAsJsonAsync(
                "/api/pairings",
                new BeginPairingRequest(
                    name,
                    "fixture-linux",
                    "0.3.0-test",
                    new ProtocolRange(1, 1, 1),
                    ["shared-library-sync-v1"]));
            beginResponse.EnsureSuccessStatusCode();
            var pairing = (await beginResponse.Content.ReadFromJsonAsync<BeginPairingResponse>())!;

            using var approve = new HttpRequestMessage(
                HttpMethod.Post,
                $"/api/pairings/{pairing.PairingId:D}/approve");
            approve.Headers.Add("X-CSRF-Token", CsrfToken);
            using var approveResponse = await Client.SendAsync(approve);
            approveResponse.EnsureSuccessStatusCode();

            using var claim = DeviceRequest(
                pairing.PendingSecret,
                HttpMethod.Post,
                $"/api/pairings/{pairing.PairingId:D}/claim");
            using var claimResponse = await Client.SendAsync(claim);
            claimResponse.EnsureSuccessStatusCode();
            return (await claimResponse.Content.ReadFromJsonAsync<ClaimPairingResponse>())!;
        }

        public async Task RevokeAsync(Guid deviceId)
        {
            using var revoke = new HttpRequestMessage(HttpMethod.Post, $"/api/devices/{deviceId:D}/revoke");
            revoke.Headers.Add("X-CSRF-Token", CsrfToken);
            using var response = await Client.SendAsync(revoke);
            response.EnsureSuccessStatusCode();
        }

        public async Task<TResponse> SendDeviceAsync<TRequest, TResponse>(
            string credential,
            HttpMethod method,
            string path,
            TRequest? body)
        {
            using var request = DeviceRequest(credential, method, path, body is null ? null : JsonContent.Create(body));
            using var response = await Client.SendAsync(request);
            var detail = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, detail);
            return (await response.Content.ReadFromJsonAsync<TResponse>())!;
        }

        public async Task SendDeviceNoContentAsync<TRequest>(string credential, string path, TRequest body)
        {
            using var request = DeviceRequest(credential, HttpMethod.Post, path, JsonContent.Create(body));
            using var response = await Client.SendAsync(request);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        public async Task<TResponse> SendOwnerMutationAsync<TRequest, TResponse>(string path, TRequest body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = JsonContent.Create(body),
            };
            request.Headers.Add("X-CSRF-Token", CsrfToken);
            using var response = await Client.SendAsync(request);
            var detail = await response.Content.ReadAsStringAsync();
            Assert.True(response.IsSuccessStatusCode, detail);
            return (await response.Content.ReadFromJsonAsync<TResponse>())!;
        }

        public static HttpRequestMessage DeviceRequest(
            string credential,
            HttpMethod method,
            string path,
            HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, path) { Content = content };
            request.Headers.Authorization = new("Bearer", credential);
            request.Headers.Add("X-Skillhold-Protocol", "1");
            return request;
        }

        public HubConnection CreateHubConnection(string credential) =>
            new HubConnectionBuilder()
                .WithUrl(
                    new Uri(Client.BaseAddress!, "/hubs/device-events"),
                    options =>
                    {
                        options.Transports = HttpTransportType.LongPolling;
                        options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
                        options.Headers.Add("Authorization", $"Bearer {credential}");
                        options.Headers.Add("X-Skillhold-Protocol", "1");
                    })
                .Build();

        public BackgroundServiceApiClient CreateApi(string credential) =>
            new(Client.BaseAddress!, credential, factory.Server.CreateHandler());

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class Factory : WebApplicationFactory<Skillhold.Server.Program>
    {
        private readonly Dictionary<string, string?> previous = [];

        public Factory(string root)
        {
            var values = new Dictionary<string, string?>
            {
                ["Authority__DatabasePath"] = Path.Combine(root, "authority.sqlite3"),
                ["Authority__BootstrapSecret"] = BootstrapSecret,
                ["Authority__AllowInsecureCookies"] = "true",
                ["Library__StoreRoot"] = Path.Combine(root, "store"),
                ["Library__CanonicalRoot"] = Path.Combine(root, "canonical"),
                ["Library__ReconcileSeconds"] = "3600",
            };
            foreach (var (key, value) in values)
            {
                previous[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, value);
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseEnvironment("Development");

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            foreach (var (key, value) in previous)
            {
                Environment.SetEnvironmentVariable(key, value);
            }
        }
    }
}
