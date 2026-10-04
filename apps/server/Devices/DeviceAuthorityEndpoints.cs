using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.SignalR;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Realtime;
using Skillhold.Server.Auth;

namespace Skillhold.Server.Devices;

/// <summary>
/// Registers the device authority store and its two bearer schemes. The
/// coordinator must register the owner cookie scheme and owner policy in its
/// Auth composition. This method deliberately does not choose an application
/// default authentication scheme.
/// </summary>
public static class DeviceAuthorityServiceCollectionExtensions
{
    public static IServiceCollection AddDeviceAuthority(
        this IServiceCollection services,
        string connectionString,
        Action<DeviceAuthorityOptions>? configure = null)
    {
        var options = new DeviceAuthorityOptions(connectionString);
        configure?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.AddSingleton<DeviceConnectionRegistry>();
        services.AddSingleton<DeviceAuthorityService>();
        services.AddSingleton<DeviceAuthorityHubFilter>();

        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, DeviceBearerAuthenticationHandler>(
                DeviceAuthorityAuthenticationDefaults.DeviceScheme,
                static _ => { })
            .AddScheme<AuthenticationSchemeOptions, PendingPairingBearerAuthenticationHandler>(
                DeviceAuthorityAuthenticationDefaults.PendingScheme,
                static _ => { });

        services.AddSignalR()
            .AddHubOptions<DeviceAuthorityHub>(hubOptions => hubOptions.AddFilter<DeviceAuthorityHubFilter>());
        return services;
    }
}

