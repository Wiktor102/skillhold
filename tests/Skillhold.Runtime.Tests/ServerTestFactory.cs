using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Skillhold.Server;
using Skillhold.Server.Devices;

namespace Skillhold.Runtime.Tests;

// Host configuration becomes entry-point arguments in WebApplicationFactory's
// deferred host builder, before Program binds its startup settings.
public class ServerTestFactory : WebApplicationFactory<Program> {
	private readonly string? ownedRoot;
	private readonly Dictionary<string, string?> settings = [];
	private readonly string environmentName;
	private readonly HashSet<string> databaseConnectionStrings = new(StringComparer.Ordinal);

	public ServerTestFactory() : this(configuration: null) { }

	internal ServerTestFactory(IEnumerable<KeyValuePair<string, string?>>? configuration, string environmentName = "Development")
		: this(null, configuration, environmentName) { }

	// A supplied root belongs to the caller, which can retain it across host restarts.
	internal ServerTestFactory(string? root, IEnumerable<KeyValuePair<string, string?>>? configuration = null, string environmentName = "Development") {
		if (root is null) root = ownedRoot = Path.Combine(Path.GetTempPath(), $"skillhold-host-{Guid.NewGuid():N}");
		this.environmentName = environmentName;
		SetConfiguration(new Dictionary<string, string?> {
			["Authority:DatabasePath"] = Path.Combine(root, "authority.sqlite3"),
			["Authority:BootstrapSecret"] = "synthetic-bootstrap-secret-value-32-bytes",
			["Authority:AllowInsecureCookies"] = "true",
			["Library:StoreRoot"] = Path.Combine(root, "store"),
			["Library:CanonicalRoot"] = Path.Combine(root, "canonical"),
			["Library:ReconcileSeconds"] = "3600",
		});
		if (configuration is not null) SetConfiguration(configuration);
	}

	protected void SetConfiguration(IEnumerable<KeyValuePair<string, string?>> values) {
		foreach (var (key, value) in values) settings[key.Replace("__", ":", StringComparison.Ordinal)] = value;
	}

	protected override IHost CreateHost(IHostBuilder builder) {
		builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(settings));
		var host = builder.Build();
		databaseConnectionStrings.Add(host.Services.GetRequiredService<DeviceAuthorityOptions>().ConnectionString);
		try {
			host.Start();
			return host;
		} catch {
			host.Dispose();
			DeleteOwnedRoot();
			throw;
		}
	}

	protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment(environmentName);

	protected override void Dispose(bool disposing) {
		base.Dispose(disposing);
		if (disposing) DeleteOwnedRoot();
	}

	private void DeleteOwnedRoot() {
		// Use the host's resolved connection string, including overrides and relative
		// paths. Pool clearing happens after host shutdown and before fixture deletion.
		foreach (var connectionString in databaseConnectionStrings) {
			using var connection = new SqliteConnection(connectionString);
			SqliteConnection.ClearPool(connection);
		}
		databaseConnectionStrings.Clear();
		if (ownedRoot is not null && Directory.Exists(ownedRoot)) Directory.Delete(ownedRoot, recursive: true);
	}

	public override async ValueTask DisposeAsync() {
		await base.DisposeAsync();
		GC.SuppressFinalize(this);
		DeleteOwnedRoot();
	}
}