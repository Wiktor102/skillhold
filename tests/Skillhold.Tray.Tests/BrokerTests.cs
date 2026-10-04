using Skillhold.Notifications;

namespace Skillhold.Tray.Tests;

public sealed class BrokerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnavailableNativeNotificationsRetainCatchUpUntilAccepted(bool historical)
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-broker-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var device = Guid.NewGuid();
            await using var journal = new NotificationJournal(Path.Combine(root, "notifications.db"));
            var appended = await journal.AppendAsync(new NotificationEvent("fixture-failure", NotificationKind.Failure));
            if (historical) await journal.AcknowledgeAsync(device, appended.Sequence!.Value);
            await using var server = new NotificationPipeServer(journal, device);
            _ = server.StartAsync();
            var available = 0;
            var fetched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var shown = new TaskCompletionSource<NotificationItem>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var broker = new NotificationBrokerClient(device, "fixture-tray", true,
                item => { shown.TrySetResult(item); return true; },
                () => Volatile.Read(ref available) == 1);
            broker.AvailabilityChanged += (_, _) => fetched.TrySetResult();
            broker.Start();
            await fetched.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // Let the initial rejected delivery complete before native availability returns.
            await Task.Delay(100);
            Assert.False(shown.Task.IsCompleted);
            Assert.Equal(historical ? appended.Sequence!.Value : 0,
                (await journal.GetCursorAsync(device)).AcknowledgedSequence);
            Volatile.Write(ref available, 1);
            var notification = await shown.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(notification.IsUnresolved);
            Assert.True(notification.IsCatchUp);
            Assert.Equal(appended.Sequence, notification.LastSequence);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while ((await journal.GetCursorAsync(device)).AcknowledgedSequence < appended.Sequence!.Value &&
                   DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(20);
            }
            Assert.Equal(appended.Sequence, (await journal.GetCursorAsync(device)).AcknowledgedSequence);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
