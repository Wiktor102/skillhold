using System.Text.Json.Nodes;
using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

public sealed class SkillLibraryMigrationTests {
	[Fact]
	public async Task UnsafeLegacyLinkParentBlocksCacheUpdatesUntilItCanBeDetachedSafely() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Legacy link safety");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		using var api = fixture.CreateApi(device.Credential);
		var shared = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>("/api/library/skills",
			new(Guid.NewGuid(), "legacy-link", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))]));
		await using var sync = new BackgroundServiceReconciler(paths, api);
		await sync.ReconcileAsync(CancellationToken.None);
		var state = Assert.Single(await sync.ListSkillStatesAsync(CancellationToken.None));
		var snapshot = await new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots")).ReadAsync(state.SkillId, state.AppliedRevisionId!.Value);
		var engine = new OwnedDeploymentEngine(Path.Combine(paths.StateRoot, "deployments"));
		var root = Path.Combine(home, ".claude", "skills");
		var legacy = (await engine.ApplyAsync(new(new TargetId("claude-code"), state.SkillId, OperationId.New(), root, "legacy-link", true, state.WorkingDirectory, snapshot, true))).Deployment!;
		Directory.Move(root, root + "-original");
		Directory.CreateSymbolicLink(root, root + "-original");
		await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>($"/api/library/skills/{shared.SkillId:D}/revisions",
			new(Guid.NewGuid(), shared.RevisionId!.Value, "legacy-link", [new("SKILL.md", Convert.ToBase64String("updated"u8.ToArray()))]));
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await Assert.ThrowsAnyAsync<IOException>(() => coordinator.CaptureAsync(CancellationToken.None));
		Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(legacy.Path, "SKILL.md")));
		Assert.Equal(shared.RevisionId, Assert.Single(await sync.ListSkillStatesAsync(CancellationToken.None)).AppliedRevisionId!.Value.Value);
		Directory.Delete(root);
		Directory.Move(root + "-original", root);
		await coordinator.CaptureAsync(CancellationToken.None);
		await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		Assert.Null(new DirectoryInfo(legacy.Path).LinkTarget);
		Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(legacy.Path, "SKILL.md")));
		Assert.Equal("updated", await File.ReadAllTextAsync(Path.Combine(home, ".agents", "skills", "legacy-link", "SKILL.md")));
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	public async Task LegacySharedDestinationTransfersOwnershipWithoutDuplicateInstallations(bool link, bool dirty) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Legacy shared computer");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		using var api = fixture.CreateApi(device.Credential);
		var shared = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>("/api/library/skills",
			new(Guid.NewGuid(), "legacy-shared", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))]));
		await using var sync = new BackgroundServiceReconciler(paths, api);
		await sync.ReconcileAsync(CancellationToken.None);
		var state = Assert.Single(await sync.ListSkillStatesAsync(CancellationToken.None));
		var snapshot = await new LocalSnapshotStore(Path.Combine(paths.StateRoot, "snapshots")).ReadAsync(state.SkillId, state.AppliedRevisionId!.Value);
		var engine = new OwnedDeploymentEngine(Path.Combine(paths.StateRoot, "deployments"));
		var root = Path.Combine(home, ".agents", "skills");
		var legacy = await engine.ApplyAsync(new(new TargetId("codex"), state.SkillId, OperationId.New(), root, "skillhold-legacy", true, state.WorkingDirectory, snapshot, link));
		if (dirty) await File.WriteAllTextAsync(Path.Combine(legacy.Deployment!.Path, "SKILL.md"), "offline legacy edit");
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		Assert.Equal(Path.Combine(root, "legacy-shared"), Assert.Single(Directory.GetDirectories(root)));
		Assert.Equal(dirty ? "offline legacy edit" : "base", await File.ReadAllTextAsync(Path.Combine(root, "legacy-shared", "SKILL.md")));
		Assert.Equal("agents", Assert.Single(await engine.ListAsync()).TargetId.Value);
		Assert.Equal(DeploymentMode.Copy, Assert.Single(await engine.ListAsync()).Mode);
		Assert.Empty(await sync.ListPendingAsync(CancellationToken.None));
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public async Task ProvenanceHidesOnlyEqualLegacyCopiesAndConnectsOldPromotions(bool different, bool promoted) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Legacy identity computer");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var original = Path.Combine(home, ".claude", "skills", "legacy-personal");
		Directory.CreateDirectory(original);
		await File.WriteAllTextAsync(Path.Combine(original, "SKILL.md"), "private original");
		var inventory = new LocalSkillInventory(Path.Combine(paths.DataRoot, "local-only"));
		var found = Assert.Single(inventory.List([new(original, new TargetId("claude-code"), LocalSkillOrigin.PersonalUnmanaged)]));
		var imported = inventory.Import(found.SkillId, found.RevisionId!.Value, OperationId.New());
		if (different) imported = inventory.Edit(imported.SkillId, imported.RevisionId!.Value, OperationId.New(),
			PortableSkillSnapshot.Create(imported.SkillId, RevisionId.New(), "legacy-personal", [new("SKILL.md", "different private copy"u8.ToArray())], SkillScope.LocalOnly));
		Guid? sharedId = null;
		if (promoted) {
			var shared = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>("/api/library/skills",
				new(Guid.NewGuid(), "legacy-personal", [new("SKILL.md", Convert.ToBase64String("private original"u8.ToArray()))]));
			sharedId = shared.SkillId;
			var indexPath = Path.Combine(paths.DataRoot, "local-only", "inventory.json");
			var index = JsonNode.Parse(await File.ReadAllTextAsync(indexPath))!;
			index["operations"]![Guid.NewGuid().ToString("D")] = new JsonObject {
				["signature"] = $"promote:{imported.SkillId}:{imported.RevisionId}",
				["resultSkillId"] = shared.SkillId.ToString("D"),
				["resultRevisionId"] = Guid.NewGuid().ToString("D"),
				["resultName"] = "legacy-personal"
			};
			await File.WriteAllTextAsync(indexPath, index.ToJsonString());
		}
		using var api = fixture.CreateApi(device.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var locals = (await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills;
		var retained = Assert.Single(locals, l => l.SkillId == imported.SkillId.Value);
		Assert.Equal(promoted ? "source" : different ? null : "alias", retained.Relationship);
		Assert.Equal(sharedId, retained.SharedSkillId);
		Assert.Equal("private original", await File.ReadAllTextAsync(Path.Combine(original, "SKILL.md")));
		if (promoted) Assert.All(locals, l => Assert.Equal(sharedId, l.SharedSkillId));
		else Assert.Empty(Directory.GetDirectories(Path.Combine(home, ".agents", "skills")));
	}
}