using Microsoft.AspNetCore.SignalR;
using Skillhold.Contracts.Events;
using Skillhold.Server.Devices;
using Skillhold.Server.Auth;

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
    private readonly AuthService _auth;
    private readonly AuthOptions _authOptions;

    public DeviceAuthorityHub(
        DeviceAuthorityService authority,
        DeviceConnectionRegistry connections,
        DeviceAuthorityOptions options,
        AuthService auth,
        AuthOptions authOptions)
    {
        _authority = authority;
        _connections = connections;
        _options = options;
        _auth = auth;
        _authOptions = authOptions;
    }

    public override async Task OnConnectedAsync()
    {
        if (IsOwner(Context.User))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, OwnerGroup);
            _ = MonitorOwnerAsync(Context, _auth, _authOptions);
            await base.OnConnectedAsync();
            return;
        }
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
        if (IsOwner(Context.User))
        {
            if (!await IsOwnerSessionActiveAsync(Context, _auth, _authOptions))
            {
                Context.Abort();
                throw new HubException("The owner session has expired.");
            }
            return;
        }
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

    internal const string OwnerGroup = "dashboard-owner";

    internal static bool IsOwner(System.Security.Claims.ClaimsPrincipal? principal) =>
        principal?.Identities.Any(identity => identity.IsAuthenticated &&
            identity.AuthenticationType == OwnerSessionAuthenticationDefaults.Scheme) == true;

    internal static async Task<bool> IsOwnerSessionActiveAsync(
        HubCallerContext context, AuthService auth, AuthOptions options)
    {
        var http = context.GetHttpContext();
        if (http is null) return false;
        foreach (var name in AuthSecurityConstants.GetSessionCookieNames(options.AllowInsecureCookies))
        {
            if (http.Request.Cookies.TryGetValue(name, out var token))
                return await auth.AuthenticateSessionAsync(token, context.ConnectionAborted) is not null;
        }
        return false;
    }

    private static async Task MonitorOwnerAsync(HubCallerContext context, AuthService auth, AuthOptions options)
    {
        try
        {
            while (!context.ConnectionAborted.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), context.ConnectionAborted);
                if (!await IsOwnerSessionActiveAsync(context, auth, options))
                {
                    context.Abort();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (context.ConnectionAborted.IsCancellationRequested) { }
        catch { context.Abort(); }
    }
}

public sealed class DeviceAuthorityHubFilter : IHubFilter
{
    private readonly DeviceAuthorityService _authority;
    private readonly DeviceAuthorityOptions _options;
    private readonly AuthService _auth;
    private readonly AuthOptions _authOptions;

    public DeviceAuthorityHubFilter(DeviceAuthorityService authority, DeviceAuthorityOptions options,
        AuthService auth, AuthOptions authOptions)
    {
        _authority = authority;
        _options = options;
        _auth = auth;
        _authOptions = authOptions;
    }

    public async ValueTask<object?> InvokeMethodAsync(
        HubInvocationContext invocationContext,
        Func<HubInvocationContext, ValueTask<object?>> next)
    {
        var context = invocationContext.Context;
        if (DeviceAuthorityHub.IsOwner(context.User))
        {
            if (!await DeviceAuthorityHub.IsOwnerSessionActiveAsync(context, _auth, _authOptions))
            {
                context.Abort();
                throw new HubException("The owner session has expired.");
            }
            return await next(invocationContext);
        }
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
