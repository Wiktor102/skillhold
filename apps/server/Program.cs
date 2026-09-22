using System.Net;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using SkillSync.Contracts.Transport;
using SkillSync.Server.Auth;
using SkillSync.Server.Devices;
using SkillSync.Server.Persistence;

namespace SkillSync.Server;

public partial class Program
{
    private static readonly Action<ILogger, string, Exception?> LogServerStarting =
        LoggerMessage.Define<string>(
            LogLevel.Information,
            new EventId(1, "ServerStarting"),
            "{ServerName} starting.");

    public static async Task Main(string[] args)
    {
        if (args.Any(static argument => string.Equals(argument, "--version", StringComparison.Ordinal)))
        {
            Console.WriteLine(ServerVersion.DisplayName);
            return;
        }

        var builder = WebApplication.CreateBuilder(args);
        var authority = builder.Configuration.GetSection("Authority").Get<AuthorityServerSettings>() ?? new();
        authority.Validate(builder.Environment);

        var databasePath = Path.IsPathRooted(authority.DatabasePath)
            ? authority.DatabasePath
            : Path.Combine(builder.Environment.ContentRootPath, authority.DatabasePath);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(databasePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true,
        }.ToString();
        var migrationDirectory = Path.Combine(AppContext.BaseDirectory, "Persistence", "Migrations");

        builder.Services.AddOpenApi("v1");
        builder.Services.AddSingleton(sp => new DatabaseMigrator(
            connectionString,
            migrationDirectory,
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<DatabaseMigrator>>()));
        builder.Services.AddHostedService<DatabaseMigrationHostedService>();
        builder.Services.AddSkillSyncAuth(
            connectionString,
            options =>
            {
                options.BootstrapSecret = authority.BootstrapSecret;
                options.AllowInsecureCookies = authority.AllowInsecureCookies;
                options.SessionLifetime = TimeSpan.FromHours(authority.SessionHours);
                options.AuditRetentionLimit = authority.AuditEventLimit;
            });
        builder.Services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = OwnerSessionAuthenticationDefaults.Scheme;
                options.DefaultChallengeScheme = OwnerSessionAuthenticationDefaults.Scheme;
            })
            .AddScheme<AuthenticationSchemeOptions, OwnerSessionAuthenticationHandler>(
                OwnerSessionAuthenticationDefaults.Scheme,
                static _ => { });
        builder.Services.AddAuthorization(options =>
            options.AddPolicy(
                OwnerSessionAuthenticationDefaults.Policy,
                policy => policy
                    .AddAuthenticationSchemes(OwnerSessionAuthenticationDefaults.Scheme)
                    .RequireAuthenticatedUser()));
        builder.Services.AddDeviceAuthority(
            connectionString,
            options =>
            {
                options.PendingPairingLifetime = TimeSpan.FromMinutes(authority.PairingMinutes);
                options.DeviceCredentialLifetime = TimeSpan.FromDays(authority.DeviceCredentialDays);
                options.AuditRetentionLimit = authority.AuditEventLimit;
                options.OwnerPolicyName = OwnerSessionAuthenticationDefaults.Policy;
                options.HubPath = authority.HubPath;
            });

        var useForwardedHeaders = ConfigureForwardedHeaders(builder.Services, authority.KnownProxies);
        var app = builder.Build();

        if (useForwardedHeaders)
        {
            app.UseForwardedHeaders();
        }

        if (!app.Environment.IsDevelopment())
        {
            app.Use(static async (context, next) =>
            {
                if (!context.Request.IsHttps)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "https_required" });
                    return;
                }

                await next(context);
            });
        }

        app.Use(static (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/api") &&
                !context.Request.Path.StartsWithSegments("/api/bootstrap"))
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.Pragma = "no-cache";
            }

            return next(context);
        });
        app.UseAuthentication();
        app.UseMiddleware<OwnerCsrfMiddleware>();
        app.UseAuthorization();

        app.MapOpenApi().AllowAnonymous();
        app.MapGet("/api/bootstrap", static () =>
                TypedResults.Ok(BootstrapResponseFactory.Create()))
            .AllowAnonymous()
            .WithName("GetBootstrap")
            .WithSummary("Returns the server version and supported protocol range.")
            .Produces<BootstrapResponse>(StatusCodes.Status200OK);
        app.MapSkillSyncAuth();
        app.MapDeviceAuthorityEndpoints(new DeviceAuthorityRouteOptions
        {
            OwnerPolicyName = OwnerSessionAuthenticationDefaults.Policy,
            HubPath = authority.HubPath,
        });

        LogServerStarting(app.Logger, ServerVersion.DisplayName, null);
        await app.RunAsync();
    }

    private static bool ConfigureForwardedHeaders(
        IServiceCollection services,
        List<string> knownProxyAddresses)
    {
        if (knownProxyAddresses.Count == 0)
        {
            return false;
        }

        var proxies = knownProxyAddresses.Select(address =>
            IPAddress.TryParse(address, out var parsed)
                ? parsed
                : throw new InvalidOperationException($"Authority:KnownProxies contains invalid address '{address}'."))
            .ToArray();
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            foreach (var proxy in proxies)
            {
                options.KnownProxies.Add(proxy);
            }
        });
        return true;
    }
}

