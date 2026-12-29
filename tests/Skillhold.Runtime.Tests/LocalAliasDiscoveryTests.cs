using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

public sealed class LocalAliasDiscoveryTests {
	[Fact]
	public async Task LegacyManagedCopyIsNotReportedAndItsFilesStayUntouched() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Alias computer");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var original = Path.Combine(home, ".claude", "skills", "personal-original");
		Directory.CreateDirectory(original);
		await File.WriteAllTextAsync(Path.Combine(original, "SKILL.md"), "private original");
		var inventory = new LocalSkillInventory(Path.Combine(paths.DataRoot, "local-only"));
		var found = Assert.Single(inventory.List([new(original, new TargetId("claude-code"), LocalSkillOrigin.PersonalUnmanaged)]));
		var retainedId = SkillId.New();
		var retainedPath = Path.Combine(paths.DataRoot, "local-only", "content", retainedId.ToString(), RevisionId.New().ToString());
		Directory.CreateDirectory(retainedPath);
		await File.WriteAllTextAsync(Path.Combine(retainedPath, "SKILL.md"), "retained private copy");
		var indexPath = Path.Combine(paths.DataRoot, "local-only", "inventory.json");
		var index = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(indexPath))!;
		index["entries"]!["managed:" + retainedId] = System.Text.Json.JsonSerializer.SerializeToNode(new {
			skillId = retainedId.ToString(),
			directory = retainedPath,
			name = "retained copy",
			origin = 3,
			status = 0,
			targets = found.Targets.Select(target => target.Value).ToArray(),
			sourceDiscoveryId = found.SkillId.ToString()
		});
		await File.WriteAllTextAsync(indexPath, index.ToJsonString());
		using var api = fixture.CreateApi(device.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var locals = (await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills;
		Assert.Equal(found.SkillId.Value, Assert.Single(locals).SkillId);
		Assert.Null(Assert.Single(locals).Relationship);
		Assert.Equal("retained private copy", await File.ReadAllTextAsync(Path.Combine(retainedPath, "SKILL.md")));
		Assert.Equal("private original", await File.ReadAllTextAsync(Path.Combine(original, "SKILL.md")));
		Assert.Empty(Directory.GetDirectories(Path.Combine(home, ".agents", "skills")));
	}
}