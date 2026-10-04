using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Skillhold.Notifications;

public static class NotificationPipeProtocol
{
    public const int Version = 1;
    public const int MaximumFrameBytes = 128 * 1024;
    public const string Hello = "hello";
    public const string Acknowledge = "acknowledge";
    public const string Delivery = "delivery";
    public const string Acknowledged = "acknowledged";
    public const string Error = "error";

    public static string Name(Guid deviceId) => $"Skillhold.Notifications.{deviceId:N}";
}

public sealed record NotificationPipeRequest(
    string Type,
    int Protocol,
    Guid DeviceId,
    string? TrayInstanceId = null,
    bool IsReturning = false,
    bool IsQuiet = false,
    bool Enabled = true,
    long? AcknowledgeThrough = null);

public sealed record NotificationPipeResponse(
    string Type,
    int Protocol,
    bool Accepted,
    string? Error = null,
    NotificationDelivery? Delivery = null,
    long? AcknowledgedThrough = null);

/// <summary>
/// User-scoped named-pipe server used by the background agent. The server
/// handles one framed request per connection, making tray retries naturally
/// idempotent and keeping the pipe easy to supervise with the agent.
/// </summary>
public sealed class NotificationPipeServer : IAsyncDisposable
{
    private const int InitialMaximumItems = 32;
    private const int MaximumTrayInstanceIdLength = 64;
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private readonly NotificationJournal journal;
    private readonly Guid deviceId;
    private readonly string pipeName;
    private readonly SemaphoreSlim stopGate = new(1, 1);
    private readonly Dictionary<string, long> offeredSequences = new(StringComparer.Ordinal);
    private readonly object offeredGate = new();
    private CancellationTokenSource? stopSource;
    private Task? loop;
    private bool disposed;

    public NotificationPipeServer(NotificationJournal journal, Guid deviceId, string? pipeName = null)
    {
        this.journal = journal ?? throw new ArgumentNullException(nameof(journal));
        this.deviceId = deviceId;
        this.pipeName = pipeName ?? NotificationPipeProtocol.Name(deviceId);
        ValidatePipeName(this.pipeName);
    }

    public string PipeName => pipeName;
    public bool UsesCurrentUserOnly => pipeName.Length > 0;

