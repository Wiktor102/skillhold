using System.Net.Http.Json;
using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts.Transport;

namespace Skillhold.Runtime.Tests;

public sealed class TargetDeploymentIntegrationTests {
	[Theory]
	[InlineData(null)]
	[InlineData(".claude")]
	[InlineData(".cursor")]
	[InlineData(".config/opencode")]
	public async Task AutomaticAgentsDestinationWorksWithoutProviderAndLeavesOtherPersonalRootsUntouched(string? provider) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Automatic deployment fixture");
		var home = Path.Combine(fixture.Root, "home");
		Directory.CreateDirectory(home);
		string? original = null;
		if (provider is not null) {
			original = Path.Combine(home, provider.Replace('/', Path.DirectorySeparatorChar), "skills", "unmanaged-fixture", "SKILL.md");
			Directory.CreateDirectory(Path.GetDirectoryName(original)!);
			await File.WriteAllTextAsync(original, "unmanaged bytes");
		}
		var content = "---\nname: portable-fixture\ndescription: Synthetic portable skill.\n---\nFixture";
		var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills", new(Guid.NewGuid(), "portable-fixture", [
				new("SKILL.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(content))),
				new("assets/data.bin", Convert.ToBase64String([0, 255, 1, 128]))]));
		var paths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "config"), Path.Combine(fixture.Root, "data"));
		using var api = fixture.CreateApi(device.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		await sync.ReconcileAsync(CancellationToken.None);
		var coordinator = new DeploymentCoordinator(paths, api, sync, new TargetDiscoveryOptions(home));
		await coordinator.CaptureAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var status = await api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("agents", Assert.Single(status.Targets).TargetId);
		var observed = Assert.Single(status.Observed);
		Assert.Equal("agents", observed.TargetId);
		Assert.Equal("applied", observed.Status);
		var installed = Path.Combine(home, ".agents", "skills", "portable-fixture");
		Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(installed, "SKILL.md")));
		Assert.Equal(new byte[] { 0, 255, 1, 128 }, await File.ReadAllBytesAsync(Path.Combine(installed, "assets", "data.bin")));
		Assert.DoesNotContain(status.LocalSkills, item => item.Location == installed);
		if (original is not null) {
			Assert.Equal("unmanaged bytes", await File.ReadAllTextAsync(original));
			Assert.Contains(status.LocalSkills, item => item.Location == Path.GetDirectoryName(original) && item.Kind == "personal");
		}
		await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/delete", new(Guid.NewGuid(), created.RevisionId!.Value));
		await coordinator.CaptureAsync(CancellationToken.None);
		await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		Assert.False(Directory.Exists(installed));
		if (original is not null) Assert.Equal("unmanaged bytes", await File.ReadAllTextAsync(original));
	}
}