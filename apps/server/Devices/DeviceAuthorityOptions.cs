using System.Security.Claims;

namespace Skillhold.Server.Devices;

/// <summary>
/// Configuration for the device authority store. The coordinator should use
/// the same SQLite connection string that it passes to DatabaseMigrator.
/// </summary>
public sealed class DeviceAuthorityOptions
{
    public DeviceAuthorityOptions(string connectionString)
    {
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    public TimeSpan PendingPairingLifetime { get; set; } = TimeSpan.FromMinutes(10);

    public TimeSpan DeviceCredentialLifetime { get; set; } = TimeSpan.FromDays(30);

    public int AuditRetentionLimit { get; set; } = 1_000;

    public int MaxAuditPageSize { get; set; } = 100;

    public int MaxDeviceListSize { get; set; } = 200;

    public int MaxPendingPairings { get; set; } = 100;

    public int ProtocolMinimum { get; set; } = 1;

    public int ProtocolMaximum { get; set; } = 1;

    public int ProtocolPreferred { get; set; } = 1;

    public string OwnerPolicyName { get; set; } = "Owner";

    public string HubPath { get; set; } = "/hubs/device-authority";

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString))
        {
            throw new ArgumentException("A SQLite connection string is required.", nameof(ConnectionString));
        }

        if (PendingPairingLifetime <= TimeSpan.Zero || PendingPairingLifetime > TimeSpan.FromHours(24))
        {
            throw new ArgumentOutOfRangeException(nameof(PendingPairingLifetime));
        }

        if (DeviceCredentialLifetime <= TimeSpan.Zero || DeviceCredentialLifetime > TimeSpan.FromDays(365))
        {
            throw new ArgumentOutOfRangeException(nameof(DeviceCredentialLifetime));
        }

        if (AuditRetentionLimit is < 1 or > 100_000)
        {
            throw new ArgumentOutOfRangeException(nameof(AuditRetentionLimit));
        }

        if (MaxAuditPageSize is < 1 or > 1_000)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxAuditPageSize));
        }

        if (MaxDeviceListSize is < 1 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxDeviceListSize));
        }

        if (MaxPendingPairings is < 1 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxPendingPairings));
        }

        if (ProtocolMinimum < 1 || ProtocolMaximum < ProtocolMinimum || ProtocolPreferred < ProtocolMinimum ||
            ProtocolPreferred > ProtocolMaximum)
        {
            throw new ArgumentException("The server protocol range is invalid.", nameof(ProtocolMinimum));
        }

        if (string.IsNullOrWhiteSpace(OwnerPolicyName))
        {
            throw new ArgumentException("An owner authorization policy name is required.", nameof(OwnerPolicyName));
        }

        DeviceAuthorityHubRoutes.ValidateDevicePath(HubPath);
    }
}

public static class DeviceAuthorityAuthenticationDefaults
{
    public const string DeviceScheme = "SkillholdDeviceBearer";

    public const string PendingScheme = "SkillholdPendingBearer";

    public const string DeviceIdClaim = "skillhold.device_id";

    public const string CredentialIdClaim = "skillhold.credential_id";

    public const string PairingIdClaim = "skillhold.pairing_id";

    public const string ProtocolClaim = "skillhold.protocol";

    public const string KindClaim = "skillhold.authority_kind";

    public const string PendingSecretHashItem = "skillhold.pending_secret_hash";

    public const string DeviceKind = "device";

    public const string PendingKind = "pending-pairing";

    public const string ProtocolHeader = "X-Skillhold-Protocol";
}

/// <summary>
/// This metadata marks a browser-owner mutation. The Auth layer must require
/// a valid owner session and compare the request's CSRF header with that
/// session before invoking the endpoint. Device bearer routes never use this
/// metadata and are not browser-cookie endpoints.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class RequiresBrowserCsrfMetadataAttribute : Attribute
{
}

public sealed class DeviceAuthorityRouteOptions
{
    public string OwnerPolicyName { get; init; } = "Owner";

    public string HubPath { get; init; } = "/hubs/device-authority";
}

internal static class DeviceAuthorityHubRoutes
{
    internal const string OwnerPath = "/hubs/dashboard";

    internal static bool IsOwnerPath(string path) =>
        string.Equals(path.TrimEnd('/'), OwnerPath, StringComparison.OrdinalIgnoreCase);

    internal static void ValidateDevicePath(string hubPath)
    {
        if (string.IsNullOrWhiteSpace(hubPath) || hubPath[0] != '/')
        {
            throw new ArgumentException("The SignalR hub path must be an absolute application path.", nameof(hubPath));
        }

        if (IsOwnerPath(hubPath))
        {
            throw new ArgumentException("The SignalR hub path /hubs/dashboard is reserved for owner sessions.", nameof(hubPath));
        }
    }
}

internal sealed record AuthenticatedDevice(Guid DeviceId, Guid CredentialId, int NegotiatedProtocol);

internal sealed record AuthenticatedPendingPairing(Guid PairingId, int NegotiatedProtocol, byte[] SecretHash);

internal sealed record DeviceConnection(Guid DeviceId, Guid CredentialId, string ConnectionId);

public enum PairingDecisionOutcome
{
    Approved,
    Rejected,
    NotFound,
    AlreadyDecided,
    Expired,
}

public class DeviceAuthorityException : Exception
{
    public DeviceAuthorityException(int statusCode, string code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    public string Code { get; }
}

public sealed class ProtocolNegotiationException : DeviceAuthorityException
{
    public ProtocolNegotiationException(string message = "The client and server have no compatible protocol version.")
        : base(StatusCodes.Status426UpgradeRequired, "protocol_incompatible", message)
    {
    }
}

internal static class DeviceAuthorityClaims
{
    public static bool TryReadDevice(ClaimsPrincipal? principal, out Guid deviceId, out Guid credentialId, out int protocol)
    {
        deviceId = Guid.Empty;
        credentialId = Guid.Empty;
        protocol = 0;

        if (principal?.Identity?.IsAuthenticated != true ||
            !string.Equals(principal.FindFirstValue(DeviceAuthorityAuthenticationDefaults.KindClaim), DeviceAuthorityAuthenticationDefaults.DeviceKind, StringComparison.Ordinal) ||
            !Guid.TryParse(principal.FindFirstValue(DeviceAuthorityAuthenticationDefaults.DeviceIdClaim), out deviceId) ||
            !Guid.TryParse(principal.FindFirstValue(DeviceAuthorityAuthenticationDefaults.CredentialIdClaim), out credentialId) ||
            !int.TryParse(principal.FindFirstValue(DeviceAuthorityAuthenticationDefaults.ProtocolClaim), out protocol))
        {
            deviceId = Guid.Empty;
            credentialId = Guid.Empty;
            protocol = 0;
            return false;
        }

        return true;
    }

    public static bool TryReadPending(ClaimsPrincipal? principal, out Guid pairingId, out int protocol)
    {
        pairingId = Guid.Empty;
        protocol = 0;

        if (principal?.Identity?.IsAuthenticated != true ||
            !string.Equals(principal.FindFirstValue(DeviceAuthorityAuthenticationDefaults.KindClaim), DeviceAuthorityAuthenticationDefaults.PendingKind, StringComparison.Ordinal) ||
            !Guid.TryParse(principal.FindFirstValue(DeviceAuthorityAuthenticationDefaults.PairingIdClaim), out pairingId) ||
            !int.TryParse(principal.FindFirstValue(DeviceAuthorityAuthenticationDefaults.ProtocolClaim), out protocol))
        {
            pairingId = Guid.Empty;
            protocol = 0;
            return false;
        }

        return true;
    }
}
