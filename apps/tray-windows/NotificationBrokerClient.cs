using Skillhold.Notifications;

namespace Skillhold.Tray;

/// <summary>
/// Polls the per-device notification broker. The durable journal and its
/// cursor remain owned by the background agent; this process only displays and
/// acknowledges a batch after Windows accepts every toast in that batch.
/// </summary>
internal sealed class NotificationBrokerClient : IAsyncDisposable
{
    private readonly NotificationPipeClient _client;
    private readonly string _instanceId;
    private readonly Func<NotificationItem, bool> _showNotification;
    private readonly Func<TrayNotificationCursor, Task> _cursorAdvanced;
    private readonly Func<bool> _nativeNotificationsAvailable;
    private readonly CancellationTokenSource _stopping = new();
    private Task? _subscription;
    private long _cursor;
    private bool _enabled;
    private bool _returning = true;
    private bool _disposed;

    public NotificationBrokerClient(
        Guid deviceId,
        string instanceId,
        long cursor,
        bool enabled,
        Func<NotificationItem, bool> showNotification,
        Func<TrayNotificationCursor, Task> cursorAdvanced,
        Func<bool> nativeNotificationsAvailable)
    {
        _client = new NotificationPipeClient(deviceId);
        _instanceId = RequireInstanceId(instanceId);
        _cursor = Math.Max(0, cursor);
        _enabled = enabled;
        _showNotification = showNotification;
        _cursorAdvanced = cursorAdvanced;
        _nativeNotificationsAvailable = nativeNotificationsAvailable;
    }

    public bool IsConnected { get; private set; }

    public event EventHandler<string>? AvailabilityChanged;

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _subscription ??= Task.Run(() => PollAsync(_stopping.Token));
    }

    public void SetEnabled(bool enabled) => _enabled = enabled;

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopping.Cancel();
        if (_subscription is not null)
        {
            try
            {
                await _subscription;
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        }

        _stopping.Dispose();
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        var retry = TimeSpan.FromSeconds(1);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var delivery = await _client.FetchAsync(
                    isReturning: _returning,
                    isQuiet: false,
                    enabled: _enabled,
                    trayInstanceId: _instanceId,
                    timeout: TimeSpan.FromSeconds(3),
                    cancellationToken);
                IsConnected = true;
                AvailabilityChanged?.Invoke(this, "Notifications connected.");
                retry = TimeSpan.FromSeconds(1);

                var accepted = AcceptDelivery(delivery);
                if (accepted && delivery.AcknowledgeThrough > delivery.Cursor)
                {
                    var acknowledged = await _client.AcknowledgeAsync(
                        delivery.AcknowledgeThrough,
                        trayInstanceId: _instanceId,
                        timeout: TimeSpan.FromSeconds(3),
                        cancellationToken);
                    _cursor = Math.Max(_cursor, acknowledged.AcknowledgedSequence);
                    await _cursorAdvanced(new TrayNotificationCursor(_cursor));
                }

                if (accepted && !delivery.HasMore)
                {
                    _returning = false;
                }
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException)
            {
                _returning = true;
                if (IsConnected)
                {
                    IsConnected = false;
                    AvailabilityChanged?.Invoke(this, "Notifications are waiting for the background agent.");
                }

                try
                {
                    await Task.Delay(retry, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                retry = TimeSpan.FromSeconds(Math.Min(30, retry.TotalSeconds * 2));
            }
            catch (Exception exception) when (exception is IOException or TimeoutException or InvalidDataException or UnauthorizedAccessException)
            {
                if (IsConnected)
                {
                    IsConnected = false;
                    AvailabilityChanged?.Invoke(this, "Notifications are waiting for the background agent.");
                }

                _returning = true;

                try
                {
                    await Task.Delay(retry, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                retry = TimeSpan.FromSeconds(Math.Min(30, retry.TotalSeconds * 2));
            }
        }

        IsConnected = false;
    }

    private bool AcceptDelivery(NotificationDelivery delivery)
    {
        if (!_nativeNotificationsAvailable())
        {
            return false;
        }

        foreach (var item in delivery.Items)
        {
            // The broker keeps unresolved conflicts and failures visible even
            // when routine shared-change notifications are disabled. They are
            // actionable and must continue to be surfaced to the owner.
            if (!_enabled && !item.IsUnresolved)
            {
                continue;
            }

            if (!_showNotification(item))
            {
                return false;
            }
        }

        return true;
    }

    private static string RequireInstanceId(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64)
        {
            throw new ArgumentException("Tray instance ID is invalid.", nameof(value));
        }

        return value;
    }
}

internal sealed record TrayNotificationCursor(long Sequence);