    public Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (loop is not null) return loop;
        stopSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        loop = AcceptLoopAsync(stopSource.Token);
        return loop;
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        if (stopSource is not null)
        {
            await stopGate.WaitAsync();
            try
            {
                stopSource.Cancel();
                if (loop is not null)
                {
                    try { await loop; }
                    catch (OperationCanceledException) { }
                }
            }
            finally
            {
                stopGate.Release();
                stopSource.Dispose();
            }
        }
        stopGate.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        await journal.InitializeAsync(cancellationToken);
        // Keep the listener alive between requests. A client can reconnect as
        // soon as it reads a response; replacing the Unix listener then would
        // discard that queued connection before the next accept.
        await using var server = CreateServerStream();
        while (!cancellationToken.IsCancellationRequested)
        {
            var accepted = false;
            try
            {
                await server.WaitForConnectionAsync(cancellationToken);
                accepted = true;
                // Start the frame timeout only after a tray has connected. An
                // idle named pipe must remain available indefinitely; otherwise
                // the first connection after 30 seconds would inherit an
                // already-cancelled request token.
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(30));
                await HandleConnectionAsync(server, requestTimeout.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A client that never completes a frame cannot hold the
                // single-instance pipe open indefinitely.
            }
            catch (IOException) when (!cancellationToken.IsCancellationRequested)
            {
                // A disconnected tray or a failed connection is harmless; a
                // later tray poll creates a new connection and retries.
            }
            catch (JsonException) when (!cancellationToken.IsCancellationRequested)
            {
                // Malformed frames are rejected by closing the user-scoped
                // connection. They never reach the journal.
            }
            catch (InvalidDataException) when (!cancellationToken.IsCancellationRequested)
            {
                // Invalid frame sizes are rejected and the pipe is recycled.
            }
            catch (ArgumentOutOfRangeException) when (!cancellationToken.IsCancellationRequested)
            {
                // Invalid acknowledgement sequences are rejected and the
                // pipe is recycled.
            }
            finally
            {
                // A failed response write can mark the stream Broken, making
                // IsConnected false. Disconnect still resets that accepted
                // connection so the listener can accept another tray.
                if (accepted) server.Disconnect();
            }
        }
    }

    private async Task HandleConnectionAsync(Stream stream, CancellationToken cancellationToken)
    {
        var request = await ReadFrameAsync<NotificationPipeRequest>(stream, cancellationToken);
        if (request is null)
        {
            return;
        }

        NotificationPipeResponse response;
        if (request.Protocol != NotificationPipeProtocol.Version)
        {
            response = ErrorResponse("unsupported_protocol");
        }
        else if (request.DeviceId != deviceId)
        {
            response = ErrorResponse("device_mismatch");
        }
        else if (!TryNormalizeTrayInstanceId(request.TrayInstanceId, out var trayInstanceId))
        {
            response = ErrorResponse("invalid_tray_instance");
        }
        else if (string.Equals(request.Type, NotificationPipeProtocol.Hello, StringComparison.Ordinal) ||
            string.Equals(request.Type, "subscribe", StringComparison.Ordinal))
        {
            // A tray can receive up to 32 grouped items, but the metadata in
            // each group is user-controlled and a valid journal response may
            // exceed the pipe frame bound. Remove an old offer before trying
            // candidate batches, then publish only the first serialized batch
            // that fits. This prevents an oversized discarded batch from being
            // acknowledged through a stale offer.
            if (trayInstanceId is not null)
            {
                lock (offeredGate) offeredSequences.Remove(trayInstanceId);
            }

            var maximumItems = InitialMaximumItems;
            while (true)
            {
                var delivery = await journal.GetDeliveryAsync(
                    deviceId,
                    new NotificationFetchOptions(
                        request.IsReturning,
                        request.IsQuiet,
                        request.Enabled,
                        maximumItems),
                    cancellationToken);
                var candidate = new NotificationPipeResponse(
                    NotificationPipeProtocol.Delivery,
                    NotificationPipeProtocol.Version,
                    true,
                    Delivery: delivery);
                if (SerializedFrameFits(candidate))
                {
                    if (trayInstanceId is not null)
                    {
                        lock (offeredGate) offeredSequences[trayInstanceId] = delivery.AcknowledgeThrough;
                    }
                    response = candidate;
                    break;
                }

                if (maximumItems == 1)
                {
                    throw new InvalidDataException("The notification delivery cannot fit within the pipe frame bound.");
                }

                maximumItems = Math.Max(1, maximumItems / 2);
            }
        }
        else if (string.Equals(request.Type, NotificationPipeProtocol.Acknowledge, StringComparison.Ordinal) &&
            request.AcknowledgeThrough is { } sequence)
        {
            var offered = true;
            if (trayInstanceId is not null)
            {
                lock (offeredGate)
                {
                    offered = offeredSequences.TryGetValue(trayInstanceId, out var highestOffered) &&
                        sequence <= highestOffered;
                }
            }
            response = offered
                ? new(NotificationPipeProtocol.Acknowledged, NotificationPipeProtocol.Version,
                    true, AcknowledgedThrough: (await journal.AcknowledgeAsync(deviceId, sequence, cancellationToken)).AcknowledgedSequence)
                : ErrorResponse("acknowledgement_not_offered");
        }
        else
        {
            response = ErrorResponse("invalid_request");
        }

        await WriteFrameAsync(stream, response, cancellationToken);
    }

    private NamedPipeServerStream CreateServerStream()
    {
        // CurrentUserOnly verifies both account and elevation level on
        // Windows. It also creates a 0600 Unix socket on runtimes that expose
        // named pipes over Unix sockets, which keeps test fixtures narrow.
        return new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            0,
            0);
    }

    private static NotificationPipeResponse ErrorResponse(string error) =>
        new(NotificationPipeProtocol.Error, NotificationPipeProtocol.Version, false, error);

    internal static JsonSerializerOptions CreateJsonOptions() => new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    internal static async Task<T?> ReadFrameAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        var lengthBytes = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(lengthBytes, cancellationToken);
        var length = BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
        if (length is < 1 or > NotificationPipeProtocol.MaximumFrameBytes)
        {
            throw new InvalidDataException("The notification pipe frame is outside the permitted size.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        return JsonSerializer.Deserialize<T>(payload, JsonOptions);
    }

    internal static async Task WriteFrameAsync<T>(Stream stream, T value, CancellationToken cancellationToken)
    {
        var payload = SerializeFrame(value);

        var lengthBytes = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(lengthBytes, payload.Length);
        await stream.WriteAsync(lengthBytes, cancellationToken);
        await stream.WriteAsync(payload, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static bool SerializedFrameFits<T>(T value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions).Length <= NotificationPipeProtocol.MaximumFrameBytes;

    private static byte[] SerializeFrame<T>(T value)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        if (payload.Length > NotificationPipeProtocol.MaximumFrameBytes)
        {
            throw new InvalidDataException("The notification pipe response is outside the permitted size.");
        }

        return payload;
    }

    private static bool TryNormalizeTrayInstanceId(string? value, out string? normalized)
    {
        normalized = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return normalized is null || normalized.Length <= MaximumTrayInstanceIdLength;
    }

    private static void ValidatePipeName(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 240 ||
            value.IndexOfAny(['/', '\\', '\0']) >= 0)
        {
            throw new ArgumentException("The notification pipe name is invalid.", nameof(value));
        }
    }
}

