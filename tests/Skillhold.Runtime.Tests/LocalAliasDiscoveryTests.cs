using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.SyncCore;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

public sealed class LocalAliasDiscoveryTests {
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ImportedPersonalCopyIsAnAliasOnlyWhileEqual(bool different) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Alias computer");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var original = Path.Combine(home, ".claude", "skills", "personal-original");
		Directory.CreateDirectory(original);
		await File.WriteAllTextAsync(Path.Combine(original, "SKILL.md"), "private original");
		var inventory = new LocalSkillInventory(Path.Combine(paths.DataRoot, "local-only"));
		var found = Assert.Single(inventory.List([new(original, new TargetId("claude-code"), LocalSkillOrigin.PersonalUnmanaged)]));
		var imported = inventory.Import(found.SkillId, found.RevisionId!.Value, OperationId.New());
		if (different) imported = inventory.Edit(imported.SkillId, imported.RevisionId!.Value, OperationId.New(),
			PortableSkillSnapshot.Create(imported.SkillId, RevisionId.New(), "personal-original", [new("SKILL.md", "different private copy"u8.ToArray())], SkillScope.LocalOnly));
		using var api = fixture.CreateApi(device.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var locals = (await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills;
		var retained = Assert.Single(locals, l => l.SkillId == imported.SkillId.Value);
		Assert.Equal(different ? null : "alias", retained.Relationship);
		Assert.Null(retained.SharedSkillId);
		Assert.Equal("private original", await File.ReadAllTextAsync(Path.Combine(original, "SKILL.md")));
		Assert.Empty(Directory.GetDirectories(Path.Combine(home, ".agents", "skills")));
	}
}