using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Auth;
using Skillhold.Server.Devices;
using Skillhold.Server.Development;
using Skillhold.Server.Library;
using Skillhold.Server.Persistence;
using Skillhold.Server.Updates;

namespace Skillhold.Server;

public partial class Program {
	private static readonly Action<ILogger, string, Exception?> LogServerStarting =
		LoggerMessage.Define<string>(
			LogLevel.Information,
			new EventId(1, "ServerStarting"),
			"{ServerName} starting.");

	public static async Task Main(string[] args) {
		if (args.Any(static argument => string.Equals(argument, "--version", StringComparison.Ordinal))) {
			Console.WriteLine(ServerVersion.DisplayName);
			return;
		}

		var builder = WebApplication.CreateBuilder(args);
		var exportOpenApi = string.Equals(Assembly.GetEntryAssembly()?.GetName().Name,
			"GetDocument.Insider", StringComparison.Ordinal) ||
			builder.Configuration.GetValue<bool>("OpenApi:ExportOnly");
		var authority = builder.Configuration.GetSection("Authority").Get<AuthorityServerSettings>() ?? new();
		authority.Validate(builder.Environment);
		var library = builder.Configuration.GetSection("Library").Get<LibraryOptions>() ?? new();
		library.Validate();
		var libraryRequestLimit = checked((library.MaximumTotalBytes * 4 / 3) + (4 * 1024 * 1024));
		builder.WebHost.ConfigureKestrel(options =>
			options.Limits.MaxRequestBodySize = Math.Max(
				options.Limits.MaxRequestBodySize ?? 0,
				libraryRequestLimit));

		var databasePath = Path.IsPathRooted(authority.DatabasePath)
			? authority.DatabasePath
			: Path.Combine(builder.Environment.ContentRootPath, authority.DatabasePath);
		var connectionString = new SqliteConnectionStringBuilder {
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
		if (!exportOpenApi) {
			builder.Services.AddHostedService<DatabaseMigrationHostedService>();
		}
		builder.Services.AddSkillholdAuth(
			connectionString,
			options => {
				options.BootstrapSecret = bootstrapSecret;
				options.AllowInsecureCookies = authority.AllowInsecureCookies;
				options.SessionLifetime = TimeSpan.FromHours(authority.SessionHours);
				options.AuditRetentionLimit = authority.AuditEventLimit;
			});
		builder.Services
			.AddAuthentication(options => {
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
			options => {
				options.PendingPairingLifetime = TimeSpan.FromMinutes(authority.PairingMinutes);
				options.DeviceCredentialLifetime = TimeSpan.FromDays(authority.DeviceCredentialDays);
				options.AuditRetentionLimit = authority.AuditEventLimit;
				options.OwnerPolicyName = OwnerSessionAuthenticationDefaults.Policy;
				options.HubPath = authority.HubPath;
			});
		builder.Services.AddSkillholdLibrary(
			library, connectionString, builder.Environment.ContentRootPath, startRuntimeServices: !exportOpenApi);

		builder.Services.AddSingleton(builder.Configuration.GetSection("Skillhold:Updates").Get<UpdateSettings>() ?? new());
		builder.Services.AddSingleton<UpdateCatalog>();
		builder.Services.AddSingleton<UpdateStore>();
		builder.Services.AddSingleton<DeploymentStore>();
		builder.Services.AddSingleton<LocalActivityStore>();
		builder.Services.AddSingleton<LocalSkillRelay>();

		var useForwardedHeaders = ConfigureForwardedHeaders(builder.Services, authority.KnownProxies);
		if (builder.Environment.IsDevelopment()) {
			builder.Services.AddSingleton(builder.Configuration.GetSection("DevelopmentPackages").Get<DevelopmentPackageSettings>() ?? new());
			builder.Services.AddSingleton<DevelopmentPackageCatalog>();
		}
		var app = builder.Build();

		// Check the transport peer before applying any forwarded headers.
		app.Use((context, next) => {
			if (context.Request.Path != "/health/ready") {
				return next(context);
			}

			var peer = context.Connection.RemoteIpAddress;
			context.Response.Headers.CacheControl = "no-store";
			if (peer is null || !IPAddress.IsLoopback(peer.IsIPv4MappedToIPv6 ? peer.MapToIPv4() : peer)) {
				context.Response.StatusCode = StatusCodes.Status404NotFound;
			} else if (!HttpMethods.IsGet(context.Request.Method)) {
				context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
			} else {
				context.Response.StatusCode = app.Lifetime.ApplicationStarted.IsCancellationRequested &&
					!app.Lifetime.ApplicationStopping.IsCancellationRequested
					? StatusCodes.Status200OK
					: StatusCodes.Status503ServiceUnavailable;
			}

			return Task.CompletedTask;
		});

		if (useForwardedHeaders) {
			app.UseForwardedHeaders();
		}

		if (!app.Environment.IsDevelopment()) {
			app.Use(static async (context, next) => {
				if (!context.Request.IsHttps) {
					context.Response.StatusCode = StatusCodes.Status400BadRequest;
					await context.Response.WriteAsJsonAsync(new { error = "https_required" });
					return;
				}

				await next(context);
			});
		}

		app.Use(static (context, next) => {
			if (context.Request.Path.StartsWithSegments("/api") &&
				!context.Request.Path.StartsWithSegments("/api/bootstrap")) {
				context.Response.Headers.CacheControl = "no-store";
				context.Response.Headers.Pragma = "no-cache";
			}

			return next(context);
		});
		app.Use(async (context, next) => {
			if (context.Request.Path.Value?.Contains("/deployment/", StringComparison.Ordinal) == true) {
				var limit = context.Request.Path.Value.Contains("local-commands", StringComparison.Ordinal)
					? LocalSkillRelay.MaximumEncodedBytes + 1024 * 1024 : 2 * 1024 * 1024;
				if (context.Request.ContentLength > limit) {
					context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
					return;
				}
				var feature = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
				if (feature is { IsReadOnly: false }) feature.MaxRequestBodySize = limit;
			}
			await next(context);
		});
		app.UseAuthentication();
		app.UseMiddleware<OwnerCsrfMiddleware>();
		app.UseAuthorization();

		app.UseDefaultFiles();
		app.UseStaticFiles();

		app.MapOpenApi().AllowAnonymous();
		app.MapGet("/api/bootstrap", () =>
				TypedResults.Ok(BootstrapResponseFactory.Create(app.Environment.IsDevelopment(), publicUrl)))
			.AllowAnonymous()
			.WithName("GetBootstrap")
			.WithSummary("Returns the server version and supported protocol range.")
			.Produces<BootstrapResponse>(StatusCodes.Status200OK);
		app.MapSkillholdAuth();
		app.MapDeviceAuthorityEndpoints(new DeviceAuthorityRouteOptions {
			OwnerPolicyName = OwnerSessionAuthenticationDefaults.Policy,
			HubPath = authority.HubPath,
		});
		app.MapLibraryEndpoints(OwnerSessionAuthenticationDefaults.Policy);
		app.MapDeploymentEndpoints(OwnerSessionAuthenticationDefaults.Policy);
		app.MapUpdateEndpoints(OwnerSessionAuthenticationDefaults.Policy);
		app.MapDevelopmentPackages(OwnerSessionAuthenticationDefaults.Policy);
		app.Map("/api/{**path}", static () => Results.NotFound());
		app.Map("/hubs/{**path}", static () => Results.NotFound());
		app.MapFallbackToFile("index.html");

		LogServerStarting(app.Logger, ServerVersion.DisplayName, null);
		await app.RunAsync();
	}

	private static bool ConfigureForwardedHeaders(
		IServiceCollection services,
		List<string> knownProxyAddresses) {
		if (knownProxyAddresses.Count == 0) {
			return false;
		}

		var proxies = knownProxyAddresses.Select(address =>
			IPAddress.TryParse(address, out var parsed)
				? parsed
				: throw new InvalidOperationException($"Authority:KnownProxies contains invalid address '{address}'."))
			.ToArray();
		services.Configure<ForwardedHeadersOptions>(options => {
			options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
			options.KnownIPNetworks.Clear();
			options.KnownProxies.Clear();
			foreach (var proxy in proxies) {
				options.KnownProxies.Add(proxy);
			}
		});
		return true;
	}
}

public sealed class AuthorityServerSettings {
	public string DatabasePath { get; init; } = "data/authority.sqlite3";

	public string? BootstrapSecret { get; init; }

	public string? BootstrapSecretFile { get; init; }

	public string? PublicUrl { get; init; }

	public bool AllowInsecureCookies { get; init; }

	public double SessionHours { get; init; } = 8;

	public double PairingMinutes { get; init; } = 10;

	public double DeviceCredentialDays { get; init; } = 90;

	public int AuditEventLimit { get; init; } = 1_000;

	public string HubPath { get; init; } = "/hubs/device-events";

	public List<string> KnownProxies { get; init; } = [];

	public void Validate(IHostEnvironment environment) {
		if (string.IsNullOrWhiteSpace(DatabasePath)) {
			throw new InvalidOperationException("Authority:DatabasePath is required.");
		}

		if (AllowInsecureCookies && !environment.IsDevelopment()) {
			throw new InvalidOperationException(
				"Authority:AllowInsecureCookies can be enabled only in the Development environment.");
		}

		if (SessionHours <= 0 || PairingMinutes <= 0 || DeviceCredentialDays <= 0) {
			throw new InvalidOperationException("Authority credential lifetimes must be positive.");
		}

		if (AuditEventLimit is < 1 or > 100_000) {
			throw new InvalidOperationException("Authority:AuditEventLimit must be between 1 and 100000.");
		}

		if (string.IsNullOrWhiteSpace(HubPath) || HubPath[0] != '/') {
			throw new InvalidOperationException("Authority:HubPath must be an absolute application path.");
		}

		if (DeviceAuthorityHubRoutes.IsOwnerPath(HubPath)) {
			throw new InvalidOperationException("Authority:HubPath /hubs/dashboard is reserved for owner sessions.");
		}
	}

	internal string? ReadBootstrapSecret() {
		var secret = BootstrapSecret;
		if (!string.IsNullOrWhiteSpace(BootstrapSecretFile)) {
			if (!string.IsNullOrEmpty(secret) || !Path.IsPathFullyQualified(BootstrapSecretFile)) {
				throw new InvalidOperationException(
					"Authority:BootstrapSecretFile requires an absolute path and an unset Authority:BootstrapSecret.");
			}

			if (!OperatingSystem.IsWindows() &&
				(File.GetUnixFileMode(BootstrapSecretFile) & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
					UnixFileMode.OtherRead | UnixFileMode.OtherWrite)) != 0) {
				throw new InvalidOperationException("Authority:BootstrapSecretFile must be private to its owner.");
			}

			secret = File.ReadAllText(BootstrapSecretFile).TrimEnd('\r', '\n');
			if (string.IsNullOrWhiteSpace(secret)) {
				throw new InvalidOperationException("Authority:BootstrapSecretFile must contain a bootstrap secret.");
			}
		}

		if (!string.IsNullOrWhiteSpace(secret) && Encoding.UTF8.GetByteCount(secret) < 32) {
			throw new InvalidOperationException(
				"The authority bootstrap secret must contain at least 32 UTF-8 bytes when configured.");
		}

		return secret;
	}

	internal string? GetPublicUrl() {
		if (string.IsNullOrEmpty(PublicUrl)) {
			return null;
		}

		if (!Uri.TryCreate(PublicUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
			string.IsNullOrEmpty(uri.Host) || uri.AbsolutePath != "/" || uri.UserInfo.Length != 0 ||
			uri.Query.Length != 0 || uri.Fragment.Length != 0 || !uri.IsWellFormedOriginalString()) {
			throw new InvalidOperationException("Authority:PublicUrl must be an HTTPS origin.");
		}

		return uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped);
	}
}

public static class ServerVersion {
	public static readonly string Value = Skillhold.Contracts.ProductVersion.Value;
	public static readonly string DisplayName = $"Skillhold Server {Value}";
}

public static class BootstrapResponseFactory {
	private static readonly string[] Capabilities =
	[
		"bootstrap",
		"openapi",
		"owner-auth",
		"device-pairing",
		"device-heartbeat",
		"device-authority-events",
		"library-revisions",
		"library-change-cursor",
	];

	public const int ProtocolMinimum = 1;
	public const int ProtocolMaximum = 1;
	public const int ProtocolPreferred = 1;

	public static BootstrapResponse Create(bool isDevelopment = false, string? publicUrl = null) => new(
		ServerVersion.Value,
		new ProtocolRange(ProtocolMinimum, ProtocolMaximum, ProtocolPreferred),
		Capabilities,
		isDevelopment,
		publicUrl);
}