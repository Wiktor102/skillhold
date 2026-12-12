using System.Data;
using Microsoft.Data.Sqlite;
using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

internal static class ImportDeploymentTestSupport {
	internal static Task<LibraryMutationResponse> CreateAsync(DeviceSynchronizationIntegrationTests.Fixture fixture,
		string name, string text, byte[]? binary = null) => fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
		"/api/library/skills", new(Guid.NewGuid(), name, Inputs(text, binary), null));

	internal static LibraryFileInput[] Inputs(string text, byte[]? binary = null) => binary is null
		? [new("SKILL.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text)))]
		: [new("SKILL.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text))), new("assets/blob.bin", Convert.ToBase64String(binary))];

	internal static async Task WriteSkillAsync(DeploymentTestAgent agent, string name, string text, byte[]? binary = null) {
		Directory.CreateDirectory(agent.Directory(name));
		await File.WriteAllTextAsync(agent.File(name), text);
		if (binary is not null) {
			Directory.CreateDirectory(Path.GetDirectoryName(agent.File(name, "assets/blob.bin"))!);
			await File.WriteAllBytesAsync(agent.File(name, "assets/blob.bin"), binary);
		}
	}

	internal static async Task SetActionAsync(DeviceSynchronizationIntegrationTests.Fixture fixture, DeploymentTestAgent agent,
		LibraryMutationResponse shared, string action, Skillhold.Contracts.Transport.LocalSkillInventoryItem? local = null) {
		var state = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		var desired = Assert.Single(state.Desired, item => item.SkillId == shared.SkillId);
		await fixture.SendOwnerMutationAsync<DeviceSkillActionRequest, DeploymentSelection>(
			$"/api/devices/{agent.DeviceId:D}/deployment/skills/{shared.SkillId:D}/action",
			new(Guid.NewGuid(), desired.OperationId, action, shared.RevisionId!.Value, local?.RevisionId, local?.SkillId));
	}

	internal static async Task<LocalSkillCommandResponse> CommandAsync(
		DeviceSynchronizationIntegrationTests.Fixture fixture, Guid deviceId,
		DeploymentCoordinator coordinator, LocalSkillCommandRequest request) {
		await coordinator.PollCommandsAsync(CancellationToken.None);
		var waiting = fixture.SendOwnerMutationAsync<LocalSkillCommandRequest, LocalSkillCommandResponse>(
			$"/api/devices/{deviceId:D}/deployment/local-commands", request);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
		while (!waiting.IsCompleted) {
			timeout.Token.ThrowIfCancellationRequested();
			await coordinator.PollCommandsAsync(CancellationToken.None);
			await Task.Delay(20, timeout.Token);
		}
		return await waiting;
	}

	internal static async Task QueueCreateAsync(BackgroundServicePaths paths, string name, string text) {
		var skillId = SkillId.New();
		var snapshot = PortableSkillSnapshot.Create(skillId, RevisionId.New(), name,
			[new PortableSkillFile("SKILL.md", System.Text.Encoding.UTF8.GetBytes(text))]);
		System.IO.Directory.CreateDirectory(Path.GetDirectoryName(paths.StateDatabasePath)!);
		await using var database = new LocalSyncDatabase(paths.StateDatabasePath);
		_ = await database.EnqueueAsync(new LocalOutboxRequest(OperationId.New(), skillId, null, LocalOperationKind.Create, snapshot));
	}

	internal static (BackgroundServicePaths Paths, TargetDiscoveryOptions Options, string Home) IsolatedAgent(string fixtureRoot) {
		var home = Path.Combine(fixtureRoot, "target-home-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(Path.Combine(home, ".codex"));
		Directory.CreateDirectory(Path.Combine(home, ".cursor"));
		Directory.CreateDirectory(Path.Combine(home, ".agents", "skills"));
		var paths = BackgroundServicePaths.Resolve(
			Path.Combine(fixtureRoot, "agent-config-" + Guid.NewGuid().ToString("N")),
			Path.Combine(fixtureRoot, "agent-data-" + Guid.NewGuid().ToString("N")));
		return (paths, new TargetDiscoveryOptions(home), home);
	}

	internal sealed class DeploymentTestAgent : IAsyncDisposable {
		private readonly TargetDiscoveryOptions options;
		private readonly SqliteConnection idleSyncConnection;
		private DeploymentTestAgent(Guid deviceId, BackgroundServicePaths paths, TargetDiscoveryOptions options, string home,
			BackgroundServiceApiClient api) {
			DeviceId = deviceId;
			Paths = paths;
			this.options = options;
			Home = home;
			Api = api;
			Sync = new(paths, api);
			Coordinator = new(paths, api, Sync, options);
			idleSyncConnection = new(new SqliteConnectionStringBuilder {
				DataSource = paths.StateDatabasePath,
				Mode = SqliteOpenMode.ReadWrite,
				Pooling = false,
			}.ToString());
		}
		public Guid DeviceId { get; }
		public BackgroundServicePaths Paths { get; }
		public string Home { get; }
		public BackgroundServiceApiClient Api { get; }
		public BackgroundServiceReconciler Sync { get; private set; }
		public DeploymentCoordinator Coordinator { get; private set; }
		public string Directory(string name) => Path.Combine(Home, ".agents", "skills", name);
		public string File(string name, string relative = "SKILL.md") => Path.Combine(Directory(name), relative);
		public static async Task<DeploymentTestAgent> CreateAsync(DeviceSynchronizationIntegrationTests.Fixture fixture, string name,
			DelegatingHandler? handler = null) {
			var enrolled = await fixture.EnrollAsync(name);
			var (paths, options, home) = IsolatedAgent(fixture.Root);
			System.IO.Directory.Delete(Path.Combine(home, ".codex"));
			System.IO.Directory.Delete(Path.Combine(home, ".cursor"));
			return new(enrolled.DeviceId, paths, options, home, fixture.CreateApi(enrolled.Credential, handler));
		}
		public async Task CycleAsync() {
			await Coordinator.CaptureAsync(CancellationToken.None);
			_ = await Sync.ReconcileAsync(CancellationToken.None);
			if (idleSyncConnection.State == ConnectionState.Closed) {
				// Let the reconciler initialize or reopen the database first. Read the schema
				// to attach to the WAL so it survives the sync store's short-lived connections.
				await idleSyncConnection.OpenAsync();
				await using var command = idleSyncConnection.CreateCommand();
				command.CommandText = "PRAGMA schema_version;";
				await command.ExecuteScalarAsync();
			}
			await Coordinator.ReconcileAsync(CancellationToken.None);
		}
		public async Task RestartAsync() {
			await Sync.DisposeAsync();
			// Restart still crosses the last-connection close boundary.
			await idleSyncConnection.CloseAsync();
			Sync = new(Paths, Api);
			Coordinator = new(Paths, Api, Sync, options);
		}
		public async ValueTask DisposeAsync() {
			try {
				await Sync.DisposeAsync();
			} finally {
				await idleSyncConnection.DisposeAsync();
				Api.Dispose();
			}
		}
	}
}