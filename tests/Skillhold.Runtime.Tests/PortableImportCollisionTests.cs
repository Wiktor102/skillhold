using Skillhold.Agent;
using Skillhold.Contracts.Transport;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

public sealed class PortableImportCollisionTests {
	[Theory]
	[InlineData("codex", ".agents", false, "personal-fixture")]
	[InlineData("claude-code", ".claude", false, "personal-fixture")]
	[InlineData("cursor", ".cursor", false, "personal-fixture")]
	[InlineData("opencode", ".config/opencode", false, "personal-fixture")]
	[InlineData("codex", ".agents", true, "personal-fixture")]
	[InlineData("codex", ".agents", false, "Personal-Fixture")]
	[InlineData("claude-code", ".claude", false, "Personal-Fixture")]
	[InlineData("cursor", ".cursor", false, "Personal-Fixture")]
	[InlineData("opencode", ".config/opencode", false, "Personal-Fixture")]
	[InlineData("codex", ".agents", true, "Personal-Fixture")]
	public async Task ImportedFrontmatterPreservesOriginalAndUsesSafeStableDestination(
		string target, string targetHome, bool occupiedManagedDestination, string originalName) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var enrolled = await fixture.EnrollAsync("Imported frontmatter device");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var root = Path.Combine(home, targetHome.Replace('/', Path.DirectorySeparatorChar), "skills");
		var original = Path.Combine(root, originalName);
		Directory.CreateDirectory(original);
		var bytes = System.Text.Encoding.UTF8.GetBytes(
			"---\r\nname: personal-fixture\r\ndescription: Synthetic personal fixture\r\n---\r\nOriginal bytes\r\n");
		var binary = new byte[] { 0, 255, 13, 10 };
		await File.WriteAllBytesAsync(Path.Combine(original, "SKILL.md"), bytes);
		await File.WriteAllBytesAsync(Path.Combine(original, "asset.bin"), binary);
		using var api = fixture.CreateApi(enrolled.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var discovered = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		var imported = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
			new(Guid.NewGuid(), "import", discovered.SkillId, discovered.RevisionId));
		Assert.Equal("ok", imported.Status);
		var managedId = imported.SkillId!.Value;
		var destination = Path.Combine(root, $"skillhold-{managedId:N}");
		if (occupiedManagedDestination) {
			Directory.CreateDirectory(destination);
			await File.WriteAllTextAsync(Path.Combine(destination, "SKILL.md"), "Unrelated unmanaged bytes");
		}
		await coordinator.ReconcileAsync(CancellationToken.None);
		var enabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
			$"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
			new(Guid.NewGuid(), null, "local-only", true, "copy"));
		await coordinator.ReconcileAsync(CancellationToken.None);
		var observation = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed);
		Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(original, "SKILL.md")));
		Assert.Equal(binary, await File.ReadAllBytesAsync(Path.Combine(original, "asset.bin")));
		if (target == "opencode" || occupiedManagedDestination) {
			Assert.Equal(target == "opencode" ? "pending" : "failed", observation.Status);
			Assert.Equal(target == "opencode" ? "imported_original_name_collision" : "deployment_unavailable",
				observation.ErrorCode);
			if (occupiedManagedDestination)
				Assert.Equal("Unrelated unmanaged bytes", await File.ReadAllTextAsync(Path.Combine(destination, "SKILL.md")));
			else Assert.False(Directory.Exists(destination));
		} else {
			Assert.Equal("applied", observation.Status);
			Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(destination, "SKILL.md")));
			Assert.Equal(binary, await File.ReadAllBytesAsync(Path.Combine(destination, "asset.bin")));
			coordinator = new DeploymentCoordinator(paths, api, sync, options);
			await coordinator.ReconcileAsync(CancellationToken.None);
			Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(destination, "SKILL.md")));
		}
		var disabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
			$"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
			new(Guid.NewGuid(), enabled.OperationId, "local-only", false, "copy"));
		await coordinator.ReconcileAsync(CancellationToken.None);
		observation = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed);
		Assert.Equal("coupled", observation.Status);
		Assert.Equal("unmanaged_original_remains", observation.ErrorCode);
		Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(original, "SKILL.md")));
		if (!occupiedManagedDestination) Assert.False(Directory.Exists(destination));
		if (!occupiedManagedDestination) {
			// OpenCode can use its required native name once the owner removes the collision.
			// Other providers retain the alternate destination even after the original disappears.
			Directory.Delete(original, recursive: true);
			var reenabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
				$"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
				new(Guid.NewGuid(), disabled.OperationId, "local-only", true, "copy"));
			coordinator = new DeploymentCoordinator(paths, api, sync, options);
			await coordinator.ReconcileAsync(CancellationToken.None);
			Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
			var reappliedDestination = target == "opencode" ? Path.Combine(root, "personal-fixture") : destination;
			Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(reappliedDestination, "SKILL.md")));
			Assert.Equal(binary, await File.ReadAllBytesAsync(Path.Combine(reappliedDestination, "asset.bin")));
			if (target != "opencode") Assert.False(Directory.Exists(original));
			coordinator = new DeploymentCoordinator(paths, api, sync, options);
			await coordinator.ReconcileAsync(CancellationToken.None);
			Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
			var redisabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
				$"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
				new(Guid.NewGuid(), reenabled.OperationId, "local-only", false, "copy"));
			await coordinator.ReconcileAsync(CancellationToken.None);
			Assert.Equal("disabled", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
			Assert.False(Directory.Exists(reappliedDestination));
			_ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
				$"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{managedId:D}",
				new(Guid.NewGuid(), redisabled.OperationId, "local-only", true, "copy"));
			await coordinator.ReconcileAsync(CancellationToken.None);
			Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
			Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(reappliedDestination, "SKILL.md")));
		}
	}

	[Theory]
	[InlineData("codex", ".Agents", "Personal-Fixture")]
	[InlineData("cursor", ".cursor", "Personal-Fixture")]
	[InlineData("opencode", ".config/opencode", "Personal-Fixture")]
	[InlineData("cursor", ".cursor", "personal-fixture")]
	[InlineData("opencode", ".config/opencode", "personal-fixture")]
	public async Task ImportedSkillUsesNativeNameInDifferentTargetRoot(string target, string targetHome, string originalName) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var enrolled = await fixture.EnrollAsync("Other target import device");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var targetRoot = Path.Combine(home, targetHome.Replace('/', Path.DirectorySeparatorChar), "skills");
		Directory.CreateDirectory(targetRoot);
		if (target == "codex")
			options = options with {
				TargetRootOverrides = new Dictionary<string, string> { [target] = targetRoot },
				AdditionalConsumedRoots = new Dictionary<string, IReadOnlyList<string>> { [target] = [targetRoot] }
			};
		var original = Path.Combine(home, ".agents", "skills", originalName);
		Directory.CreateDirectory(original);
		var bytes = "---\nname: personal-fixture\ndescription: Synthetic fixture\n---\nOriginal\n"u8.ToArray();
		await File.WriteAllBytesAsync(Path.Combine(original, "SKILL.md"), bytes);
		using var api = fixture.CreateApi(enrolled.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var discovered = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		var imported = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
			new(Guid.NewGuid(), "import", discovered.SkillId, discovered.RevisionId));
		await coordinator.ReconcileAsync(CancellationToken.None);
		_ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
			$"/api/devices/{enrolled.DeviceId:D}/deployment/targets/{target}/skills/{imported.SkillId:D}",
			new(Guid.NewGuid(), null, "local-only", true, "copy"));
		await coordinator.ReconcileAsync(CancellationToken.None);
		Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		var fallbackName = $"skillhold-{imported.SkillId:N}";
		var usesFallback = target == "codex" && OperatingSystem.IsWindows();
		var destination = Path.Combine(targetRoot, usesFallback ? fallbackName : "personal-fixture");
		Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(destination, "SKILL.md")));
		Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(original, "SKILL.md")));
		Assert.Equal(usesFallback, Directory.Exists(Path.Combine(targetRoot, fallbackName)));
	}
}