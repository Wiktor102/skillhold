using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Skillhold.Contracts.Transport;

namespace Skillhold.Server.Auth;

public static class AuthEndpointRouteBuilderExtensions
{
    public static IEndpointRouteBuilder MapSkillholdAuth(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var auth = endpoints.MapGroup("/api/auth");
        auth.MapGet("/setup", GetSetupStatusAsync)
            .WithName("GetSetupStatus")
            .Produces<SetupStatusResponse>();
        auth.MapPost("/setup", SetupAsync)
            .WithName("SetupOwner")
            .Accepts<SetupRequest>("application/json")
            .Produces<SessionResponse>();
        auth.MapPost("/login", LoginAsync)
            .WithName("LoginOwner")
            .Accepts<LoginRequest>("application/json")
            .Produces<SessionResponse>();
        auth.MapGet("/session", GetSessionAsync)
            .WithName("GetSession")
            .Produces<SessionResponse>();
        auth.MapPost("/logout", LogoutAsync)
            .WithName("LogoutOwner")
            .Produces(StatusCodes.Status204NoContent);

        // Keep the short setup paths used by the first-run web shell. The
        // auth-prefixed paths remain available for clients that group auth
        // operations under one route prefix.
        endpoints.MapGet("/api/setup/status", GetSetupStatusAsync)
            .WithName("GetSetupStatusAlias")
            .Produces<SetupStatusResponse>();
        endpoints.MapPost("/api/setup", SetupAsync)
            .WithName("SetupOwnerAlias")
            .Accepts<SetupRequest>("application/json")
            .Produces<SessionResponse>();
        return endpoints;
    }

    private static async Task<IResult> GetSetupStatusAsync(
        AuthService service,
        CancellationToken cancellationToken)
    {
        return Results.Ok(new SetupStatusResponse(await service.IsConfiguredAsync(cancellationToken)));
    }

    private static async Task<IResult> SetupAsync(
        HttpContext httpContext,
        AuthService service,
        AuthOptions options,
        CancellationToken cancellationToken)
    {
        var request = await ReadJsonAsync<SetupRequest>(httpContext, cancellationToken);
        if (request is null)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request");
        }

        // Requiring a non-simple header as well as the body field prevents a
        // generic first-visitor form from claiming an unconfigured server.
        var headerSecret = httpContext.Request.Headers[AuthSecurityConstants.BootstrapHeaderName].ToString();
        var result = await service.SetupAsync(request, headerSecret, cancellationToken);
        if (result.Status != AuthOperationStatus.Success || result.Session is null)
        {
            return result.Status switch
            {
                AuthOperationStatus.AlreadyConfigured => Error(StatusCodes.Status409Conflict, "already_configured"),
                AuthOperationStatus.InvalidBootstrapSecret => Error(StatusCodes.Status401Unauthorized, "setup_not_authorized"),
                AuthOperationStatus.InvalidPassword => Error(StatusCodes.Status400BadRequest, "invalid_password"),
                _ => Error(StatusCodes.Status400BadRequest, "setup_failed"),
            };
        }

        AppendSessionCookie(httpContext, result.Session, options);
        return Results.Ok(new SessionResponse(true, result.Session.ExpiresAt, result.Session.CsrfToken));
    }

    private static async Task<IResult> LoginAsync(
        HttpContext httpContext,
        AuthService service,
        AuthOptions options,
        CancellationToken cancellationToken)
    {
        var request = await ReadJsonAsync<LoginRequest>(httpContext, cancellationToken);
        if (request is null)
        {
            return Error(StatusCodes.Status400BadRequest, "invalid_request");
        }

        var remoteAddress = httpContext.Connection.RemoteIpAddress?.ToString();
        var throttleKey = $"login:{remoteAddress ?? "unknown"}";
        var result = await service.LoginAsync(request, throttleKey, cancellationToken);
        if (result.Status == AuthOperationStatus.Success && result.Session is not null)
        {
            AppendSessionCookie(httpContext, result.Session, options);
            return Results.Ok(new SessionResponse(true, result.Session.ExpiresAt, result.Session.CsrfToken));
        }

        if (result.Status == AuthOperationStatus.Throttled)
        {
            if (result.RetryAfter is { } retryAfter)
            {
                var seconds = Math.Max(1, (int)Math.Ceiling((retryAfter - DateTimeOffset.UtcNow).TotalSeconds));
                httpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return Error(StatusCodes.Status429TooManyRequests, "temporarily_blocked");
        }

        return Error(StatusCodes.Status401Unauthorized, "invalid_credentials");
    }

    private static async Task<IResult> GetSessionAsync(
        HttpContext httpContext,
        AuthService service,
        AuthOptions options,
        CancellationToken cancellationToken)
    {
        var sessionToken = ReadSessionCookie(httpContext, options);
        var session = await service.AuthenticateSessionAsync(sessionToken, cancellationToken);
        if (session is null)
        {
            return Results.Ok(new SessionResponse(false, null, null));
        }

        var csrf = await service.GetSessionCsrfAsync(session, sessionToken!, cancellationToken);
        return csrf.Status == AuthOperationStatus.Success
            ? Results.Ok(new SessionResponse(true, session.ExpiresAt, csrf.CsrfToken))
            : Results.Ok(new SessionResponse(false, null, null));
    }

    private static async Task<IResult> LogoutAsync(
        HttpContext httpContext,
        AuthService service,
        AuthOptions options,
        CancellationToken cancellationToken)
    {
        var session = await service.AuthenticateSessionAsync(ReadSessionCookie(httpContext, options), cancellationToken);
        if (session is null)
        {
            DeleteSessionCookie(httpContext, options);
            return Results.NoContent();
        }

        var csrf = httpContext.Request.Headers[AuthSecurityConstants.CsrfHeaderName].ToString();
        var result = await service.LogoutAsync(session, csrf, cancellationToken);
        if (result == AuthOperationStatus.InvalidCsrf)
        {
            return Error(StatusCodes.Status403Forbidden, "csrf_required");
        }

        DeleteSessionCookie(httpContext, options);
        return Results.NoContent();
    }

    private static string? ReadSessionCookie(HttpContext httpContext, AuthOptions options)
    {
        foreach (var cookieName in AuthSecurityConstants.GetSessionCookieNames(options.AllowInsecureCookies))
        {
            if (httpContext.Request.Cookies.TryGetValue(cookieName, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static void AppendSessionCookie(HttpContext httpContext, SessionTicket session, AuthOptions options) =>
        httpContext.Response.Cookies.Append(
            AuthSecurityConstants.GetSessionCookieName(options.AllowInsecureCookies),
            session.Token,
            AuthSecurityConstants.CreateSessionCookie(session.ExpiresAt, options.AllowInsecureCookies));

    private static void DeleteSessionCookie(HttpContext httpContext, AuthOptions options)
    {
        foreach (var cookieName in AuthSecurityConstants.GetSessionCookieNames(options.AllowInsecureCookies))
        {
            httpContext.Response.Cookies.Append(
                cookieName,
                string.Empty,
                AuthSecurityConstants.CreateExpiredSessionCookie(options.AllowInsecureCookies));
        }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpContext httpContext, CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            return await httpContext.Request.ReadFromJsonAsync<T>(cancellationToken: cancellationToken);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static IResult Error(int statusCode, string code) =>
        Results.Json(new { error = code }, statusCode: statusCode);
}
