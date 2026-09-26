using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Skillhold.Server.Devices;

namespace Skillhold.Server.Auth;

public static class OwnerSessionAuthenticationDefaults
{
    public const string Scheme = "SkillholdOwnerSession";
    public const string Policy = "Owner";
    public const string SessionItem = "skillhold.owner_session";
}
public sealed class OwnerSessionAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private static readonly Action<ILogger, Exception?> LogValidationFailure = LoggerMessage.Define(
        LogLevel.Error,
        new EventId(20, "OwnerSessionValidationFailure"),
        "Owner session validation failed.");

    private readonly AuthService authService;
    private readonly AuthOptions authOptions;

#pragma warning disable CS0618
    public OwnerSessionAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        ISystemClock clock,
        AuthService authService,
        AuthOptions authOptions)
        : base(options, logger, encoder, clock)
#pragma warning restore CS0618
    {
        this.authService = authService;
        this.authOptions = authOptions;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? token = null;
        foreach (var cookieName in AuthSecurityConstants.GetSessionCookieNames(authOptions.AllowInsecureCookies))
        {
            if (Request.Cookies.TryGetValue(cookieName, out token))
            {
                break;
            }
        }

        if (token is null)
        {
            return AuthenticateResult.NoResult();
        }

        try
        {
            var session = await authService.AuthenticateSessionAsync(token, Context.RequestAborted);
            if (session is null)
            {
                return AuthenticateResult.Fail("The owner session is invalid or expired.");
            }

            Context.Items[OwnerSessionAuthenticationDefaults.SessionItem] = session;
            var identity = new ClaimsIdentity(Scheme.Name);
            identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, "owner"));
            identity.AddClaim(new Claim(ClaimTypes.Name, "owner"));
            return AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
        }
        catch (OperationCanceledException) when (Context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogValidationFailure(Logger, exception);
            return AuthenticateResult.Fail("Owner authentication is unavailable.");
        }
    }
}

public sealed class OwnerCsrfMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, AuthService authService)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<RequiresBrowserCsrfMetadataAttribute>() is not null)
        {
            if (context.Items[OwnerSessionAuthenticationDefaults.SessionItem] is not SessionContext session)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            var csrfToken = context.Request.Headers[AuthSecurityConstants.CsrfHeaderName].ToString();
            if (!await authService.ValidateCsrfAsync(session, csrfToken, context.RequestAborted))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(
                    new { error = "csrf_required" },
                    context.RequestAborted);
                return;
            }
        }

        await next(context);
    }
}
