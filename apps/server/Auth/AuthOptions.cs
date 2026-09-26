using Microsoft.AspNetCore.Http;

namespace Skillhold.Server.Auth;

/// <summary>
/// Settings used by the authentication and device-authority services.
/// The database connection string is supplied to the registration extension;
/// this type only holds values that affect authentication behaviour.
/// </summary>
public sealed class AuthOptions
{
    public string? BootstrapSecret { get; set; }

    // Keep false in production. Local HTTP development can opt in explicitly,
    // and uses a cookie name without the __Host- prefix.
    public bool AllowInsecureCookies { get; set; }

    public TimeSpan SessionLifetime { get; set; } = TimeSpan.FromHours(8);

    public TimeSpan LoginThrottleWindow { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan LoginThrottleBlock { get; set; } = TimeSpan.FromMinutes(5);

    public int LoginThrottleFailureLimit { get; set; } = 5;

    public int AuditRetentionLimit { get; set; } = 5_000;

    public int PasswordIterations { get; set; } = 600_000;

    public int MinimumPasswordLength { get; set; } = 12;

    public int MaximumPasswordLength { get; set; } = 1_024;

    public void Validate()
    {
        if (SessionLifetime <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("The session lifetime must be positive.");
        }

        if (LoginThrottleWindow <= TimeSpan.Zero || LoginThrottleBlock <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("Login throttle durations must be positive.");
        }

        if (LoginThrottleFailureLimit < 1)
        {
            throw new InvalidOperationException("The login throttle failure limit must be positive.");
        }

        if (AuditRetentionLimit < 1)
        {
            throw new InvalidOperationException("The audit retention limit must be positive.");
        }

        if (PasswordIterations < 100_000)
        {
            throw new InvalidOperationException("The password work factor is too low.");
        }

        if (MinimumPasswordLength < 12 || MaximumPasswordLength < MinimumPasswordLength)
        {
            throw new InvalidOperationException("The password length limits are invalid.");
        }
    }
}

public static class AuthSecurityConstants
{
    // The __Host- prefix makes browsers reject a Domain attribute and requires
    // Secure plus Path=/, which prevents a sibling host from setting this cookie.
    public const string SessionCookieName = "__Host-skillhold_session";

    public const string InsecureSessionCookieName = "skillhold_session";

    // Stage 02 sessions remain readable during the identity transition. New
    // responses only issue the Skillhold cookie, and this fallback can be
    // removed once all Stage 02 sessions have expired.
    internal const string LegacySessionCookieName = "__Host-skillsync_session";

    internal const string LegacyInsecureSessionCookieName = "skillsync_session";

    public const string CsrfHeaderName = "X-CSRF-Token";

    public const string BootstrapHeaderName = "X-Skillhold-Bootstrap";

    public static string GetSessionCookieName(bool allowInsecureCookies) =>
        allowInsecureCookies ? InsecureSessionCookieName : SessionCookieName;

    public static IReadOnlyList<string> GetSessionCookieNames(bool allowInsecureCookies) =>
    [
        GetSessionCookieName(allowInsecureCookies),
        allowInsecureCookies ? LegacyInsecureSessionCookieName : LegacySessionCookieName,
    ];

    public static CookieOptions CreateSessionCookie(DateTimeOffset expiresAt, bool allowInsecureCookies = false) => new()
    {
        HttpOnly = true,
        Secure = !allowInsecureCookies,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = expiresAt,
        MaxAge = expiresAt - DateTimeOffset.UtcNow,
        IsEssential = true,
    };

    public static CookieOptions CreateExpiredSessionCookie(bool allowInsecureCookies = false) => new()
    {
        HttpOnly = true,
        Secure = !allowInsecureCookies,
        SameSite = SameSiteMode.Strict,
        Path = "/",
        Expires = DateTimeOffset.UnixEpoch,
        MaxAge = TimeSpan.Zero,
        IsEssential = true,
    };
}