public sealed class AuthorityServerSettings
{
    public string DatabasePath { get; init; } = "data/authority.sqlite3";

    public string? BootstrapSecret { get; init; }

    public bool AllowInsecureCookies { get; init; }

    public double SessionHours { get; init; } = 8;

    public double PairingMinutes { get; init; } = 10;

    public double DeviceCredentialDays { get; init; } = 90;

    public int AuditEventLimit { get; init; } = 1_000;

    public string HubPath { get; init; } = "/hubs/device-events";

    public List<string> KnownProxies { get; init; } = [];

    public void Validate(IHostEnvironment environment)
    {
        if (string.IsNullOrWhiteSpace(DatabasePath))
        {
            throw new InvalidOperationException("Authority:DatabasePath is required.");
        }

        if (AllowInsecureCookies && !environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                "Authority:AllowInsecureCookies can be enabled only in the Development environment.");
        }

        if (!string.IsNullOrWhiteSpace(BootstrapSecret) &&
            Encoding.UTF8.GetByteCount(BootstrapSecret) < 32)
        {
            throw new InvalidOperationException(
                "Authority:BootstrapSecret must contain at least 32 UTF-8 bytes when configured.");
        }

        if (SessionHours <= 0 || PairingMinutes <= 0 || DeviceCredentialDays <= 0)
        {
            throw new InvalidOperationException("Authority credential lifetimes must be positive.");
        }

        if (AuditEventLimit is < 1 or > 100_000)
        {
            throw new InvalidOperationException("Authority:AuditEventLimit must be between 1 and 100000.");
        }

        if (string.IsNullOrWhiteSpace(HubPath) || HubPath[0] != '/')
        {
            throw new InvalidOperationException("Authority:HubPath must be an absolute application path.");
        }
    }
}

public static class ServerVersion
{
    public const string Value = "0.1.0";
    public const string DisplayName = $"SkillSync Server {Value}";
}

public static class BootstrapResponseFactory
{
    private static readonly string[] Capabilities =
    [
        "bootstrap",
        "openapi",
        "owner-auth",
        "device-pairing",
        "device-heartbeat",
        "device-authority-events",
    ];

    public const int ProtocolMinimum = 1;
    public const int ProtocolMaximum = 1;
    public const int ProtocolPreferred = 1;

    public static BootstrapResponse Create() => new(
        ServerVersion.Value,
        new ProtocolRange(ProtocolMinimum, ProtocolMaximum, ProtocolPreferred),
        Capabilities);
}
