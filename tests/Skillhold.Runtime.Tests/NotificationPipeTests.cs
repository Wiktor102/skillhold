using System.Buffers.Binary;
using System.IO.Pipes;
using System.Reflection;
using System.Text.Json;
using Skillhold.Notifications;

namespace Skillhold.Runtime.Tests;

public sealed class NotificationPipeTests
{
    [Fact]
    public async Task ProductionStreamsRestrictAccessToCurrentUser()
    {
        var device = Guid.NewGuid();
        await using var journal = new NotificationJournal(
            Path.Combine(Path.GetTempPath(), $"skillhold-unused-{Guid.NewGuid():N}.sqlite3"));
        await using var server = new NotificationPipeServer(journal, device);
        var client = new NotificationPipeClient(device);
        await using var serverStream = server.CreateServerStream();
        await using var clientStream = client.CreateClientStream();

        // Inspect the runtime's restriction on the real production streams.
        // A pipe name or a separately declared option cannot establish this.
        var restriction = typeof(PipeStream).GetProperty(
            "IsCurrentUserOnly", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(restriction);
        Assert.Equal(true, restriction.GetValue(serverStream));
        Assert.Equal(true, restriction.GetValue(clientStream));
    }

    [Fact]
    public async Task UserPipeFetchesAndAcknowledgesDurableDelivery()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-notification-pipe-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var device = Guid.NewGuid();
        await using var journal = new NotificationJournal(Path.Combine(root, "notifications.sqlite3"));
        await journal.InitializeAsync();
        await journal.AppendAsync(new NotificationEvent(
            "pipe-change", NotificationKind.SharedChange, NotificationOrigin.ExternalDevice,
            Guid.NewGuid(), "Synthetic source", Guid.NewGuid(), "Synthetic skill"));
        using var stop = new CancellationTokenSource();
        await using var server = new NotificationPipeServer(journal, device);
        var serverTask = server.StartAsync(stop.Token);
        var client = new NotificationPipeClient(device);
        NotificationDelivery? delivery = null;
        for (var attempt = 0; attempt < 5 && delivery is null; attempt++)
        {
            try
            {
                delivery = await client.FetchAsync(timeout: TimeSpan.FromMilliseconds(200));
            }
            catch (Exception exception) when ((exception is IOException or OperationCanceledException) && attempt < 4)
            {
                if (serverTask.IsFaulted)
                {
                    throw new Xunit.Sdk.XunitException(serverTask.Exception?.ToString());
                }
                await Task.Delay(10);
            }
        }

        Assert.NotNull(delivery);
        Assert.Single(delivery!.Items);
        await client.AcknowledgeAsync(delivery.AcknowledgeThrough);
        Assert.Empty((await journal.GetDeliveryAsync(device)).Items);

        stop.Cancel();
        await server.DisposeAsync();
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    [Fact]
    public async Task TrayDroppingBeforeResponseDoesNotBlockLaterFetchAndAcknowledgement()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-notification-drop-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        await using var journal = new NotificationJournal(Path.Combine(root, "notifications.sqlite3"));
        var device = Guid.NewGuid();
        await journal.AppendAsync(new NotificationEvent("drop-failure", NotificationKind.Failure));
        await using var server = new NotificationPipeServer(journal, device);
        using var stop = new CancellationTokenSource();
        var serverTask = server.StartAsync(stop.Token);
        var client = new NotificationPipeClient(device);
        const string trayInstanceId = "tray-after-drop";
        try
        {
            for (var index = 0; index < 16; index++)
            {
                using var requestTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await using (var dropped = new NamedPipeClientStream(".", server.PipeName,
                    PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                {
                    await dropped.ConnectAsync(requestTimeout.Token);
                    var payload = JsonSerializer.SerializeToUtf8Bytes(new NotificationPipeRequest(
                        NotificationPipeProtocol.Hello, NotificationPipeProtocol.Version, device,
                        "tray-dropped", IsReturning: true), JsonSerializerOptions.Web);
                    var frame = new byte[sizeof(int) + payload.Length];
                    BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
                    payload.CopyTo(frame.AsSpan(sizeof(int)));
                    await dropped.WriteAsync(frame, requestTimeout.Token);
                    // Close without reading the response, while the server is
                    // still fetching the durable delivery for this request.
                }

                var delivery = await client.FetchAsync(isReturning: true, trayInstanceId: trayInstanceId);
                Assert.Single(delivery.Items);
                var acknowledgement = await client.AcknowledgeAsync(delivery.AcknowledgeThrough, trayInstanceId);
                Assert.Equal(delivery.AcknowledgeThrough, acknowledgement.AcknowledgedSequence);
            }
        }
        finally
        {
            stop.Cancel();
            await server.DisposeAsync();
            await serverTask;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ImmediateFetchAcknowledgementReconnectsKeepTheListenerAvailable()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-notification-reconnect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        await using var journal = new NotificationJournal(Path.Combine(root, "notifications.sqlite3"));
        var device = Guid.NewGuid();
        await journal.AppendAsync(new NotificationEvent("reconnect-failure", NotificationKind.Failure));
        await using var server = new NotificationPipeServer(journal, device);
        using var stop = new CancellationTokenSource();
        var serverTask = server.StartAsync(stop.Token);
        var client = new NotificationPipeClient(device);
        const string trayInstanceId = "tray-immediate-reconnect";
        try
        {
            for (var index = 0; index < 64; index++)
            {
                var delivery = await client.FetchAsync(isReturning: true, trayInstanceId: trayInstanceId);
                Assert.Single(delivery.Items);
                var acknowledgement = await client.AcknowledgeAsync(delivery.AcknowledgeThrough, trayInstanceId);
                Assert.Equal(delivery.AcknowledgeThrough, acknowledgement.AcknowledgedSequence);
            }
        }
        finally
        {
            stop.Cancel();
            await server.DisposeAsync();
            await serverTask;
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task LargeGroupedMetadataIsBoundedAndEachFittingPageCanAdvance()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-notification-pipe-large-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var device = Guid.NewGuid();
        await using var journal = new NotificationJournal(Path.Combine(root, "notifications.sqlite3"));
        await journal.InitializeAsync();

        // Thirty-two failure codes with thirty-two source rows each exercise
        // the full grouped metadata shape. Names and codes are bounded by the
        // journal but deliberately use multi-byte characters so a 32-item
        // response exceeds the 128 KiB pipe frame limit.
        for (var codeIndex = 0; codeIndex < 32; codeIndex++)
        {
            var code = new string('界', 150) + $"{codeIndex:D2}";
            for (var sourceIndex = 0; sourceIndex < 32; sourceIndex++)
            {
                await journal.AppendAsync(new NotificationEvent(
                    $"large-pipe-{codeIndex:D2}-{sourceIndex:D2}",
                    NotificationKind.Failure,
                    NotificationOrigin.BackgroundService,
                    Guid.NewGuid(),
                    new string('源', 160),
                    Guid.NewGuid(),
                    new string('技', 160),
                    Guid.NewGuid(),
                    Code: code,
                    EntityId: Guid.NewGuid()));
            }
        }

        using var stop = new CancellationTokenSource();
        await using var server = new NotificationPipeServer(journal, device);
        var serverTask = server.StartAsync(stop.Token);
        var client = new NotificationPipeClient(device);
        const string trayInstanceId = "tray-large-frame";

        try
        {
            var delivery = await FetchEventuallyAsync(client, trayInstanceId, serverTask);
            Assert.InRange(delivery.Items.Count, 1, 31);
            Assert.True(delivery.HasMore);
            Assert.True(delivery.AcknowledgeThrough > delivery.Cursor);

            var pages = 0;
            while (true)
            {
                pages++;
                Assert.InRange(pages, 1, 64);
                Assert.True(delivery.AcknowledgeThrough > delivery.Cursor);
                var acknowledged = await client.AcknowledgeAsync(
                    delivery.AcknowledgeThrough,
                    trayInstanceId,
                    timeout: TimeSpan.FromSeconds(2));
                Assert.Equal(delivery.AcknowledgeThrough, acknowledged.AcknowledgedSequence);
                if (!delivery.HasMore)
                {
                    break;
                }

                var next = await FetchEventuallyAsync(client, trayInstanceId, serverTask);
                Assert.True(next.AcknowledgeThrough > next.Cursor);
                delivery = next;
            }

            var complete = await FetchEventuallyAsync(client, trayInstanceId, serverTask);
            Assert.Empty(complete.Items);
            Assert.False(complete.HasMore);
        }
        finally
        {
            stop.Cancel();
            await server.DisposeAsync();
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<NotificationDelivery> FetchEventuallyAsync(
        NotificationPipeClient client,
        string trayInstanceId,
        Task serverTask)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                return await client.FetchAsync(
                    trayInstanceId: trayInstanceId,
                    timeout: TimeSpan.FromSeconds(2));
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
                if (serverTask.IsFaulted)
                {
                    throw new Xunit.Sdk.XunitException(serverTask.Exception?.ToString());
                }

                await Task.Delay(25);
            }
        }

        throw new Xunit.Sdk.XunitException("The notification pipe did not become available.");
    }
}
