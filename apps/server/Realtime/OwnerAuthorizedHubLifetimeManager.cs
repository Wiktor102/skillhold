using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Skillhold.Server.Auth;

namespace Skillhold.Server.Realtime;

// Keep device group delivery and revocation on SignalR's normal implementation.
// Owner broadcasts instead target only exact sessions validated at delivery.
public sealed class OwnerAuthorizedHubLifetimeManager(
    ILogger<DefaultHubLifetimeManager<DeviceAuthorityHub>> logger,
    OwnerConnectionRegistry owners,
    AuthService auth) : DefaultHubLifetimeManager<DeviceAuthorityHub>(logger)
{
    private readonly ConcurrentDictionary<string, byte> ownerConnectionIds = new(StringComparer.Ordinal);

    public override async Task OnConnectedAsync(HubConnectionContext connection)
    {
        using var lease = await owners.AcquireAsync(connection.ConnectionAborted);
        if (DeviceAuthorityHub.IsOwner(connection.User)) ownerConnectionIds[connection.ConnectionId] = 0;
        await base.OnConnectedAsync(connection);
    }

    public override async Task OnDisconnectedAsync(HubConnectionContext connection)
    {
        await base.OnDisconnectedAsync(connection);
        ownerConnectionIds.TryRemove(connection.ConnectionId, out _);
    }

    public override Task SendAllAsync(string methodName, object?[] args, CancellationToken cancellationToken = default) =>
        owners.DeliverAsync(auth, id => base.SendConnectionAsync(id, methodName, args, cancellationToken), cancellationToken,
            () => base.SendAllExceptAsync(methodName, args, ownerConnectionIds.Keys.ToArray(), cancellationToken));

    public override Task SendGroupAsync(string groupName, string methodName, object?[] args,
        CancellationToken cancellationToken = default) =>
        groupName == DeviceAuthorityHub.OwnerGroup
            ? owners.DeliverAsync(auth, id => base.SendConnectionAsync(id, methodName, args, cancellationToken), cancellationToken)
            : base.SendGroupAsync(groupName, methodName, args, cancellationToken);
}
