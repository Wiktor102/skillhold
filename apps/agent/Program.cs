using System.Runtime.InteropServices;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Agent;

public static class AgentVersion
{
    public const string Value = "0.3.0";
    public const string DisplayName = $"Skillhold Background Service {Value}";
}

public static class Program
{
    private static readonly ProtocolRange SupportedProtocol = new(1, 1, 1);
    private static readonly string[] Capabilities = ["shared-library-sync-v1", "durable-outbox-v1"];

    public static async Task<int> Main(string[] args)
    {
        var command = AgentCommandLine.Parse(args);
        try
        {
            return command.Command switch
            {
                AgentCommand.Version => WriteVersion(),
                AgentCommand.Help => WriteHelp(),
                AgentCommand.Invalid => WriteInvalid(command.Error),
                AgentCommand.Pair => await PairAsync(command),
                AgentCommand.Run => await RunAsync(command),
                AgentCommand.Status => await StatusAsync(command),
                AgentCommand.Diagnostics => await DiagnosticsAsync(command),
                _ => throw new InvalidOperationException($"Unhandled command: {command.Command}"),
            };
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Operation cancelled.");
            return 130;
        }
        catch (BackgroundServiceApiException exception)
        {
            Console.Error.WriteLine($"Server error ({exception.Code}): {exception.Message}");
            return exception.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden ? 4 : 3;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or HttpRequestException)
        {
            Console.Error.WriteLine($"Background service error: {exception.Message}");
            return 3;
        }
    }

    private static int WriteVersion()
    {
        Console.WriteLine(AgentVersion.DisplayName);
        return 0;
    }

    private static int WriteHelp()
    {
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
        Console.WriteLine("Run options: --once");
        return 0;
    }

    private static int WriteInvalid(string? error)
    {
        Console.Error.WriteLine(error ?? "Invalid command line.");
        Console.Error.WriteLine("Use --help for usage.");
        return 2;
    }

    private static async Task<int> PairAsync(AgentCommandLineResult command)
    {
        var serverUri = command.ServerUri!;
        if (serverUri.Scheme != Uri.UriSchemeHttps && !command.AllowHttp)
        {
            Console.Error.WriteLine("Pairing requires HTTPS. Use --allow-http only for a trusted local test server.");
            return 2;
        }

        var paths = BackgroundServicePaths.Resolve(command.ConfigRoot, command.DataRoot);
        if (await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None) is not null)
        {
            Console.Error.WriteLine("This config root is already paired. Remove the enrollment explicitly before pairing again.");
            return 2;
        }

        using var stopping = CreateConsoleCancellation();
        using var publicClient = new BackgroundServiceApiClient(serverUri);
        var bootstrap = await publicClient.GetBootstrapAsync(stopping.Token);
        EnsureProtocolCompatible(bootstrap.Protocol);
        var deviceName = command.DeviceName ?? Environment.MachineName;
        var started = await publicClient.BeginPairingAsync(
            new BeginPairingRequest(
                deviceName,
                RuntimeInformation.RuntimeIdentifier,
                AgentVersion.Value,
                SupportedProtocol,
                Capabilities),
            stopping.Token);

        Console.WriteLine($"Approval code: {started.DisplayCode}");
        Console.WriteLine("Approve this computer in the Skillhold dashboard. Waiting for approval...");
        using var pendingClient = new BackgroundServiceApiClient(serverUri, started.PendingSecret);
        while (true)
        {
            var status = await pendingClient.GetPairingStatusAsync(started.PairingId, stopping.Token);
            if (status.State == "approved")
            {
                break;
            }

            if (status.State is "rejected" or "expired" or "claimed")
            {
                Console.Error.WriteLine($"Pairing ended with state '{status.State}'.");
                return 3;
            }

            await Task.Delay(TimeSpan.FromSeconds(1), stopping.Token);
        }