/// <summary>
/// Tray-facing facade. It has no HTTP fallback: the only transport is the
/// enrolled user's named pipe owned by the background agent.
/// </summary>
public sealed class NotificationPipeClient
{
    private static readonly JsonSerializerOptions JsonOptions = NotificationPipeServer.CreateJsonOptions();
    private readonly Guid deviceId;
    private readonly string pipeName;

    public NotificationPipeClient(Guid deviceId, string? pipeName = null)
    {
        this.deviceId = deviceId;
        pipeName = pipeName ?? NotificationPipeProtocol.Name(deviceId);
        if (string.IsNullOrWhiteSpace(pipeName)) throw new ArgumentException("A pipe name is required.", nameof(pipeName));
        this.pipeName = pipeName;
    }

    public string PipeName => pipeName;
    public bool UsesCurrentUserOnly => pipeName.Length > 0;

    public async Task<NotificationDelivery> FetchAsync(
        bool isReturning = false,
        bool isQuiet = false,
        bool enabled = true,
        string? trayInstanceId = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(new NotificationPipeRequest(
            NotificationPipeProtocol.Hello,
            NotificationPipeProtocol.Version,
            deviceId,
            TrayInstanceId: NormalizeTrayInstanceId(trayInstanceId),
            IsReturning: isReturning,
            IsQuiet: isQuiet,
            Enabled: enabled), timeout, cancellationToken);
        if (!response.Accepted || response.Delivery is null)
        {
            throw new NotificationPipeException(response.Error ?? "notification_delivery_failed");
        }
        return response.Delivery;
    }

    public async Task<NotificationAckResult> AcknowledgeAsync(
        long sequence,
        string? trayInstanceId = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var response = await SendAsync(new NotificationPipeRequest(
            NotificationPipeProtocol.Acknowledge,
            NotificationPipeProtocol.Version,
            deviceId,
            TrayInstanceId: NormalizeTrayInstanceId(trayInstanceId),
            AcknowledgeThrough: sequence), timeout, cancellationToken);
        if (!response.Accepted || response.AcknowledgedThrough is not { } acknowledged)
        {
            throw new NotificationPipeException(response.Error ?? "notification_acknowledgement_failed");
        }
        return new(deviceId, acknowledged, acknowledged >= sequence);
    }

    public async Task<NotificationDelivery> FetchAndAcknowledgeAsync(
        Func<NotificationDelivery, Task<bool>> accepted,
        bool isReturning = false,
        bool isQuiet = false,
        bool enabled = true,
        string? trayInstanceId = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accepted);
        var delivery = await FetchAsync(isReturning, isQuiet, enabled, trayInstanceId, timeout, cancellationToken);
        if (delivery.AcknowledgeThrough > delivery.Cursor && await accepted(delivery))
        {
            await AcknowledgeAsync(delivery.AcknowledgeThrough, trayInstanceId, timeout, cancellationToken);
        }
        return delivery;
    }

    private async Task<NotificationPipeResponse> SendAsync(
        NotificationPipeRequest request,
        TimeSpan? timeout,
        CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
        await using var client = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(linked.Token);
        await NotificationPipeServer.WriteFrameAsync(client, request, linked.Token);
        return await NotificationPipeServer.ReadFrameAsync<NotificationPipeResponse>(client, linked.Token)
            ?? throw new NotificationPipeException("empty_notification_pipe_response");
    }

    private static string? NormalizeTrayInstanceId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim();
        if (normalized.Length > 64) throw new ArgumentException("The tray instance ID is too long.", nameof(value));
        return normalized;
    }
}

public sealed class NotificationPipeException(string code) : IOException(code)
{
    public string Code { get; } = code;
}
