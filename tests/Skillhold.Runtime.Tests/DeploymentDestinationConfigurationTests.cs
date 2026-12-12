using System.Text.Json;
using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class DeploymentDestinationConfigurationTests {
	private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

	[Fact]
	public async Task RestartIgnoresProviderDestinationOverridesAndLeavesConfiguredRootsUntouched() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var enrolled = await fixture.EnrollAsync("Destination fixture device");
		var home = Path.Combine(fixture.Root, "target-home");
		var otherRoot = Path.Combine(home, "other-configured-skills");
		var configuredRoot = Path.Combine(home, "configured-skills");
		Directory.CreateDirectory(otherRoot);
		Directory.CreateDirectory(configuredRoot);
		var paths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "agent-config"), Path.Combine(fixture.Root, "agent-data"));
		var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills", new(Guid.NewGuid(), "destination-fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))]));
		using var api = fixture.CreateApi(enrolled.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		await sync.ReconcileAsync(CancellationToken.None);
		var unmanagedFile = Path.Combine(configuredRoot, "destination-fixture", "SKILL.md");
		Directory.CreateDirectory(Path.GetDirectoryName(unmanagedFile)!);
		await File.WriteAllTextAsync(unmanagedFile, "unmanaged configured entry");
		await ConfigureAsync(configuredRoot);
		var coordinator = new DeploymentCoordinator(paths, api, sync);
		await coordinator.CaptureAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var desired = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Desired);
		var engine = new OwnedDeploymentEngine(Path.Combine(paths.StateRoot, "deployments"));
		var automatic = Assert.Single(await engine.ListAsync());
		Assert.Equal("agents", automatic.TargetId.Value);
		Assert.Equal(Path.Combine(home, ".agents", "skills", "destination-fixture"), automatic.Path);
		Assert.Empty(await sync.ListPendingAsync(CancellationToken.None));
		var newer = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/revisions", new(Guid.NewGuid(), created.RevisionId!.Value, "destination-fixture", [new("SKILL.md", Convert.ToBase64String("new shared bytes"u8.ToArray()))]));
		await sync.ReconcileAsync(CancellationToken.None);
		foreach (var root in new[] { otherRoot, Path.Combine(configuredRoot, ".") + Path.DirectorySeparatorChar }) {
			await ConfigureAsync(root);
			coordinator = new DeploymentCoordinator(paths, api, sync);
			await coordinator.CaptureAsync(CancellationToken.None);
			await coordinator.ReconcileAsync(CancellationToken.None);
			var deployments = await api.GetDeploymentsAsync(CancellationToken.None);
			Assert.Equal(desired.OperationId, Assert.Single(deployments.Desired).OperationId);
			Assert.Equal(newer.RevisionId, Assert.Single(deployments.Observed).AppliedRevisionId);
			Assert.Equal("new shared bytes", await File.ReadAllTextAsync(Path.Combine(automatic.Path, "SKILL.md")));
			Assert.Empty(Directory.GetFileSystemEntries(otherRoot));
			Assert.Equal("unmanaged configured entry", await File.ReadAllTextAsync(unmanagedFile));
			Assert.Equal("agents", Assert.Single(await engine.ListAsync()).TargetId.Value);
		}
		async Task ConfigureAsync(string root) {
			Directory.CreateDirectory(paths.ConfigRoot);
			await File.WriteAllTextAsync(Path.Combine(paths.ConfigRoot, "targets.json"), JsonSerializer.Serialize(
				new TargetDiscoveryOptions(home, TargetRootOverrides: new Dictionary<string, string> { ["codex"] = root },
					AdditionalConsumedRoots: new Dictionary<string, IReadOnlyList<string>> { ["codex"] = [otherRoot, configuredRoot] }), Json));
		}
	}
}