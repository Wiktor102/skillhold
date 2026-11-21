using System.Net;
using System.Runtime.InteropServices;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;
using Skillhold.Updater;

namespace Skillhold.Agent;

public static class AgentVersion {
	public static readonly string Value = typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
		.Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];
	public static readonly string DisplayName = $"Skillhold Background Service {Value}";
}

public static class Program {
	private static readonly ProtocolRange SupportedProtocol = new(1, 1, 1);
	private static readonly string[] Capabilities = ["shared-library-sync-v1", "durable-outbox-v1"];

	internal static HeartbeatRequest OnlineHeartbeat =>
		new(AgentVersion.Value, SupportedProtocol, Capabilities, "online");

	public static async Task<int> Main(string[] args) {
		var command = AgentCommandLine.Parse(args);
		try {
			return command.Command switch {
				AgentCommand.Version => WriteVersion(),
				AgentCommand.Help => WriteHelp(),
				AgentCommand.Invalid => WriteInvalid(command.Error),
				AgentCommand.Pair => await PairAsync(command),
				AgentCommand.Run => await RunAsync(command),
				AgentCommand.Status => await StatusAsync(command),
				AgentCommand.Diagnostics => await DiagnosticsAsync(command),
				_ => throw new InvalidOperationException($"Unhandled command: {command.Command}"),
			};
		} catch (OperationCanceledException) {
			Console.Error.WriteLine("Operation cancelled.");
			return 130;
		} catch (BackgroundServiceApiException exception) {
			Console.Error.WriteLine($"Server error ({exception.Code}): {exception.Message}");
			return exception.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden ? 4 : 3;
		} catch (Exception exception) when (exception is IOException or InvalidDataException or HttpRequestException) {
			Console.Error.WriteLine($"Background service error: {exception.Message}");
			return 3;
		}
	}

	private static int WriteVersion() {
		Console.WriteLine(AgentVersion.DisplayName);
		return 0;
	}

	private static int WriteHelp() {
		Console.WriteLine("Usage: skillhold-agent <command> [options]");
		Console.WriteLine();
		Console.WriteLine("Commands:");
		Console.WriteLine("  pair         Enroll this computer with a Skillhold server");
		Console.WriteLine("  run          Run synchronization in the foreground");
		Console.WriteLine("  status       Show enrollment and local synchronization state");
		Console.WriteLine("  diagnostics  Check local configuration and server compatibility");
		Console.WriteLine();
		Console.WriteLine("Common options: --config-root <path> --data-root <path>");
		Console.WriteLine("Pair options: --server <url> [--name <name>] [--allow-http]");
		Console.WriteLine("Use pair --recover to renew an expired enrollment with owner approval.");
		Console.WriteLine("Run options: --once");
		return 0;
	}

	private static int WriteInvalid(string? error) {
		Console.Error.WriteLine(error ?? "Invalid command line.");
		Console.Error.WriteLine("Use --help for usage.");
		return 2;
	}

	private static async Task<int> PairAsync(AgentCommandLineResult command) {
		if (command.ServerUri is { Scheme: not "https" } && !command.AllowHttp) {
			Console.Error.WriteLine("Pairing requires HTTPS. Use --allow-http only for a Development server.");
			return 2;
		}

		var paths = BackgroundServicePaths.Resolve(command.ConfigRoot, command.DataRoot);
		using var configLock = BackgroundServiceInstanceLock.AcquireConfig(paths.ConfigRoot);
		using var instanceLock = BackgroundServiceInstanceLock.Acquire(paths.StateRoot);
		var existing = await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None);
		if (command.Recover != (existing is not null)) {
			Console.Error.WriteLine(command.Recover
				? "No existing enrollment to recover. Use 'skillhold-agent pair --server <url>' first."
				: "This config root is already paired. Use 'skillhold-agent pair --recover' if its credential has expired.");
			return 2;
		}

