using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace SkillSync.Server.Devices;

internal abstract class DeviceAuthorityBearerHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private static readonly Action<ILogger, Exception?> LogValidationFailure = LoggerMessage.Define(
        LogLevel.Error,
        new EventId(1, "DeviceCredentialValidationFailure"),
        "Device authority credential validation failed.");

    private readonly DeviceAuthorityService _authority;

#pragma warning disable CS0618
    protected DeviceAuthorityBearerHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        ISystemClock clock,
        DeviceAuthorityService authority)
        : base(options, logger, encoder, clock)
#pragma warning restore CS0618
    {
        _authority = authority;
    }

    protected abstract bool IsPendingScheme { get; }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var values) || values.Count != 1)
        {
            return AuthenticateResult.NoResult();
        }

        if (!AuthenticationHeaderValue.TryParse(values[0], out var authorization) ||
            !authorization.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(authorization.Parameter))
        {
            return AuthenticateResult.Fail("A bearer credential is required.");
        }

        var bearer = authorization.Parameter.Trim();
        if (bearer.Length > 512)
        {
            return AuthenticateResult.Fail("The bearer credential is invalid.");
        }

        try
        {
            if (IsPendingScheme)
            {
                var pending = await _authority.AuthenticatePendingAsync(bearer, Context.RequestAborted);
                if (pending is null)
                {
                    return AuthenticateResult.Fail("The pending pairing credential is invalid or expired.");
                }

                Context.Items[DeviceAuthorityAuthenticationDefaults.PendingSecretHashItem] = pending.SecretHash;
                var pendingIdentity = new ClaimsIdentity(Scheme.Name);
                pendingIdentity.AddClaim(new Claim(
                    DeviceAuthorityAuthenticationDefaults.PairingIdClaim,
                    pending.PairingId.ToString("D")));
                pendingIdentity.AddClaim(new Claim(
                    DeviceAuthorityAuthenticationDefaults.ProtocolClaim,
                    pending.NegotiatedProtocol.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                pendingIdentity.AddClaim(new Claim(
                    DeviceAuthorityAuthenticationDefaults.KindClaim,
                    DeviceAuthorityAuthenticationDefaults.PendingKind));
                return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(pendingIdentity), Scheme.Name));
            }

            var device = await _authority.AuthenticateDeviceCredentialAsync(bearer, Context.RequestAborted);
            if (device is null)
            {
                return AuthenticateResult.Fail("The device credential is invalid or expired.");
            }

            var deviceIdentity = new ClaimsIdentity(Scheme.Name);
            deviceIdentity.AddClaim(new Claim(
                DeviceAuthorityAuthenticationDefaults.DeviceIdClaim,
                device.DeviceId.ToString("D")));
            deviceIdentity.AddClaim(new Claim(
                DeviceAuthorityAuthenticationDefaults.CredentialIdClaim,
                device.CredentialId.ToString("D")));
            deviceIdentity.AddClaim(new Claim(
                DeviceAuthorityAuthenticationDefaults.ProtocolClaim,
                device.NegotiatedProtocol.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            deviceIdentity.AddClaim(new Claim(
                DeviceAuthorityAuthenticationDefaults.KindClaim,
                DeviceAuthorityAuthenticationDefaults.DeviceKind));
            return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(deviceIdentity), Scheme.Name));
        }
        catch (OperationCanceledException) when (Context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogValidationFailure(Logger, exception);
            return AuthenticateResult.Fail("Device authority is unavailable.");
        }
    }
}

internal sealed class DeviceBearerAuthenticationHandler : DeviceAuthorityBearerHandler
{
    public DeviceBearerAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
#pragma warning disable CS0618
        ISystemClock clock,
#pragma warning restore CS0618
        DeviceAuthorityService authority)
        : base(options, logger, encoder, clock, authority)
    {
    }

    protected override bool IsPendingScheme => false;
}

internal sealed class PendingPairingBearerAuthenticationHandler : DeviceAuthorityBearerHandler
{
    public PendingPairingBearerAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
#pragma warning disable CS0618
        ISystemClock clock,
#pragma warning restore CS0618
        DeviceAuthorityService authority)
        : base(options, logger, encoder, clock, authority)
    {
    }

    protected override bool IsPendingScheme => true;
}
