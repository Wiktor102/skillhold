using Skillhold.Notifications;

namespace Skillhold.Runtime.Tests;

public sealed class NotificationJournalTests
{
    [Fact]
    public async Task CompletedOperationsReleaseDatabaseHandlesAndRetainDurableState()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        var appended = await fixture.Journal.AppendAsync(new NotificationEvent(
            "handle-lifetime", NotificationKind.Failure, Code: "delivery_failed"));
        var delivery = await fixture.Journal.GetDeliveryAsync(device);
        await fixture.Journal.AcknowledgeAsync(device, delivery.AcknowledgeThrough);

        // On Windows this fails if a disposed connection still leaves a pooled
        // SQLite handle open. It also covers callers cleaning up before the
        // journal itself leaves its await-using scope.
        using (var exclusive = new FileStream(fixture.Journal.DatabasePath,
            FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(exclusive.Length > 0);
        }

        await fixture.RestartAsync();
        Assert.Equal(appended.Sequence, (await fixture.Journal.GetCursorAsync(device)).AcknowledgedSequence);
        Assert.Equal(1, (await fixture.Journal.GetStatusAsync(device)).UnresolvedCount);
        Assert.False((await fixture.Journal.AppendAsync(new NotificationEvent(
            "handle-lifetime", NotificationKind.Failure))).Published);
    }

    [Fact]
    public async Task JournalRestartsReplaysAndDeduplicatesSourceEventIds()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        var source = Guid.NewGuid();
        var first = await fixture.Journal.AppendAsync(new NotificationEvent(
            "change-001", NotificationKind.SharedChange, NotificationOrigin.ExternalDevice,
            source, "Synthetic source", Guid.NewGuid(), "Synthetic skill", Guid.NewGuid()));
        var duplicate = await fixture.Journal.AppendAsync(new NotificationEvent(
            "change-001", NotificationKind.SharedChange, NotificationOrigin.ExternalDevice,
            source, "Synthetic source", Guid.NewGuid(), "A different payload is ignored", Guid.NewGuid()));

        Assert.True(first.Published);
        Assert.False(duplicate.Published);
        Assert.Equal(first.Sequence, duplicate.Sequence);
        var beforeRestart = await fixture.Journal.GetDeliveryAsync(device);
        Assert.Single(beforeRestart.Items);
        Assert.Equal(1, beforeRestart.Items[0].Count);

        await fixture.RestartAsync();
        var replay = await fixture.Journal.GetDeliveryAsync(device);
        Assert.Single(replay.Items);
        Assert.Equal(beforeRestart.AcknowledgeThrough, replay.AcknowledgeThrough);
        await fixture.Journal.AcknowledgeAsync(device, replay.AcknowledgeThrough);
        var duplicateAcknowledgement = await fixture.Journal.AcknowledgeAsync(device, replay.AcknowledgeThrough);
        Assert.False(duplicateAcknowledgement.Advanced);
        Assert.Equal(replay.AcknowledgeThrough, duplicateAcknowledgement.AcknowledgedSequence);
        Assert.Empty((await fixture.Journal.GetDeliveryAsync(device)).Items);

