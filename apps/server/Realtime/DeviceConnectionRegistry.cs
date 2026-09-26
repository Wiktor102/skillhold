using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Skillhold.Contracts.Events;

namespace Skillhold.Server.Realtime;

/// <summary>
/// Keeps only in-process callbacks for active SignalR connections. The
/// database remains the authority. This registry exists so a credential
/// revoke or rotation can close already-open sockets immediately.
/// </summary>
public sealed class DeviceConnectionRegistry
{
    private static readonly Action<ILogger, Exception?> LogCloseFailure = LoggerMessage.Define(
        LogLevel.Warning,
        new EventId(1, "DeviceConnectionCloseFailure"),
        "Failed to close a revoked device connection.");

    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<string, ConnectionEntry>> _connections = new();
    private readonly ILogger<DeviceConnectionRegistry> _logger;

    public DeviceConnectionRegistry(ILogger<DeviceConnectionRegistry> logger)
    {
        _logger = logger;
    }

    public void Register(Guid deviceId, string connectionId, Func<DeviceAuthorityEvent?, ValueTask> close)
    {
        ArgumentException.ThrowIfNullOrEmpty(connectionId);
        ArgumentNullException.ThrowIfNull(close);

        var byConnection = _connections.GetOrAdd(
            deviceId,
            static _ => new ConcurrentDictionary<string, ConnectionEntry>(StringComparer.Ordinal));
        byConnection[connectionId] = new ConnectionEntry(close);
    }

    public void Unregister(Guid deviceId, string connectionId)
    {
        if (!_connections.TryGetValue(deviceId, out var byConnection))
        {
            return;
        }

        byConnection.TryRemove(connectionId, out _);
        if (byConnection.IsEmpty)
        {
            _connections.TryRemove(new KeyValuePair<Guid, ConcurrentDictionary<string, ConnectionEntry>>(deviceId, byConnection));
        }
    }

    public async Task CloseDeviceConnectionsAsync(
        Guid deviceId,
        DeviceAuthorityEvent? authorityEvent,
        CancellationToken cancellationToken = default)
    {
        if (!_connections.TryGetValue(deviceId, out var byConnection))
        {
            return;
        }

        var entries = byConnection.ToArray();
        foreach (var (connectionId, entry) in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await entry.Close(authorityEvent);
            }
            catch (Exception exception)
            {
                LogCloseFailure(_logger, exception);
            }
            finally
            {
                byConnection.TryRemove(connectionId, out _);
            }
        }

        if (byConnection.IsEmpty)
        {
            _connections.TryRemove(new KeyValuePair<Guid, ConcurrentDictionary<string, ConnectionEntry>>(deviceId, byConnection));
        }
    }

    public int Count(Guid deviceId)
    {
        return _connections.TryGetValue(deviceId, out var byConnection) ? byConnection.Count : 0;
    }

    private sealed record ConnectionEntry(Func<DeviceAuthorityEvent?, ValueTask> Close);
}