		var serverUri = existing?.ServerUri ?? command.ServerUri!;
		var allowHttp = existing?.AllowInsecureHttp ?? command.AllowHttp;
		if (existing is not null) EnsureAuthenticatedTransport(existing);
		using var stopping = CreateConsoleCancellation();
		using var publicClient = new BackgroundServiceApiClient(serverUri);
		var bootstrap = await publicClient.GetBootstrapAsync(stopping.Token);
		EnsureProtocolCompatible(bootstrap.Protocol);
		EnsureDevelopmentTransport(serverUri, bootstrap);
		if (existing is not null) {
			using var enrolledClient = new BackgroundServiceApiClient(serverUri, existing.Credential);
			if (existing.PendingCredential is { } pendingCredential) {
				var pendingDevice = await CheckEnrollmentAsync(enrolledClient, stopping.Token, pendingCredential);
				if (pendingDevice?.DeviceId == existing.DeviceId) {
					await BackgroundServiceConfigStore.SaveAsync(paths, existing with {
						Credential = pendingCredential,
						CredentialExpiresAt = pendingDevice.CredentialExpiresAt ?? existing.CredentialExpiresAt,
						PendingCredential = null,
					}, stopping.Token);
					Console.WriteLine("Recovered the credential already issued for this computer.");
					return 0;
				}
			}

			if (await CheckEnrollmentAsync(enrolledClient, stopping.Token) is not null) {
				Console.WriteLine("The existing credential is still valid. Start the background service to resume sync.");
				return 0;
			}

			existing = await BackgroundServiceConfigStore.StageCredentialAsync(paths, existing, stopping.Token);
		}

		var deviceName = existing?.DeviceName ?? command.DeviceName ?? Environment.MachineName;
		var started = await publicClient.BeginPairingAsync(
			new BeginPairingRequest(
				deviceName,
				RuntimeInformation.RuntimeIdentifier,
				AgentVersion.Value,
				SupportedProtocol,
				Capabilities,
				existing?.DeviceId),
			stopping.Token);
		if (started.RecoverDeviceId != existing?.DeviceId) {
			throw new InvalidDataException("This server does not support recovering an existing enrollment.");
		}

		Console.WriteLine($"Approval code: {started.DisplayCode}");
		Console.WriteLine("Approve this computer in the Skillhold dashboard. Waiting for approval...");
		using var pendingClient = new BackgroundServiceApiClient(serverUri, started.PendingSecret);
		while (true) {
			var status = await pendingClient.GetPairingStatusAsync(started.PairingId, stopping.Token);
			if (status.State == "approved") {
				break;
			}

			if (status.State is "rejected" or "expired" or "claimed") {
				Console.Error.WriteLine($"Pairing ended with state '{status.State}'.");
				return 3;
			}

			await Task.Delay(TimeSpan.FromSeconds(1), stopping.Token);
		}

		var claimed = await pendingClient.ClaimPairingAsync(started.PairingId, stopping.Token, existing?.PendingCredential);
		if (existing is not null && (claimed.DeviceId != existing.DeviceId || claimed.Credential != existing.PendingCredential)) {
			throw new InvalidDataException("The server did not recover this computer's enrollment.");
		}

