namespace Skillhold.Server.Auth;

public enum AuthOperationStatus
{
    Success,
    AlreadyConfigured,
    InvalidBootstrapSecret,
    InvalidPassword,
    Throttled,
    NotAuthenticated,
    InvalidCsrf,
    NotFound,
    Expired,
    AlreadyUsed,
    Rejected,
    Revoked,
    Conflict,
    InvalidRequest,
    UnsupportedProtocol,
}

public sealed record SessionTicket(string Token, string CsrfToken, DateTimeOffset ExpiresAt);

public sealed record SessionContext(
    string SessionId,
    DateTimeOffset ExpiresAt,
    byte[] CsrfHash);

public sealed record SetupResult(
    AuthOperationStatus Status,
    SessionTicket? Session = null);

public sealed record LoginResult(
    AuthOperationStatus Status,
    SessionTicket? Session = null,
    DateTimeOffset? RetryAfter = null);

public sealed record SessionValidationResult(
    AuthOperationStatus Status,
    SessionContext? Session = null);