public static class DeviceAuthorityEndpointRouteBuilderExtensions
{
    public static IEndpointRouteBuilder MapDeviceAuthorityEndpoints(
        this IEndpointRouteBuilder endpoints,
        DeviceAuthorityRouteOptions? routeOptions = null)
    {
        var configured = endpoints.ServiceProvider.GetRequiredService<DeviceAuthorityOptions>();
        routeOptions ??= new DeviceAuthorityRouteOptions
        {
            OwnerPolicyName = configured.OwnerPolicyName,
            HubPath = configured.HubPath,
        };

        DeviceAuthorityHubRoutes.ValidateDevicePath(routeOptions.HubPath);

        var pendingAuthorization = new AuthorizeAttribute
        {
            AuthenticationSchemes = DeviceAuthorityAuthenticationDefaults.PendingScheme,
        };
        var deviceAuthorization = new AuthorizeAttribute
        {
            AuthenticationSchemes = DeviceAuthorityAuthenticationDefaults.DeviceScheme,
        };

        var publicPairings = endpoints.MapGroup("/api/pairings");
        publicPairings.MapPost("", BeginPairingAsync)
            .AllowAnonymous()
            .WithName("BeginPairing")
            .Produces<BeginPairingResponse>();

        var pendingPairings = endpoints.MapGroup("/api/pairings")
            .RequireAuthorization(pendingAuthorization)
            .AddEndpointFilter<DeviceProtocolEndpointFilter>();
        pendingPairings.MapGet("/{pairingId:guid}/status", GetPairingStatusAsync)
            .WithName("GetPairingStatus")
            .Produces<PairingStatusResponse>();
        pendingPairings.MapPost("/{pairingId:guid}/claim", ClaimPairingAsync)
            .WithName("ClaimPairing")
            .Produces<ClaimPairingResponse>();

        var owner = endpoints.MapGroup("/api")
            .RequireAuthorization(routeOptions.OwnerPolicyName);
        owner.MapPost("/pairings/{pairingId:guid}/approve", ApprovePairingAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("ApprovePairing")
            .Produces(StatusCodes.Status204NoContent);
        owner.MapPost("/pairings/{pairingId:guid}/reject", RejectPairingAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("RejectPairing")
            .Produces(StatusCodes.Status204NoContent);
        owner.MapGet("/devices", ListDevicesAsync)
            .WithName("ListDevices")
            .Produces<DeviceListResponse>();
        owner.MapGet("/devices/{deviceId:guid}", GetDeviceAsync)
            .WithName("GetDevice")
            .Produces<DeviceSummaryResponse>();
        owner.MapPost("/devices/{deviceId:guid}/revoke", RevokeDeviceAsync)
            .WithMetadata(new RequiresBrowserCsrfMetadataAttribute())
            .WithName("RevokeDevice")
            .Produces(StatusCodes.Status204NoContent);
        owner.MapGet("/audit", GetAuditEventsAsync)
            .WithName("ListAuditEvents")
            .Produces<AuditEventListResponse>();

        var device = endpoints.MapGroup("/api/devices/me")
            .RequireAuthorization(deviceAuthorization)
            .AddEndpointFilter<DeviceProtocolEndpointFilter>();
        device.MapGet("", GetCurrentDeviceAsync)
            .WithName("GetCurrentDevice")
            .Produces<DeviceSummaryResponse>();
        device.MapPost("/heartbeat", HeartbeatAsync)
            .WithName("RecordHeartbeat")
            .Produces<HeartbeatResponse>();
        device.MapPost("/credential/rotate", RotateCredentialAsync)
            .WithName("RotateDeviceCredential")
            .Produces<RotateCredentialResponse>();

        endpoints.MapHub<DeviceAuthorityHub>(routeOptions.HubPath)
            .RequireAuthorization(deviceAuthorization);
        endpoints.MapHub<DeviceAuthorityHub>(DeviceAuthorityHubRoutes.OwnerPath)
            .RequireAuthorization(routeOptions.OwnerPolicyName);
        return endpoints;
    }

    private static async Task<IResult> BeginPairingAsync(
        BeginPairingRequest? request,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid_request", "A pairing request is required.");
        }

        try
        {
            return Results.Ok(await authority.BeginPairingAsync(request, cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> GetPairingStatusAsync(
        Guid pairingId,
        HttpContext httpContext,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        if (!DeviceAuthorityClaims.TryReadPending(httpContext.User, out var authenticatedPairingId, out _) ||
            authenticatedPairingId != pairingId)
        {
            return Problem(StatusCodes.Status403Forbidden, "pairing_scope", "The pending credential is not valid for this pairing.");
        }

        try
        {
            return Results.Ok(await authority.GetPairingStatusAsync(pairingId, cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> ClaimPairingAsync(
        Guid pairingId,
        HttpContext httpContext,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        if (!DeviceAuthorityClaims.TryReadPending(httpContext.User, out var authenticatedPairingId, out _) ||
            authenticatedPairingId != pairingId ||
            httpContext.Items[DeviceAuthorityAuthenticationDefaults.PendingSecretHashItem] is not byte[] pendingSecretHash)
        {
            return Problem(StatusCodes.Status403Forbidden, "pairing_scope", "The pending credential is not valid for this pairing.");
        }

        try
        {
            return Results.Ok(await authority.ClaimPairingAsync(pairingId, pendingSecretHash, cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static Task<IResult> ApprovePairingAsync(
        Guid pairingId,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        return DecidePairingAsync(pairingId, true, authority, cancellationToken);
    }

    private static Task<IResult> RejectPairingAsync(
        Guid pairingId,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        return DecidePairingAsync(pairingId, false, authority, cancellationToken);
    }

    private static async Task<IResult> DecidePairingAsync(
        Guid pairingId,
        bool approve,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        var outcome = await authority.DecidePairingAsync(pairingId, approve, cancellationToken);
        return outcome switch
        {
            PairingDecisionOutcome.Approved or PairingDecisionOutcome.Rejected => Results.NoContent(),
            PairingDecisionOutcome.NotFound => Problem(StatusCodes.Status404NotFound, "pairing_not_found", "The pairing request was not found."),
            PairingDecisionOutcome.Expired => Problem(StatusCodes.Status409Conflict, "pairing_expired", "The pairing request has expired."),
            _ => Problem(StatusCodes.Status409Conflict, "pairing_already_decided", "The pairing request has already been decided."),
        };
    }

    private static async Task<IResult> ListDevicesAsync(
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await authority.ListDevicesAsync(cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> GetDeviceAsync(
        Guid deviceId,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await authority.GetDeviceAsync(deviceId, cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> RevokeDeviceAsync(
        Guid deviceId,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        try
        {
            await authority.RevokeDeviceAsync(deviceId, cancellationToken);
            return Results.NoContent();
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> GetAuditEventsAsync(
        int? limit,
        long? beforeEventId,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await authority.GetAuditEventsAsync(limit, beforeEventId, cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> GetCurrentDeviceAsync(
        HttpContext httpContext,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        if (!DeviceAuthorityClaims.TryReadDevice(httpContext.User, out var deviceId, out _, out _))
        {
            return Problem(StatusCodes.Status401Unauthorized, "device_unauthorized", "The device credential is invalid, expired, or revoked.");
        }

        try
        {
            return Results.Ok(await authority.GetDeviceAsync(deviceId, cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> HeartbeatAsync(
        HeartbeatRequest? request,
        HttpContext httpContext,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            return Problem(StatusCodes.Status400BadRequest, "invalid_request", "A heartbeat request is required.");
        }

        if (!DeviceAuthorityClaims.TryReadDevice(httpContext.User, out var deviceId, out var credentialId, out _))
        {
            return Problem(StatusCodes.Status401Unauthorized, "device_unauthorized", "The device credential is invalid, expired, or revoked.");
        }

        try
        {
            return Results.Ok(await authority.HeartbeatAsync(deviceId, credentialId, request, cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static async Task<IResult> RotateCredentialAsync(
        HttpContext httpContext,
        DeviceAuthorityService authority,
        CancellationToken cancellationToken)
    {
        if (!DeviceAuthorityClaims.TryReadDevice(httpContext.User, out var deviceId, out var credentialId, out _))
        {
            return Problem(StatusCodes.Status401Unauthorized, "device_unauthorized", "The device credential is invalid, expired, or revoked.");
        }

        try
        {
            return Results.Ok(await authority.RotateCredentialAsync(deviceId, credentialId, cancellationToken));
        }
        catch (DeviceAuthorityException exception)
        {
            return Problem(exception);
        }
    }

    private static IResult Problem(DeviceAuthorityException exception)
    {
        return Problem(exception.StatusCode, exception.Code, exception.Message);
    }

    private static IResult Problem(int statusCode, string code, string detail)
    {
        return Results.Problem(
            statusCode: statusCode,
            title: code,
            detail: detail,
            extensions: new Dictionary<string, object?> { ["code"] = code });
    }
}

internal sealed class DeviceProtocolEndpointFilter : IEndpointFilter
{
    private readonly DeviceAuthorityService _authority;
    private readonly DeviceAuthorityOptions _options;

    public DeviceProtocolEndpointFilter(DeviceAuthorityService authority, DeviceAuthorityOptions options)
    {
        _authority = authority;
        _options = options;
    }

    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var isDevice = DeviceAuthorityClaims.TryReadDevice(context.HttpContext.User, out _, out _, out var deviceProtocol);
        var isPending = DeviceAuthorityClaims.TryReadPending(context.HttpContext.User, out _, out var pendingProtocol);
        if (isDevice &&
            (!DeviceAuthorityClaims.TryReadDevice(context.HttpContext.User, out var deviceId, out var credentialId, out _) ||
             !await _authority.IsCredentialActiveAsync(deviceId, credentialId, context.HttpContext.RequestAborted)))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: "device_unauthorized",
                detail: "The device credential is invalid, expired, or revoked.",
                extensions: new Dictionary<string, object?> { ["code"] = "device_unauthorized" });
        }

        var negotiatedProtocol = isDevice ? deviceProtocol : pendingProtocol;
        if ((!isDevice && !isPending) ||
            !int.TryParse(
                context.HttpContext.Request.Headers[DeviceAuthorityAuthenticationDefaults.ProtocolHeader].ToString(),
                out var requestProtocol) ||
            requestProtocol != negotiatedProtocol ||
            !DeviceProtocolNegotiator.IsSupported(requestProtocol, _options))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status426UpgradeRequired,
                title: "protocol_incompatible",
                detail: "Send the negotiated protocol in X-Skillhold-Protocol.",
                extensions: new Dictionary<string, object?> { ["code"] = "protocol_incompatible" });
        }

        return await next(context);
    }
}
