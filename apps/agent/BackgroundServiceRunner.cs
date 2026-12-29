using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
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
	// Completed when something asks for a sync. A new one takes its place as that sync starts.
	private volatile TaskCompletionSource prompt = NewPrompt();
	private Task? tick;
	private Task<LocalSkillCommandListResponse>? commandRequest;
	private long commandsReceived;
	private string? lastSummary;
	private readonly IdleMemory memory = new(timeProvider ?? TimeProvider.System);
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
			ConfigureWatcher(deployments.SharedSkillsRoot);
			notificationPipe = new NotificationPipeServer(reconciler.NotificationJournal, config.DeviceId);
			_ = notificationPipe.StartAsync(cancellationToken);
		}

		var retry = TimeSpan.FromSeconds(1);
		while (!cancellationToken.IsCancellationRequested) {
			try {
				if (updates.ShouldStop) return 0;
				// This pass contacts the server itself, so an earlier failed request says nothing new.
				if (commandRequest is { IsCompleted: true, IsCompletedSuccessfully: false }) {
					_ = commandRequest.Exception;
					commandRequest = null;
				}
				status.Publish("syncing");
				try {
					await SendHeartbeatIfDueAsync(cancellationToken);
					if (!once && connection is null) await ConnectPromptsAsync(cancellationToken);
				} catch (Exception exception) when (IsUnreachable(exception, cancellationToken)) {
					// Installed edits still become durable outbox rows while the server is unreachable.
					await deployments.CaptureOfflineAsync(cancellationToken);
					throw;
				}
				ReconciliationResult result;
				try {
					await deployments.CaptureAsync(cancellationToken);
					result = await reconciler.ReconcileAsync(cancellationToken);
					await deployments.ReconcileAsync(cancellationToken);
					if (once) await deployments.PollCommandsAsync(cancellationToken);
					else await RunArrivedCommandsAsync(deployments, cancellationToken);
				} catch (Exception) when (!cancellationToken.IsCancellationRequested) {
					// A failing sync must not hold back the update that may fix it, and stays the reported failure.
					try { await updates.PollAsync(cancellationToken); } catch (Exception exception) {
						Console.Error.WriteLine($"Updates could not be checked: {exception.Message}");
					}
					throw;
				}
				await updates.PollAsync(cancellationToken);
				var totals = SyncTotals.From(await reconciler.ListPendingAsync(cancellationToken), deployments.LastObservations);
				status.Publish("completed", totals);
				var summary = $"Sync complete: {result.UploadedOperations} uploaded, {result.AppliedChanges} applied, " +
					$"{totals.Conflicts} conflicts, {totals.Failed} failed, " +
					$"{totals.Pending} pending, cursor {result.Cursor}.";
				// An idle computer would otherwise repeat the same line in the system log all day.
				if (summary != lastSummary) Console.WriteLine(summary);
				lastSummary = summary;
				retry = TimeSpan.FromSeconds(1);
				if (once) {
					return totals.Conflicts == 0 && totals.Failed == 0 ? 0 : 5;
				}

				memory.ReleaseUnused();
				await WaitForPromptAsync(cancellationToken);
			} catch (BackgroundServiceApiException exception) when (
				  exception.StatusCode is not (System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)) {
				status.Publish("offline");
				Console.Error.WriteLine($"Sync offline ({exception.Code}). Retrying in {retry.TotalSeconds:0} seconds.");
				await WaitToRetryAsync(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			} catch (HttpRequestException) {
				status.Publish("offline");
				Console.Error.WriteLine($"Sync offline. Retrying in {retry.TotalSeconds:0} seconds.");
				await WaitToRetryAsync(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			} catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
				status.Publish("offline");
				Console.Error.WriteLine($"Sync timed out. Retrying in {retry.TotalSeconds:0} seconds.");
				await WaitToRetryAsync(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			} catch (InvalidDataException exception) {
				status.Publish("failed");
				Console.Error.WriteLine($"Sync data is invalid: {exception.Message}");
				if (once) {
					return 6;
				}

				await WaitToRetryAsync(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
				status.Publish("failed");
				Console.Error.WriteLine($"Local files are not stable: {exception.Message}. Retrying in {retry.TotalSeconds:0} seconds.");
				await WaitToRetryAsync(retry, cancellationToken);
				retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
			}
		}

		return 0;
	}

	// The updater waits only briefly for this process to stop, so a long retry pause must notice its request.
	private async Task WaitToRetryAsync(TimeSpan pause, CancellationToken cancellationToken) {
		lastSummary = null;
		var started = clock.GetTimestamp();
		while (!updates.ShouldStop && clock.GetElapsedTime(started) < pause)
			await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
	}

	private static bool IsUnreachable(Exception exception, CancellationToken cancellationToken) => exception switch {
		HttpRequestException => true,
		BackgroundServiceApiException api => api.StatusCode is not (System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden),
		OperationCanceledException => !cancellationToken.IsCancellationRequested,
		_ => false,
	};

	// Edits in installed shared folders wake the loop; the periodic cycle covers missed events.
	private void ConfigureWatcher(string sharedSkillsRoot) {
		Directory.CreateDirectory(sharedSkillsRoot);
		watcher = new FileSystemWatcher(sharedSkillsRoot) {
			IncludeSubdirectories = true,
			NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
				NotifyFilters.LastWrite | NotifyFilters.Size,
			EnableRaisingEvents = true,
		};
		watcher.Changed += (_, _) => Signal();
		watcher.Created += (_, _) => Signal();
		watcher.Deleted += (_, _) => Signal();
		watcher.Renamed += (_, _) => Signal();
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
			.AddJsonProtocol(options => options.PayloadSerializerOptions.TypeInfoResolver = AgentJson.Default)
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
			if (deployments is not null) await RunArrivedCommandsAsync(deployments, cancellationToken);
			// The tick is kept until it ends, so every wait ends within a second and leaves nothing behind.
			tick ??= Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
			await Task.WhenAny(prompt.Task, commandRequest ?? tick, tick);
			cancellationToken.ThrowIfCancellationRequested();
			if (tick.IsCompleted) tick = null;
			if (!prompt.Task.IsCompleted) continue;
			// Changes arrive in bursts, so give the rest of this one a moment.
			await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
			prompt = NewPrompt();
			break;
		}
	}

	// The server holds one request open and answers when the owner reads or edits a skill on this computer.
	// A sync pass can outlast the owner's request, so commands are taken only when they can run at once.
	private async Task RunArrivedCommandsAsync(DeploymentCoordinator coordinator, CancellationToken cancellationToken) {
		if (commandRequest is { IsCompleted: true } completed) {
			commandRequest = null;
			var received = await completed;
			if (received.Waiting) received = await api.PollLocalCommandsAsync(cancellationToken);
			// Older servers hand commands out with the held request. One that sat through a sync pass may
			// have been reported as failed by now, so it must not change anything.
			else if (clock.GetElapsedTime(commandsReceived) > TimeSpan.FromSeconds(10)) received = new([]);
			await coordinator.RunCommandsAsync(received, cancellationToken);
		}
		commandRequest ??= RequestCommandsAsync(cancellationToken);
	}

	private async Task<LocalSkillCommandListResponse> RequestCommandsAsync(CancellationToken cancellationToken) {
		var pause = TimeSpan.FromSeconds(1);
		var started = clock.GetTimestamp();
		var received = await api.PollLocalCommandsAsync(cancellationToken, waitSeconds: 20);
		commandsReceived = clock.GetTimestamp();
		// Older servers never hold the request. Ask those once a second.
		var early = pause - clock.GetElapsedTime(started);
		if (!received.Waiting && received.Commands.Count == 0 && early > TimeSpan.Zero) await Task.Delay(early, cancellationToken);
		return received;
	}

	private static TaskCompletionSource NewPrompt() => new(TaskCreationOptions.RunContinuationsAsynchronously);

	private void Signal() => prompt.TrySetResult();

	public async ValueTask DisposeAsync() {
		watcher?.Dispose();
		if (connection is not null) {
			await connection.DisposeAsync();
		}

		if (notificationPipe is not null) {
			await notificationPipe.DisposeAsync();
		}

		await reconciler.DisposeAsync();
	}
}