		await BackgroundServiceConfigStore.SaveAsync(
			paths,
			new BackgroundServiceConfig(
				serverUri,
				claimed.DeviceId,
				deviceName,
				claimed.Credential,
				claimed.CredentialExpiresAt,
				claimed.NegotiatedProtocol,
				allowHttp),
			stopping.Token,
			overwrite: existing is not null);
		Console.WriteLine($"Paired as device {claimed.DeviceId:D}. Credential stored in the protected config root.");
		return 0;
	}

	private static async Task<int> RunAsync(AgentCommandLineResult command) {
		var paths = BackgroundServicePaths.Resolve(command.ConfigRoot, command.DataRoot);
		using var configLock = BackgroundServiceInstanceLock.AcquireConfig(paths.ConfigRoot);
		using var instanceLock = BackgroundServiceInstanceLock.Acquire(paths.StateRoot);
		var config = await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None);
		if (config is null) {
			Console.Error.WriteLine("This config root is not paired. Run 'skillhold-agent pair --server <url>' first.");
			return 2;
		}

		EnsureConfiguredProtocol(config);
		EnsureAuthenticatedTransport(config);
		NativePackageInstallation.Register(AppContext.BaseDirectory, paths.ConfigRoot, paths.DataRoot, AgentVersion.Value);

		using var stopping = CreateConsoleCancellation();
		using var api = new BackgroundServiceApiClient(config.ServerUri, config.Credential);
		Directory.CreateDirectory(paths.SharedRoot);
		Console.WriteLine($"{AgentVersion.DisplayName} initialized for {config.ServerUri.Host}.");
		await using var runner = new BackgroundServiceRunner(paths, config, api);
		return await runner.RunAsync(command.Once, stopping.Token);
	}

	private static async Task<int> StatusAsync(AgentCommandLineResult command) {
		var paths = BackgroundServicePaths.Resolve(command.ConfigRoot, command.DataRoot);
		var config = await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None);
		if (config is null) {
			Console.WriteLine("State: unpaired");
			return 0;
		}

		EnsureConfiguredProtocol(config);
		EnsureAuthenticatedTransport(config);

		var connectionState = "offline";
		var expiresAt = config.CredentialExpiresAt;
		using var statusTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		try {
			using var api = new BackgroundServiceApiClient(config.ServerUri, config.Credential);
			var device = await CheckEnrollmentAsync(api, statusTimeout.Token);
			if (device is null && config.PendingCredential is { } pendingCredential) {
				device = await CheckEnrollmentAsync(api, statusTimeout.Token, pendingCredential);
			}

			connectionState = device is not null ? "connected" : "authorization required";
			expiresAt = device?.CredentialExpiresAt ?? expiresAt;
		} catch (Exception exception) when (exception is HttpRequestException or BackgroundServiceApiException or TaskCanceledException or InvalidDataException) {
			connectionState = "offline";
		}

		Console.WriteLine($"State: {connectionState}");
		Console.WriteLine($"Device: {config.DeviceName} ({config.DeviceId:D})");
		Console.WriteLine($"Server: {config.ServerUri}");
		Console.WriteLine($"Protocol: {config.ProtocolVersion}");
		Console.WriteLine($"Credential expires: {expiresAt:O}");
		if (connectionState == "authorization required") {
			Console.WriteLine("If the credential expired, use 'skillhold-agent pair --recover' and approve recovery in Devices.");
		}
		Console.WriteLine($"Data root: {paths.DataRoot}");
		Console.WriteLine($"State root: {paths.StateRoot}");
		if (File.Exists(paths.StateDatabasePath)) {
			BackgroundServiceInstanceLock? statusLock = null;
			try {
				statusLock = BackgroundServiceInstanceLock.Acquire(paths.StateRoot);
			} catch (IOException) {
				Console.WriteLine("Background service: running");
				var display = BackgroundServiceStatusStore.Read(paths, config.DeviceId, DateTimeOffset.UtcNow);
				Console.WriteLine($"Sync state: {display?.State ?? "unknown"}");
				if (display is not null) {
					Console.WriteLine($"Pending operations: {display.Pending}");
					Console.WriteLine($"Conflicts: {display.Conflicts}");
					Console.WriteLine($"Failed operations: {display.Failed}");
					Console.WriteLine($"Sync checked: {display.UpdatedAt:O}");
				}
				return 0;
			}

			using (statusLock) {
				Console.WriteLine("Background service: stopped");
				await using var database = new LocalSyncDatabase(paths.StateDatabasePath);
				var skills = await database.ListSkillStatesAsync(CancellationToken.None);
				var outstanding = await database.ListOutstandingOutboxAsync(CancellationToken.None);
				Console.WriteLine($"Shared skills: {skills.Count}");
				Console.WriteLine($"Pending operations: {outstanding.Count(entry => entry.State is LocalOutboxState.Pending or LocalOutboxState.InFlight or LocalOutboxState.Failed)}");
				Console.WriteLine($"Conflicts: {outstanding.Count(entry => entry.State == LocalOutboxState.Conflict)}");
				Console.WriteLine($"Failed operations: {outstanding.Count(entry => entry.State == LocalOutboxState.Rejected)}");
				Console.WriteLine($"Cursor: {await database.GetServerCursorAsync(CancellationToken.None)}");
			}
		} else {
			Console.WriteLine("Background service: stopped");
		}

		return 0;
	}

	private static async Task<DeviceSummaryResponse?> CheckEnrollmentAsync(
		BackgroundServiceApiClient api,
		CancellationToken cancellationToken,
		string? credentialOverride = null) {
		try {
			return await api.GetCurrentDeviceAsync(cancellationToken, credentialOverride);
		} catch (BackgroundServiceApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized) {
			return null;
		}
	}

	private static async Task<int> DiagnosticsAsync(AgentCommandLineResult command) {
		var paths = BackgroundServicePaths.Resolve(command.ConfigRoot, command.DataRoot);
		var config = await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None);
		if (config is null) {
			Console.Error.WriteLine("Configuration: missing enrollment");
			return 2;
		}

		EnsureConfiguredProtocol(config);
		EnsureAuthenticatedTransport(config);

		using var api = new BackgroundServiceApiClient(config.ServerUri, config.Credential);
		var bootstrap = await api.GetBootstrapAsync(CancellationToken.None);
		EnsureDevelopmentTransport(config.ServerUri, bootstrap);
		EnsureProtocolCompatible(bootstrap.Protocol);
		_ = await api.GetDeploymentsAsync(CancellationToken.None);
		Console.WriteLine("Configuration: valid");
		Console.WriteLine("Server authorization: valid");
		Console.WriteLine($"Protocol: {config.ProtocolVersion}");
		Console.WriteLine($"Shared root: {paths.SharedRoot}");
		Console.WriteLine($"State root: {paths.StateRoot}");
		Console.WriteLine($"State database: {paths.StateDatabasePath}");
		return 0;
	}

	private static void EnsureProtocolCompatible(ProtocolRange server) {
		if (!server.Supports(BackgroundServiceApiClient.ProtocolVersion)) {
			throw new InvalidDataException(
				$"Server protocol {server.Minimum}-{server.Maximum} is unsupported. This background service requires protocol 1.");
		}
	}

	private static void EnsureConfiguredProtocol(BackgroundServiceConfig config) {
		if (config.ProtocolVersion != BackgroundServiceApiClient.ProtocolVersion) {
			throw new InvalidDataException(
				$"Configured protocol {config.ProtocolVersion} is unsupported. This background service requires protocol 1; pair again after upgrading.");
		}
	}

	internal static void EnsureDevelopmentTransport(Uri serverUri, BootstrapResponse bootstrap) {
		if (serverUri.Scheme == Uri.UriSchemeHttp && !bootstrap.IsDevelopment) {
			throw new InvalidDataException("HTTP transport requires a server running in Development mode. No credentials were sent.");
		}
	}

	private static void EnsureAuthenticatedTransport(BackgroundServiceConfig config) {
		if (!config.ServerUri.IsAbsoluteUri || config.ServerUri.Scheme is not ("http" or "https") ||
			!string.IsNullOrEmpty(config.ServerUri.UserInfo) || !string.IsNullOrEmpty(config.ServerUri.Query) ||
			!string.IsNullOrEmpty(config.ServerUri.Fragment)) {
			throw new InvalidDataException("Configured server URL is invalid.");
		}
		if (config.ServerUri.Scheme != Uri.UriSchemeHttps && !config.AllowInsecureHttp) {
			throw new InvalidDataException(
				"Authenticated background-service requests require HTTPS. Pair again with an HTTPS server.");
		}
	}

	private static ConsoleLifetime CreateConsoleCancellation() => new();
}