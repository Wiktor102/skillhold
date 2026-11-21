using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Skillhold.Contracts.Events;
using Skillhold.Contracts.Transport;
using Skillhold.Notifications;

namespace Skillhold.Agent;

internal sealed class BackgroundServiceRunner(
	BackgroundServicePaths paths,
	BackgroundServiceConfig config,
	BackgroundServiceApiClient api,
	TimeProvider? timeProvider = null) : IAsyncDisposable {
	private readonly BackgroundServiceReconciler reconciler = new(paths, api, config.DeviceId, config.DeviceName);
	private readonly SemaphoreSlim prompt = new(0, 1);
	private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
	private long? lastHeartbeat;
	private TimeSpan heartbeatInterval = TimeSpan.FromSeconds(30);
	private readonly AgentUpdates updates = new(paths, api);
	private DeploymentCoordinator? deployments;
	private HubConnection? connection;
	private FileSystemWatcher? watcher;
	private NotificationPipeServer? notificationPipe;
	private readonly BackgroundServiceStatusStore status = new(paths, config.DeviceId);

	public async Task<int> RunAsync(bool once, CancellationToken cancellationToken) {
		status.Publish("syncing");
		await reconciler.InitializeAsync(cancellationToken);
		updates.EmitHealth();
		updates.RecoverPending();
		if (updates.ShouldStop) return 0;
		deployments = new DeploymentCoordinator(paths, api, reconciler);
		if (!once) {
			ConfigureWatcher();
			notificationPipe = new NotificationPipeServer(reconciler.NotificationJournal, config.DeviceId);
			_ = notificationPipe.StartAsync(cancellationToken);
		}

		var retry = TimeSpan.FromSeconds(1);
		while (!cancellationToken.IsCancellationRequested) {
			try {
				if (updates.ShouldStop) return 0;
				status.Publish("syncing");
				await reconciler.CaptureLocalChangesAsync(cancellationToken);
				await SendHeartbeatIfDueAsync(cancellationToken);
				if (!once && connection is null) await ConnectPromptsAsync(cancellationToken);
				await deployments.CaptureAsync(cancellationToken);
				var result = await reconciler.ReconcileAsync(cancellationToken);
				await deployments.ReconcileAsync(cancellationToken);
				await deployments.PollCommandsAsync(cancellationToken);
				await updates.PollAsync(cancellationToken);
				status.Publish("completed", result, deployments.LastObservations);
				Console.WriteLine(
					$"Sync complete: {result.UploadedOperations} uploaded, {result.AppliedChanges} applied, " +
					$"{result.Conflicts} conflicts, {result.FailedOperations} failed, " +
					$"{result.PendingOperations} pending, cursor {result.Cursor}.");
				retry = TimeSpan.FromSeconds(1);
				if (once) {
					return result.Conflicts == 0 && result.FailedOperations == 0 ? 0 : 5;
				}

				await WaitForPromptAsync(cancellationToken);
			} catch (BackgroundServiceApiException exception) when (
				  exception.StatusCode is not (System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)) {
				status.Publish("offline");
				Console.Error.WriteLine($"Sync offline ({exception.Code}). Retrying in {retry.TotalSeconds:0} seconds.");
				await Task.Delay(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			} catch (HttpRequestException) {
				status.Publish("offline");
				Console.Error.WriteLine($"Sync offline. Retrying in {retry.TotalSeconds:0} seconds.");
				await Task.Delay(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
				status.Publish("offline");
				Console.Error.WriteLine($"Sync timed out. Retrying in {retry.TotalSeconds:0} seconds.");
				await Task.Delay(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			} catch (InvalidDataException exception) {
				status.Publish("failed");
				Console.Error.WriteLine($"Sync data is invalid: {exception.Message}");
				if (once) {
					return 6;
				}

				await Task.Delay(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				status.Publish("failed");
				Console.Error.WriteLine($"Working tree is not stable: {exception.Message}. Retrying in {retry.TotalSeconds:0} seconds.");
				await Task.Delay(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			}
		}

		return 0;
	}

	private void ConfigureWatcher() {
		watcher = new FileSystemWatcher(paths.SharedRoot) {
			IncludeSubdirectories = true,
			NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
				NotifyFilters.LastWrite | NotifyFilters.Size,
			EnableRaisingEvents = true,
		};
		watcher.Changed += OnFileSystemHint;
		watcher.Created += OnFileSystemHint;
		watcher.Deleted += OnFileSystemHint;
		watcher.Renamed += OnFileSystemHint;
		watcher.Error += (_, _) => Signal();
	}

	private async Task ConnectPromptsAsync(CancellationToken cancellationToken) {
		// Development HTTP uses authoritative polling. This avoids sending a
		// static hub credential on negotiate or an automatic reconnect before
		// the server's current environment has been checked anonymously.
		if (config.ServerUri.Scheme == Uri.UriSchemeHttp) {
			return;
		}
		var hubUri = new Uri(config.ServerUri, "/hubs/device-events");
		connection = new HubConnectionBuilder()
			.WithUrl(hubUri, options => {
				options.Headers.Add("Authorization", $"Bearer {config.Credential}");
				options.Headers.Add("X-Skillhold-Protocol", config.ProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
			})
			.WithAutomaticReconnect(
				[TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)])
			.Build();
		connection.On<LibrarySyncPrompt>("LibraryChanged", _ => Signal());
		connection.On<DeploymentSyncPrompt>("DeploymentChanged", _ => Signal());
		connection.Reconnected += _ => {
			Signal();
			return Task.CompletedTask;
		};
		connection.Closed += _ => {
			Signal();
			return Task.CompletedTask;
		};
		try {
			await connection.StartAsync(cancellationToken);
		} catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
			  exception is HttpRequestException or TaskCanceledException or TimeoutException or
				  System.Net.WebSockets.WebSocketException or HubException or BackgroundServiceApiException) {
			// HTTP reconciliation remains correct while the advisory connection
			// is unavailable.  The periodic scan will retry durable state.
		}
	}

	internal async Task SendHeartbeatIfDueAsync(CancellationToken cancellationToken) {
		var now = clock.GetTimestamp();
		if (lastHeartbeat is not null &&
			clock.GetElapsedTime(lastHeartbeat.Value, now) < heartbeatInterval) {
			return;
		}

		var heartbeat = config.PendingCredential is null
			? await api.HeartbeatAsync(updates.Heartbeat, cancellationToken)
			: await RenewCredentialAsync(cancellationToken);
		if (config.PendingCredential is null && heartbeat.CredentialRenewAfter <= heartbeat.ServerTime) {
			config = await BackgroundServiceConfigStore.StageCredentialAsync(paths, config, cancellationToken);
			now = clock.GetTimestamp();
			heartbeat = await RenewCredentialAsync(cancellationToken);
		}

		lastHeartbeat = now;
		var untilRenewal = heartbeat.CredentialRenewAfter - heartbeat.ServerTime;
		heartbeatInterval = untilRenewal > TimeSpan.Zero && untilRenewal < TimeSpan.FromSeconds(30)
			? untilRenewal.Value
			: TimeSpan.FromSeconds(30);
	}

	private async Task<HeartbeatResponse> RenewCredentialAsync(CancellationToken cancellationToken) {
		var replacement = config.PendingCredential!;
		var request = updates.Heartbeat with { ReplacementCredentialHash = SHA256.HashData(Encoding.UTF8.GetBytes(replacement)) };
		HeartbeatResponse heartbeat;
		try {
			heartbeat = await api.HeartbeatAsync(request, cancellationToken);
		} catch (BackgroundServiceApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized) {
			// The old credential was invalidated if a previous request committed.
			heartbeat = await api.HeartbeatAsync(updates.Heartbeat, cancellationToken, replacement);
		}

		// Servers that predate renewal ignore the verifier and omit expiry.
		if (heartbeat.CredentialExpiresAt is not DateTimeOffset expiresAt) return heartbeat;
		if (heartbeat.DeviceId != config.DeviceId) throw new InvalidDataException("The renewed credential belongs to a different device.");

		var renewed = config with { Credential = replacement, CredentialExpiresAt = expiresAt, PendingCredential = null };
		await BackgroundServiceConfigStore.SaveAsync(paths, renewed, cancellationToken);
		config = renewed;
		api.UseCredential(replacement);
		if (connection is not null) {
			await connection.DisposeAsync();
			connection = null;
			Signal();
		}

		return heartbeat;
	}

	private async Task WaitForPromptAsync(CancellationToken cancellationToken) {
		var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
		while (DateTimeOffset.UtcNow < deadline) {
			if (updates.ShouldStop) return;
			await SendHeartbeatIfDueAsync(cancellationToken);
			if (deployments is not null) await deployments.PollCommandsAsync(cancellationToken);
			if (!await prompt.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken)) continue;
			await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
			while (prompt.Wait(0, CancellationToken.None)) {
			}
			break;
		}
	}

	private void OnFileSystemHint(object sender, FileSystemEventArgs args) {
		if (ShouldSignalFileSystemHint(paths.SharedRoot, args)) {
			Signal();
		}
	}

	internal static bool ShouldSignalFileSystemHint(string sharedRoot, FileSystemEventArgs args) {
		if (!IsMetadataPath(sharedRoot, args.FullPath)) {
			return true;
		}

		return args is RenamedEventArgs renamed && !IsMetadataPath(sharedRoot, renamed.OldFullPath);
	}

	private static bool IsMetadataPath(string sharedRoot, string path) {
		var relative = Path.GetRelativePath(sharedRoot, path);
		var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
		return parts.Length >= 2 && string.Equals(
			parts[1], ".skillhold",
			OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
	}

	private void Signal() {
		if (prompt.CurrentCount == 0) {
			prompt.Release();
		}
	}

	public async ValueTask DisposeAsync() {
		watcher?.Dispose();
		if (connection is not null) {
			await connection.DisposeAsync();
		}

		if (notificationPipe is not null) {
			await notificationPipe.DisposeAsync();
		}

		prompt.Dispose();
		await reconciler.DisposeAsync();
	}
}