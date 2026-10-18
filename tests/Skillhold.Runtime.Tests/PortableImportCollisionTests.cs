using Skillhold.Agent;
using Skillhold.Contracts.Transport;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

public sealed class PortableImportCollisionTests {
	[Theory]
	[InlineData("personal-fixture", true)]
	[InlineData("Personal-Fixture", true)]
	[InlineData("personal-fixture", false)]
	[InlineData("Personal-Fixture", false)]
	public async Task PortableNameCollisionComparesWholeFolderWithoutAlternateInstallations(string folder, bool equal) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Portable collision computer");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var original = Path.Combine(home, ".agents", "skills", folder);
		Directory.CreateDirectory(original);
		var bytes = "---\r\nname: personal-fixture\r\ndescription: Synthetic fixture\r\n---\r\nContents\r\n"u8.ToArray();
		await File.WriteAllBytesAsync(Path.Combine(original, "SKILL.md"), bytes);
		await File.WriteAllBytesAsync(Path.Combine(original, "asset.bin"), equal ? [0, 255, 13, 10] : [0, 128]);
		var time = File.GetLastWriteTimeUtc(Path.Combine(original, "SKILL.md"));
		var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>("/api/library/skills",
			new(Guid.NewGuid(), "personal-fixture", [new("SKILL.md", Convert.ToBase64String(bytes)), new("asset.bin", Convert.ToBase64String([0, 255, 13, 10]))]));
		using var api = fixture.CreateApi(device.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var state = await api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal(equal ? "applied" : "conflict", Assert.Single(state.Observed, o => o.SkillId == created.SkillId).Status);
		Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(original, "SKILL.md")));
		Assert.Equal(equal ? new byte[] { 0, 255, 13, 10 } : [0, 128], await File.ReadAllBytesAsync(Path.Combine(original, "asset.bin")));
		Assert.Equal(time, File.GetLastWriteTimeUtc(Path.Combine(original, "SKILL.md")));
		Assert.Single(Directory.GetDirectories(Path.Combine(home, ".agents", "skills")));
	}

	[Theory]
	[InlineData(".claude")]
	[InlineData(".cursor")]
	[InlineData(".config/opencode")]
	[InlineData(".codex")]
	public async Task PersonalDiscoveryOutsideDestinationDoesNotInstallOrDuplicateFiles(string root) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Discovery computer");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var original = Path.Combine(home, root.Replace('/', Path.DirectorySeparatorChar), "skills", "personal");
		Directory.CreateDirectory(original);
		await File.WriteAllBytesAsync(Path.Combine(original, "SKILL.md"), "private\r\n"u8.ToArray());
		using var api = fixture.CreateApi(device.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var local = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		Assert.Equal("personal", local.Kind);
		Assert.Equal(original, local.Location);
		Assert.Empty(Directory.GetDirectories(Path.Combine(home, ".agents", "skills")));
		Assert.Equal("private\r\n"u8.ToArray(), await File.ReadAllBytesAsync(Path.Combine(original, "SKILL.md")));
		Assert.Empty(Directory.GetFiles(paths.SharedRoot, "SKILL.md", SearchOption.AllDirectories));
	}
}