using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Skillhold.Contracts.Events;
using Skillhold.Notifications;

namespace Skillhold.Agent;

internal sealed class BackgroundServiceRunner(
    BackgroundServicePaths paths,
    BackgroundServiceConfig config,
    BackgroundServiceApiClient api,
    TimeProvider? timeProvider = null) : IAsyncDisposable
{
    private readonly BackgroundServiceReconciler reconciler = new(paths, api, config.DeviceId, config.DeviceName);
    private readonly SemaphoreSlim prompt = new(0, 1);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private long? lastHeartbeat;
    private readonly AgentUpdates updates = new(paths, api);
    private DeploymentCoordinator? deployments;
    private HubConnection? connection;
    private FileSystemWatcher? watcher;
    private BackgroundServiceInstanceLock? instanceLock;
    private NotificationPipeServer? notificationPipe;

    public async Task<int> RunAsync(bool once, CancellationToken cancellationToken)
    {
        instanceLock = BackgroundServiceInstanceLock.Acquire(paths.StateRoot);
        await reconciler.InitializeAsync(cancellationToken);
        updates.EmitHealth();
        updates.RecoverPending();
        if (updates.ShouldStop) return 0;
        deployments = new DeploymentCoordinator(paths, api, reconciler);
        if (!once)
        {
            ConfigureWatcher();
            await ConnectPromptsAsync(cancellationToken);
            notificationPipe = new NotificationPipeServer(reconciler.NotificationJournal, config.DeviceId);
            _ = notificationPipe.StartAsync(cancellationToken);
        }

        var retry = TimeSpan.FromSeconds(1);
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (updates.ShouldStop) return 0;
                await deployments.CaptureAsync(cancellationToken);
                await reconciler.CaptureLocalChangesAsync(cancellationToken);
                await SendHeartbeatIfDueAsync(cancellationToken);
                var result = await reconciler.ReconcileAsync(cancellationToken);
                await deployments.ReconcileAsync(cancellationToken);
                await deployments.PollCommandsAsync(cancellationToken);
                await updates.PollAsync(cancellationToken);
                Console.WriteLine(
                    $"Sync complete: {result.UploadedOperations} uploaded, {result.AppliedChanges} applied, " +
                    $"{result.Conflicts} conflicts, {result.FailedOperations} failed, " +
                    $"{result.PendingOperations} pending, cursor {result.Cursor}.");
                retry = TimeSpan.FromSeconds(1);
                if (once)
                {
                    return result.Conflicts == 0 && result.FailedOperations == 0 ? 0 : 5;
                }

                await WaitForPromptAsync(cancellationToken);
            }
            catch (BackgroundServiceApiException exception) when (
                exception.StatusCode is not (System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden))
            {
                Console.Error.WriteLine($"Sync offline ({exception.Code}). Retrying in {retry.TotalSeconds:0} seconds.");
                await Task.Delay(retry, cancellationToken);
                retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
            }
            catch (HttpRequestException)
            {
                Console.Error.WriteLine($"Sync offline. Retrying in {retry.TotalSeconds:0} seconds.");
                await Task.Delay(retry, cancellationToken);
                retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                Console.Error.WriteLine($"Sync timed out. Retrying in {retry.TotalSeconds:0} seconds.");
                await Task.Delay(retry, cancellationToken);
                retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
            }
            catch (InvalidDataException exception)
            {
                Console.Error.WriteLine($"Sync data is invalid: {exception.Message}");
                if (once)
                {
                    return 6;
                }

                await Task.Delay(retry, cancellationToken);
                retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Working tree is not stable: {exception.Message}. Retrying in {retry.TotalSeconds:0} seconds.");
                await Task.Delay(retry, cancellationToken);
                retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
            }
        }

        return 0;
    }

    private void ConfigureWatcher()
    {
        watcher = new FileSystemWatcher(paths.SharedRoot)
        {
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

    private async Task ConnectPromptsAsync(CancellationToken cancellationToken)
    {
        var hubUri = new Uri(config.ServerUri, "/hubs/device-events");
        connection = new HubConnectionBuilder()
            .WithUrl(hubUri, options =>
            {
                options.Headers.Add("Authorization", $"Bearer {config.Credential}");
                options.Headers.Add("X-Skillhold-Protocol", config.ProtocolVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
            })
            .WithAutomaticReconnect(
                [TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)])
            .Build();
        connection.On<LibrarySyncPrompt>("LibraryChanged", _ => Signal());
        connection.On<DeploymentSyncPrompt>("DeploymentChanged", _ => Signal());
        connection.Reconnected += _ =>
        {
            Signal();
            return Task.CompletedTask;
        };
        connection.Closed += _ =>
        {
            Signal();
            return Task.CompletedTask;
        };
        try
        {
            await connection.StartAsync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or TaskCanceledException or TimeoutException or
                System.Net.WebSockets.WebSocketException or HubException or BackgroundServiceApiException)
        {
            // HTTP reconciliation remains correct while the advisory connection
            // is unavailable.  The periodic scan will retry durable state.
        }
    }

    internal async Task SendHeartbeatIfDueAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetTimestamp();
        if (lastHeartbeat is not null &&
            clock.GetElapsedTime(lastHeartbeat.Value, now) < TimeSpan.FromSeconds(30))
        {
            return;
        }

        await api.HeartbeatAsync(updates.Heartbeat, cancellationToken);
        lastHeartbeat = clock.GetTimestamp();
    }

    private async Task WaitForPromptAsync(CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (updates.ShouldStop) return;
            await SendHeartbeatIfDueAsync(cancellationToken);
            if (deployments is not null) await deployments.PollCommandsAsync(cancellationToken);
            if (!await prompt.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken)) continue;
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            while (prompt.Wait(0, CancellationToken.None))
            {
            }
            break;
        }
    }

    private void OnFileSystemHint(object sender, FileSystemEventArgs args)
    {
        if (ShouldSignalFileSystemHint(paths.SharedRoot, args))
        {
            Signal();
        }
    }

    internal static bool ShouldSignalFileSystemHint(string sharedRoot, FileSystemEventArgs args)
    {
        if (!IsMetadataPath(sharedRoot, args.FullPath))
        {
            return true;
        }

        return args is RenamedEventArgs renamed && !IsMetadataPath(sharedRoot, renamed.OldFullPath);
    }

    private static bool IsMetadataPath(string sharedRoot, string path)
    {
        var relative = Path.GetRelativePath(sharedRoot, path);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Length >= 2 && string.Equals(
            parts[1], ".skillhold",
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private void Signal()
    {
        if (prompt.CurrentCount == 0)
        {
            prompt.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        watcher?.Dispose();
        if (connection is not null)
        {
            await connection.DisposeAsync();
        }

        if (notificationPipe is not null)
        {
            await notificationPipe.DisposeAsync();
        }

        prompt.Dispose();
        instanceLock?.Dispose();
        await reconciler.DisposeAsync();
    }
}
