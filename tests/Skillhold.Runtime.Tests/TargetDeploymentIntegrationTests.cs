using System.Net.Http.Json;
using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts.Transport;

namespace Skillhold.Runtime.Tests;

public sealed class TargetDeploymentIntegrationTests
{
    [Theory]
    [InlineData("codex", ".agents", "skills")]
    [InlineData("claude-code", ".claude", "skills")]
    [InlineData("cursor", ".cursor", "skills")]
    [InlineData("opencode", ".config/opencode", "skills")]
    public async Task AllTargetsReceiveCompleteSkillWithMatchingFrontmatterDirectory(string target, string config, string subdirectory)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Target deployment fixture");
        var home = Path.Combine(fixture.Root, "home");
        var root = Path.Combine(home, config.Replace('/', Path.DirectorySeparatorChar), subdirectory);
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(Path.Combine(home, ".codex"));
        var original = Path.Combine(root, "unmanaged-fixture");
        Directory.CreateDirectory(original);
        await File.WriteAllTextAsync(Path.Combine(original, "SKILL.md"), "unmanaged bytes");
        var content = "---\nname: portable-fixture\ndescription: Synthetic portable skill.\n---\nFixture";
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills", new(Guid.NewGuid(), "Display name", [
                new("SKILL.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(content))),
                new("assets/data.bin", Convert.ToBase64String([0, 255, 1, 128]))]));
        var paths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "config"), Path.Combine(fixture.Root, "data"));
        using var api = fixture.CreateApi(device.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        await sync.ReconcileAsync(CancellationToken.None);
        var coordinator = new DeploymentCoordinator(paths, api, sync, new TargetDiscoveryOptions(home));
        await coordinator.CaptureAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        var selected = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{device.DeviceId:D}/deployment/targets/{target}/skills/{created.SkillId:D}",
            new(Guid.NewGuid(), null, "shared", true, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        var status = await api.GetDeploymentsAsync(CancellationToken.None);
        Assert.Equal("applied", Assert.Single(status.Observed).Status);
        var installed = Path.Combine(root, "portable-fixture");
        Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(installed, "SKILL.md")));
        Assert.Equal(new byte[] { 0, 255, 1, 128 }, await File.ReadAllBytesAsync(Path.Combine(installed, "assets", "data.bin")));
        await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(
            $"/api/devices/{device.DeviceId:D}/deployment/targets/{target}/skills/{created.SkillId:D}",
            new(Guid.NewGuid(), selected.OperationId, "shared", false, "copy"));
        await coordinator.ReconcileAsync(CancellationToken.None);
        Assert.False(Directory.Exists(installed));
        Assert.Equal("unmanaged bytes", await File.ReadAllTextAsync(Path.Combine(original, "SKILL.md")));
    }
}
