using Microsoft.AspNetCore.SignalR;
using Skillhold.Contracts.Events;
using Skillhold.Server.Devices;

namespace Skillhold.Server.Realtime;

public interface IDeviceAuthorityClient
{
    Task AuthorityChanged(DeviceAuthorityEvent authorityEvent);

    Task LibraryChanged(LibrarySyncPrompt prompt);

    Task DeploymentChanged(DeploymentSyncPrompt prompt);
}

/// <summary>
/// Authenticated device connections receive authority-loss events and are
/// closed when their credential or device is revoked. Clients must reconcile
/// durable HTTP state after reconnecting. SignalR delivery is only a prompt.
/// </summary>
public sealed class DeviceAuthorityHub : Hub<IDeviceAuthorityClient>
{
    private readonly DeviceAuthorityService _authority;
    private readonly DeviceConnectionRegistry _connections;
    private readonly DeviceAuthorityOptions _options;

    public DeviceAuthorityHub(
        DeviceAuthorityService authority,
        DeviceConnectionRegistry connections,
        DeviceAuthorityOptions options)
    {
        _authority = authority;
        _connections = connections;
        _options = options;
    }

    public override async Task OnConnectedAsync()
    {
        if (!DeviceAuthorityClaims.TryReadDevice(Context.User, out var deviceId, out var credentialId, out var protocol) ||
            !IsProtocolHeaderValid(Context.GetHttpContext(), protocol, _options) ||
            !await _authority.IsCredentialActiveAsync(deviceId, credentialId, Context.ConnectionAborted))
        {
            Context.Abort();
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, GetDeviceGroup(deviceId));
        _connections.Register(deviceId, Context.ConnectionId, _ =>
        {
            Context.Abort();
            return ValueTask.CompletedTask;
        });

        // Close the race where revocation commits after the first check but
        // before this connection reaches the registry snapshot.
        if (!await _authority.IsCredentialActiveAsync(deviceId, credentialId, Context.ConnectionAborted))
        {
            _connections.Unregister(deviceId, Context.ConnectionId);
            Context.Abort();
            return;
        }

        try
        {
            await base.OnConnectedAsync();
        }
        catch
        {
            _connections.Unregister(deviceId, Context.ConnectionId);
            throw;
        }
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (DeviceAuthorityClaims.TryReadDevice(Context.User, out var deviceId, out _, out _))
        {
            _connections.Unregister(deviceId, Context.ConnectionId);
        }

        return base.OnDisconnectedAsync(exception);
    }

    public async Task Ping()
    {
        if (!DeviceAuthorityClaims.TryReadDevice(Context.User, out var deviceId, out var credentialId, out _) ||
            !await _authority.IsCredentialActiveAsync(deviceId, credentialId, Context.ConnectionAborted))
        {
            Context.Abort();
            throw new HubException("Device authorization has been revoked.");
        }
    }

    internal static bool IsProtocolHeaderValid(
        HttpContext? httpContext,
        int negotiatedProtocol,
        DeviceAuthorityOptions options)
    {
        if (httpContext is null ||
            !int.TryParse(httpContext.Request.Headers[DeviceAuthorityAuthenticationDefaults.ProtocolHeader].ToString(), out var requestProtocol))
        {
            return false;
        }

        return requestProtocol == negotiatedProtocol && DeviceProtocolNegotiator.IsSupported(requestProtocol, options);
    }

    internal static string GetDeviceGroup(Guid deviceId) => $"device-authority:{deviceId:D}";
}

public sealed class DeviceAuthorityHubFilter : IHubFilter
{
    private readonly DeviceAuthorityService _authority;
    private readonly DeviceAuthorityOptions _options;

    public DeviceAuthorityHubFilter(DeviceAuthorityService authority, DeviceAuthorityOptions options)
    {
        _authority = authority;
        _options = options;
    }

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var context = invocationContext.Context;
        if (!DeviceAuthorityClaims.TryReadDevice(context.User, out var deviceId, out var credentialId, out var protocol) ||
            !DeviceAuthorityHub.IsProtocolHeaderValid(context.GetHttpContext(), protocol, _options) ||
            !await _authority.IsCredentialActiveAsync(deviceId, credentialId, context.ConnectionAborted))
        {
            context.Abort();
            throw new HubException("Device authorization has been revoked.");
        }

        return await next(invocationContext);
    }
}