        var claimed = await pendingClient.ClaimPairingAsync(started.PairingId, stopping.Token);
        await BackgroundServiceConfigStore.SaveAsync(
            paths,
            new BackgroundServiceConfig(
                serverUri,
                claimed.DeviceId,
                deviceName,
                claimed.Credential,
                claimed.CredentialExpiresAt,
                claimed.NegotiatedProtocol,
                command.AllowHttp),
            stopping.Token);
        Console.WriteLine($"Paired as device {claimed.DeviceId:D}. Credential stored in the protected config root.");
        return 0;
    }

    private static async Task<int> RunAsync(AgentCommandLineResult command)
    {
        var paths = BackgroundServicePaths.Resolve(command.ConfigRoot, command.DataRoot);
        var config = await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None);
        if (config is null)
        {
            Console.Error.WriteLine("This config root is not paired. Run 'skillhold-agent pair --server <url>' first.");
            return 2;
        }

        EnsureConfiguredProtocol(config);
        EnsureAuthenticatedTransport(config);

        using var stopping = CreateConsoleCancellation();
        using var api = new BackgroundServiceApiClient(config.ServerUri, config.Credential);
        var retry = TimeSpan.FromSeconds(1);
        while (true)
        {
            try
            {
                var bootstrap = await api.GetBootstrapAsync(stopping.Token);
                EnsureProtocolCompatible(bootstrap.Protocol);
                await api.HeartbeatAsync(
                    new HeartbeatRequest(AgentVersion.Value, SupportedProtocol, Capabilities, "online"),
                    stopping.Token);
                break;
            }
            catch (Exception exception) when (!command.Once && !stopping.IsCancellationRequested &&
                (exception is HttpRequestException or TaskCanceledException ||
                 exception is BackgroundServiceApiException apiException &&
                 (apiException.StatusCode is System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.TooManyRequests ||
                  (int)apiException.StatusCode >= 500)))
            {
                Console.Error.WriteLine($"Server unavailable. Retrying in {retry.TotalSeconds:0} seconds.");
                await Task.Delay(retry, stopping.Token);
                retry = TimeSpan.FromSeconds(Math.Min(60, retry.TotalSeconds * 2));
            }
        }

        Directory.CreateDirectory(paths.SharedRoot);
        Console.WriteLine($"{AgentVersion.DisplayName} connected to {config.ServerUri.Host}.");
        await using var runner = new BackgroundServiceRunner(paths, config, api);
        return await runner.RunAsync(command.Once, stopping.Token);
    }

    private static async Task<int> StatusAsync(AgentCommandLineResult command)
    {
        var paths = BackgroundServicePaths.Resolve(command.ConfigRoot, command.DataRoot);
        var config = await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None);
        if (config is null)
        {
            Console.WriteLine("State: unpaired");
            return 0;
        }

        EnsureConfiguredProtocol(config);
        EnsureAuthenticatedTransport(config);

        var connectionState = "offline";
        try
        {
            using var api = new BackgroundServiceApiClient(config.ServerUri, config.Credential);
            _ = await api.HeartbeatAsync(
                new HeartbeatRequest(AgentVersion.Value, SupportedProtocol, Capabilities, "online"),
                CancellationToken.None);
            connectionState = "connected";
        }
        catch (Exception exception) when (exception is HttpRequestException or BackgroundServiceApiException or TaskCanceledException)
        {
            connectionState = "offline";
        }

        Console.WriteLine($"State: {connectionState}");
        Console.WriteLine($"Device: {config.DeviceName} ({config.DeviceId:D})");
        Console.WriteLine($"Server: {config.ServerUri}");
        Console.WriteLine($"Protocol: {config.ProtocolVersion}");
        Console.WriteLine($"Credential expires: {config.CredentialExpiresAt:O}");
        Console.WriteLine($"Data root: {paths.DataRoot}");
        Console.WriteLine($"State root: {paths.StateRoot}");
        if (File.Exists(paths.StateDatabasePath))
        {
            BackgroundServiceInstanceLock? statusLock = null;
            try
            {
                statusLock = BackgroundServiceInstanceLock.Acquire(paths.StateRoot);
            }
            catch (IOException)
            {
                Console.WriteLine("Background service: running");
                Console.WriteLine("Local queue details are locked by the running process.");
                return 0;
            }

            using (statusLock)
            {
                await using var database = new LocalSyncDatabase(paths.StateDatabasePath);
                var skills = await database.ListSkillStatesAsync(CancellationToken.None);
                var outstanding = await database.ListOutstandingOutboxAsync(CancellationToken.None);
                Console.WriteLine($"Shared skills: {skills.Count}");
                Console.WriteLine($"Pending operations: {outstanding.Count(entry => entry.State is LocalOutboxState.Pending or LocalOutboxState.InFlight or LocalOutboxState.Failed)}");
                Console.WriteLine($"Conflicts: {outstanding.Count(entry => entry.State == LocalOutboxState.Conflict)}");
                Console.WriteLine($"Failed operations: {outstanding.Count(entry => entry.State == LocalOutboxState.Rejected)}");
                Console.WriteLine($"Cursor: {await database.GetServerCursorAsync(CancellationToken.None)}");
            }
        }

        return 0;
    }

    private static async Task<int> DiagnosticsAsync(AgentCommandLineResult command)
    {
        var paths = BackgroundServicePaths.Resolve(command.ConfigRoot, command.DataRoot);
        var config = await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None);
        if (config is null)
        {
            Console.Error.WriteLine("Configuration: missing enrollment");
            return 2;
        }

        EnsureConfiguredProtocol(config);
        EnsureAuthenticatedTransport(config);

        using var api = new BackgroundServiceApiClient(config.ServerUri, config.Credential);
        var bootstrap = await api.GetBootstrapAsync(CancellationToken.None);
        EnsureProtocolCompatible(bootstrap.Protocol);
        _ = await api.HeartbeatAsync(
            new HeartbeatRequest(AgentVersion.Value, SupportedProtocol, Capabilities, "online"),
            CancellationToken.None);
        Console.WriteLine("Configuration: valid");
        Console.WriteLine("Server authorization: valid");
        Console.WriteLine($"Protocol: {config.ProtocolVersion}");
        Console.WriteLine($"Shared root: {paths.SharedRoot}");
        Console.WriteLine($"State root: {paths.StateRoot}");
        Console.WriteLine($"State database: {paths.StateDatabasePath}");
        return 0;
    }

    private static void EnsureProtocolCompatible(ProtocolRange server)
    {
        if (!server.Supports(BackgroundServiceApiClient.ProtocolVersion))
        {
            throw new InvalidDataException(
                $"Server protocol {server.Minimum}-{server.Maximum} is unsupported. This background service requires protocol 1.");
        }
    }

    private static void EnsureConfiguredProtocol(BackgroundServiceConfig config)
    {
        if (config.ProtocolVersion != BackgroundServiceApiClient.ProtocolVersion)
        {
            throw new InvalidDataException(
                $"Configured protocol {config.ProtocolVersion} is unsupported. This background service requires protocol 1; pair again after upgrading.");
        }
    }

    private static void EnsureAuthenticatedTransport(BackgroundServiceConfig config)
    {
        if (config.ServerUri.Scheme != Uri.UriSchemeHttps && !config.AllowInsecureHttp)
        {
            throw new InvalidDataException(
                "Authenticated background-service requests require HTTPS. Pair again with an HTTPS server.");
        }
    }

    private static CancellationTokenSource CreateConsoleCancellation()
    {
        var source = new CancellationTokenSource();
        ConsoleCancelEventHandler? handler = null;
        handler = (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            source.Cancel();
            Console.CancelKeyPress -= handler;
        };
        Console.CancelKeyPress += handler;
        return source;
    }
}
