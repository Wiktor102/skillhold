using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts.Transport;

namespace Skillhold.Runtime.Tests;

internal static class ImportDeploymentTestSupport {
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
}