        await fixture.RestartAsync();
        var replayAfterPrune = await fixture.Journal.AppendAsync(new NotificationEvent(
            "change-001", NotificationKind.SharedChange, NotificationOrigin.ExternalDevice,
            source, "Synthetic source", Guid.NewGuid(), "A replay after pruning", Guid.NewGuid()));
        Assert.False(replayAfterPrune.Published);
        Assert.Equal(first.Sequence, replayAfterPrune.Sequence);
        Assert.Empty((await fixture.Journal.GetDeliveryAsync(device)).Items);
    }

    [Fact]
    public async Task CursorsAreScopedPerDeviceAndBothReceiveTheSameEvent()
    {
        await using var fixture = await Fixture.CreateAsync();
        var firstDevice = Guid.NewGuid();
        var secondDevice = Guid.NewGuid();
        await fixture.Journal.AppendAsync(new NotificationEvent(
            "change-a", NotificationKind.SharedChange, NotificationOrigin.ExternalDevice,
            Guid.NewGuid(), "Device A", Guid.NewGuid(), "Skill A"));
        await fixture.Journal.AppendAsync(new NotificationEvent(
            "change-b", NotificationKind.SharedChange, NotificationOrigin.ExternalDevice,
            Guid.NewGuid(), "Device B", Guid.NewGuid(), "Skill B"));

        var first = await fixture.Journal.GetDeliveryAsync(firstDevice);
        var second = await fixture.Journal.GetDeliveryAsync(secondDevice);
        Assert.Equal(2, first.Items.Single().Count);
        Assert.Equal(2, second.Items.Single().Count);
        await fixture.Journal.AcknowledgeAsync(firstDevice, first.AcknowledgeThrough);

        Assert.Empty((await fixture.Journal.GetDeliveryAsync(firstDevice)).Items);
        Assert.Equal(2, (await fixture.Journal.GetDeliveryAsync(secondDevice)).Items.Single().Count);
    }

    [Fact]
    public async Task ReturningTrayGetsOneCatchupSummaryAndUnresolvedFailure()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        for (var index = 0; index < 8; index++)
        {
            await fixture.Journal.AppendAsync(new NotificationEvent(
                $"change-{index}", NotificationKind.SharedChange, NotificationOrigin.ExternalDevice,
                Guid.NewGuid(), $"Device {index}", Guid.NewGuid(), $"Skill {index}"));
        }

        await fixture.Journal.AppendAsync(new NotificationEvent(
            "failure-001", NotificationKind.Failure, NotificationOrigin.BackgroundService,
            Code: "delivery_failed", EntityId: Guid.NewGuid()));
        var returning = await fixture.Journal.GetDeliveryAsync(device, new(IsReturning: true));

        Assert.True(returning.IsCatchUp);
        Assert.Equal(2, returning.Items.Count);
        Assert.Equal(8, returning.Items.Single(item => item.Kind == NotificationKind.SharedChange).Count);
        Assert.True(returning.Items.Single(item => item.Kind == NotificationKind.Failure).IsUnresolved);
        await fixture.Journal.AcknowledgeAsync(device, returning.AcknowledgeThrough);
        Assert.Empty((await fixture.Journal.GetDeliveryAsync(device)).Items);

        var stillUnresolved = await fixture.Journal.GetDeliveryAsync(device, new(IsReturning: true));
        Assert.Single(stillUnresolved.Items);
        Assert.Equal(NotificationKind.Failure, stillUnresolved.Items[0].Kind);
    }

    [Fact]
    public async Task QuietHoursSuppressRoutineSuccessButKeepFailuresVisible()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        await fixture.Journal.AppendAsync(new NotificationEvent(
            "change-quiet", NotificationKind.SharedChange, NotificationOrigin.ExternalDevice));
        await fixture.Journal.AppendAsync(new NotificationEvent(
            "failure-quiet", NotificationKind.Failure, NotificationOrigin.BackgroundService,
            Code: "conflict", EntityId: Guid.NewGuid()));

        var delivery = await fixture.Journal.GetDeliveryAsync(device, new(IsQuiet: true));
        Assert.True(delivery.SuppressedByQuietHours);
        Assert.DoesNotContain(delivery.Items, item => item.Kind == NotificationKind.SharedChange);
        Assert.Contains(delivery.Items, item => item.Kind == NotificationKind.Failure);
        await fixture.Journal.AcknowledgeAsync(device, delivery.AcknowledgeThrough);
    }

    [Fact]
    public async Task WebEditorNormalSuccessIsSuppressedButWebConflictsAreNot()
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Journal.AppendAsync(new NotificationEvent(
            "web-save", NotificationKind.SharedChange, NotificationOrigin.WebEditor,
            NormalSuccess: true));
        await fixture.Journal.AppendAsync(new NotificationEvent(
            "web-conflict", NotificationKind.Conflict, NotificationOrigin.WebEditor,
            Code: "revision_conflict", EntityId: Guid.NewGuid()));

        var delivery = await fixture.Journal.GetDeliveryAsync(Guid.NewGuid());
        Assert.Single(delivery.Items);
        Assert.Equal(NotificationKind.Conflict, delivery.Items[0].Kind);
    }

    [Fact]
    public async Task ReturningSummaryDoesNotLetOldUnresolvedFailuresStarvePendingEvents()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        for (var index = 0; index < 32; index++)
        {
            await fixture.Journal.AppendAsync(new NotificationEvent(
                $"old-failure-{index}", NotificationKind.Failure, NotificationOrigin.BackgroundService,
                Code: $"old-code-{index}", EntityId: Guid.NewGuid()));
        }

        var oldDelivery = await fixture.Journal.GetDeliveryAsync(device);
        await fixture.Journal.AcknowledgeAsync(device, oldDelivery.AcknowledgeThrough);
        var pending = await fixture.Journal.AppendAsync(new NotificationEvent(
            "new-failure", NotificationKind.Failure, NotificationOrigin.BackgroundService,
            Code: "new-code", EntityId: Guid.NewGuid()));

        var returning = await fixture.Journal.GetDeliveryAsync(device, new(IsReturning: true, MaximumItems: 1));

        Assert.Contains(returning.Items, item => item.Detail.Contains("new-code", StringComparison.Ordinal));
        Assert.Contains(returning.Items, item => item.IsUnresolved && item.Count == 32);
        Assert.Equal(pending.Sequence, returning.AcknowledgeThrough);
        Assert.False(returning.HasMore);
    }

    [Fact]
    public async Task LargeUnresolvedBacklogUsesOneBoundedCatchupSummary()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        for (var index = 0; index < 2049; index++)
        {
            await fixture.Journal.AppendAsync(new NotificationEvent(
                $"large-failure-{index}", NotificationKind.Failure, NotificationOrigin.BackgroundService,
                Code: "delivery_failed", EntityId: Guid.NewGuid()));
        }

        var cursor = 0L;
        while (true)
        {
            var page = await fixture.Journal.GetDeliveryAsync(device);
            if (page.AcknowledgeThrough <= cursor)
            {
                break;
            }

            cursor = page.AcknowledgeThrough;
            await fixture.Journal.AcknowledgeAsync(device, cursor);
        }

        var returning = await fixture.Journal.GetDeliveryAsync(device, new(IsReturning: true));

        var summary = Assert.Single(returning.Items);
        Assert.Equal(NotificationKind.Failure, summary.Kind);
        Assert.Equal(2049, summary.Count);
        Assert.False(returning.HasMore);
    }

    [Fact]
    public async Task RecoveredDeploymentCanFailAgainWithTheSameOperationIdentity()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        var entity = Guid.NewGuid();
        var failure = new NotificationEvent("same-deployment-operation", NotificationKind.Failure,
            EntityId: entity, Code: "deployment_unavailable");
        var first = await fixture.Journal.AppendEpisodeAsync(failure);
        Assert.False((await fixture.Journal.AppendEpisodeAsync(failure)).Published);
        await fixture.Journal.ResolveEntityAsync(entity);
        await fixture.Journal.AcknowledgeAsync(device, first.Sequence!.Value);
        await fixture.RestartAsync();
        var recurring = await fixture.Journal.AppendEpisodeAsync(failure);
        Assert.True(recurring.Published);
        Assert.True(recurring.Sequence > first.Sequence);
        Assert.False((await fixture.Journal.AppendEpisodeAsync(failure)).Published);
        Assert.Equal(1, (await fixture.Journal.GetStatusAsync(device)).UnresolvedCount);
    }

    [Fact]
    public async Task LimitedPagesDoNotOfferLaterRowsAcrossAnExcludedGroup()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        foreach (var code in new[] { "a", "b", "a" })
            await fixture.Journal.AppendAsync(new NotificationEvent(Guid.NewGuid().ToString(),
                NotificationKind.Failure, Code: code));
        for (var sequence = 1L; sequence <= 3; sequence++)
        {
            var page = await fixture.Journal.GetDeliveryAsync(device, new(MaximumItems: 1));
            var item = Assert.Single(page.Items);
            Assert.Equal(1, item.Count);
            Assert.Equal(sequence, item.FirstSequence);
            Assert.Equal(sequence, item.LastSequence);
            Assert.Equal(sequence, page.AcknowledgeThrough);
            await fixture.Journal.AcknowledgeAsync(device, page.AcknowledgeThrough);
        }
        Assert.Empty((await fixture.Journal.GetDeliveryAsync(device)).Items);
    }

    [Fact]
    public async Task ReturningBacklogAggregatesWholeRangeAndHistoricalAlertsOnce()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = Guid.NewGuid();
        await fixture.Journal.AppendAsync(new NotificationEvent("old-alert", NotificationKind.Failure, Code: "old"));
        await fixture.Journal.AcknowledgeAsync(device, 1);
        for (var index = 0; index < 2049; index++)
            await fixture.Journal.AppendAsync(new NotificationEvent($"routine-{index}", NotificationKind.SharedChange,
                SourceDeviceId: Guid.NewGuid(), SourceDeviceName: new string('s', 160),
                SkillId: Guid.NewGuid(), SkillName: new string('n', 160), RevisionId: Guid.NewGuid()));
        await fixture.Journal.AppendAsync(new NotificationEvent("new-alert", NotificationKind.Failure, Code: "new"));
        await fixture.Journal.AppendAsync(new NotificationEvent("new-conflict", NotificationKind.Conflict, Code: "conflict"));
        var options = new NotificationFetchOptions(IsReturning: true, MaximumItems: 1);
        var delivery = await fixture.Journal.GetDeliveryAsync(device, options);
        Assert.True(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(delivery).Length < 65536);
        Assert.NotNull(delivery.Items.Single(item => item.Kind == NotificationKind.SharedChange).Sources[0].RevisionId);
        Assert.False(delivery.HasMore);
        Assert.Equal(2052, delivery.AcknowledgeThrough);
        Assert.Equal(2049, Assert.Single(delivery.Items, item => item.Kind == NotificationKind.SharedChange).Count);
        Assert.Equal(2, delivery.Items.Where(item => item.Kind == NotificationKind.Failure).Sum(item => item.Count));
        Assert.Contains(delivery.Items, item => item.Kind == NotificationKind.Conflict);
        var retry = await fixture.Journal.GetDeliveryAsync(device, options);
        Assert.Equal(delivery.AcknowledgeThrough, retry.AcknowledgeThrough);
        Assert.Equal(delivery.Items.Select(item => (item.Kind, item.Count)), retry.Items.Select(item => (item.Kind, item.Count)));
        await fixture.Journal.AcknowledgeAsync(device, delivery.AcknowledgeThrough);
        Assert.Empty((await fixture.Journal.GetDeliveryAsync(device)).Items);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Fixture(string root, NotificationJournal journal)
        {
            Root = root;
            Journal = journal;
        }

        public string Root { get; }
        public NotificationJournal Journal { get; private set; }

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), $"skillhold-notifications-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var journal = new NotificationJournal(Path.Combine(root, "notifications.sqlite3"));
            await journal.InitializeAsync();
            return new(root, journal);
        }

        public async Task RestartAsync()
        {
            await Journal.DisposeAsync();
            Journal = new NotificationJournal(Path.Combine(Root, "notifications.sqlite3"));
            await Journal.InitializeAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Journal.DisposeAsync();
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }
}
