using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class PortableImportCollisionTests
{
    [Theory]
    [InlineData("codex", ".agents", false)]
    [InlineData("claude-code", ".claude", false)]
    [InlineData("cursor", ".cursor", false)]
    [InlineData("opencode", ".config/opencode", false)]
    [InlineData("codex", ".agents", true)]
    public async Task CaseVariantImportPreservesOriginalAndUsesSafeStableDestination(
        string target, string targetHome, bool occupiedManagedDestination)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Imported frontmatter device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var root = Path.Combine(home, targetHome.Replace('/', Path.DirectorySeparatorChar), "skills");
        var original = Path.Combine(root, "Personal-Fixture");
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
        if (occupiedManagedDestination)
        {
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
        if (target == "opencode" || occupiedManagedDestination)
        {
            Assert.Equal(target == "opencode" ? "pending" : "failed", observation.Status);
            Assert.Equal(target == "opencode" ? "imported_original_name_collision" : "deployment_unavailable",
                observation.ErrorCode);
            if (occupiedManagedDestination)
                Assert.Equal("Unrelated unmanaged bytes", await File.ReadAllTextAsync(Path.Combine(destination, "SKILL.md")));
            else Assert.False(Directory.Exists(destination));
        }
        else
        {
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
        if (!occupiedManagedDestination)
        {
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
    [InlineData("codex", ".Agents")]
    [InlineData("cursor", ".cursor")]
    [InlineData("opencode", ".config/opencode")]
    public async Task CaseVariantImportUsesNativeNameInDifferentTargetRoot(string target, string targetHome)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Other target import device");
        var (paths, options, home) = IsolatedAgent(fixture.Root);
        var targetRoot = Path.Combine(home, targetHome.Replace('/', Path.DirectorySeparatorChar), "skills");
        Directory.CreateDirectory(targetRoot);
        if (target == "codex")
            options = options with
            {
                TargetRootOverrides = new Dictionary<string, string> { [target] = targetRoot },
                AdditionalConsumedRoots = new Dictionary<string, IReadOnlyList<string>> { [target] = [targetRoot] }
            };
        var original = Path.Combine(home, ".agents", "skills", "Personal-Fixture");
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

    private static async Task<LocalSkillCommandResponse> CommandAsync(
        DeviceSynchronizationIntegrationTests.Fixture fixture, Guid deviceId,
        DeploymentCoordinator coordinator, LocalSkillCommandRequest request)
    {
        await coordinator.PollCommandsAsync(CancellationToken.None);
        var waiting = fixture.SendOwnerMutationAsync<LocalSkillCommandRequest, LocalSkillCommandResponse>(
            $"/api/devices/{deviceId:D}/deployment/local-commands", request);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!waiting.IsCompleted)
        {
            timeout.Token.ThrowIfCancellationRequested();
            await coordinator.PollCommandsAsync(CancellationToken.None);
            await Task.Delay(20, timeout.Token);
        }
        return await waiting;
    }

    private static (BackgroundServicePaths Paths, TargetDiscoveryOptions Options, string Home) IsolatedAgent(string fixtureRoot)
    {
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
