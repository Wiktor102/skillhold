using System.Text.Json;
using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class DeploymentDestinationConfigurationTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("clean")]
    [InlineData("dirty")]
    [InlineData("unmanaged")]
    public async Task RestartUsesChangedVerifiedRootWithoutChangingSelection(string condition)
    {
        await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
        var enrolled = await fixture.EnrollAsync("Destination fixture device");
        var home = Path.Combine(fixture.Root, "target-home");
        var firstRoot = Path.Combine(home, ".agents", "skills");
        var secondRoot = Path.Combine(home, "configured-skills");
        Directory.CreateDirectory(firstRoot);
        Directory.CreateDirectory(secondRoot);
        var paths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "agent-config"),
            Path.Combine(fixture.Root, "agent-data"));
        var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
            "/api/library/skills", new(Guid.NewGuid(), "Destination fixture",
                [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
        using var api = fixture.CreateApi(enrolled.Credential);
        await using var sync = new BackgroundServiceReconciler(paths, api);
        _ = await sync.ReconcileAsync(CancellationToken.None);
        var endpoint = $"/api/devices/{enrolled.DeviceId:D}/deployment/targets/codex/skills/{created.SkillId:D}";
        var enabled = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(endpoint,
            new(Guid.NewGuid(), null, "shared", true, "copy"));
        await ConfigureAsync(firstRoot);
        var coordinator = new DeploymentCoordinator(paths, api, sync);
        await coordinator.ReconcileAsync(CancellationToken.None);
        Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
        var engine = new OwnedDeploymentEngine(Path.Combine(paths.StateRoot, "deployments"));
        var originalOperation = Assert.Single(await engine.ListAsync()).OperationId;
        var name = $"skillhold-{created.SkillId:N}";
        var first = Path.Combine(firstRoot, name, "SKILL.md");
        var second = Path.Combine(secondRoot, name, "SKILL.md");
        if (condition == "dirty") await File.WriteAllTextAsync(first, "old copy edit");
        if (condition == "unmanaged")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(second)!);
            await File.WriteAllTextAsync(second, "unmanaged entry");
        }
        await ConfigureAsync(secondRoot);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            coordinator = new DeploymentCoordinator(paths, api, sync);
            await coordinator.ReconcileAsync(CancellationToken.None);
            await coordinator.ReconcileAsync(CancellationToken.None);
            var state = await api.GetDeploymentsAsync(CancellationToken.None);
            Assert.Equal(enabled.OperationId, Assert.Single(state.Desired).OperationId);
            var observed = Assert.Single(state.Observed);
            Assert.Equal(condition == "clean" ? "applied" : condition == "dirty" ? "conflict" : "failed", observed.Status);
            Assert.Equal(created.RevisionId, observed.AppliedRevisionId);
        }
        if (condition == "clean")
        {
            Assert.False(File.Exists(first));
            Assert.Equal("base", await File.ReadAllTextAsync(second));
            var movedOperation = Assert.Single(await engine.ListAsync()).OperationId;
            Assert.NotEqual(originalOperation, movedOperation);
            // Equivalent configured spelling must retain the same deterministic operation.
            await ConfigureAsync(Path.Combine(secondRoot, ".") + Path.DirectorySeparatorChar);
            coordinator = new DeploymentCoordinator(paths, api, sync);
            await coordinator.ReconcileAsync(CancellationToken.None);
            Assert.Equal("applied", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
            Assert.Equal(movedOperation, Assert.Single(await engine.ListAsync()).OperationId);
            await File.WriteAllTextAsync(second, "new copy edit");
            coordinator = new DeploymentCoordinator(paths, api, sync);
            await coordinator.ReconcileAsync(CancellationToken.None);
            Assert.Equal("conflict", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
        }
        else
        {
            Assert.Equal(condition == "dirty" ? "old copy edit" : "base", await File.ReadAllTextAsync(first));
            if (condition == "unmanaged") Assert.Equal("unmanaged entry", await File.ReadAllTextAsync(second));
            else Assert.False(File.Exists(second));
        }
        _ = await fixture.SendOwnerMutationAsync<SetDeploymentRequest, DeploymentSelection>(endpoint,
            new(Guid.NewGuid(), enabled.OperationId, "shared", false, "copy"));
        coordinator = new DeploymentCoordinator(paths, api, sync);
        await coordinator.ReconcileAsync(CancellationToken.None);
        await coordinator.ReconcileAsync(CancellationToken.None);
        var disabled = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed);
        Assert.Equal("disabled", disabled.Status);
        Assert.False(File.Exists(first));
        if (condition != "unmanaged")
        {
            Assert.False(File.Exists(second));
            var retainedFiles = Directory.EnumerateFiles(home, "SKILL.md", SearchOption.AllDirectories);
            Assert.Contains(retainedFiles, file => File.ReadAllText(file) ==
                (condition == "clean" ? "new copy edit" : "old copy edit"));
        }
        if (condition == "unmanaged")
        {
            Assert.False(File.Exists(first));
            Assert.Equal("unmanaged entry", await File.ReadAllTextAsync(second));
        }

        async Task ConfigureAsync(string root)
        {
            Directory.CreateDirectory(paths.ConfigRoot);
            var options = new TargetDiscoveryOptions(home, TargetRootOverrides: new Dictionary<string, string> { ["codex"] = root },
                AdditionalConsumedRoots: new Dictionary<string, IReadOnlyList<string>> { ["codex"] = [secondRoot] });
            await File.WriteAllTextAsync(Path.Combine(paths.ConfigRoot, "targets.json"),
                JsonSerializer.Serialize(options, Json));
        }
    }
}
