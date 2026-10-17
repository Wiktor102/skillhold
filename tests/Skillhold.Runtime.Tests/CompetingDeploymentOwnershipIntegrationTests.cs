using Skillhold.Agent;
using Skillhold.AgentAdapters;
using Skillhold.Contracts.Transport;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

public sealed class CompetingDeploymentOwnershipIntegrationTests {
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task KeepLocalOnCompetingIdentityProtectsFolderAcrossRestartAndEqualSharedUpdates(bool legacyPolicy) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		LibraryFileInput[] Files(string text) => [new("SKILL.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text)))];
		var first = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills", new(Guid.NewGuid(), "same-name", Files("shared original")));
		var second = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills", new(Guid.NewGuid(), "same-name", Files("shared original")));
		var enrolled = await fixture.EnrollAsync("Synthetic competing identities");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		using var api = fixture.CreateApi(enrolled.Credential);
		var file = Path.Combine(home, ".agents", "skills", "same-name", "SKILL.md");
		async Task CycleAsync() {
			await using var sync = new BackgroundServiceReconciler(paths, api);
			var coordinator = new DeploymentCoordinator(paths, api, sync, options);
			await coordinator.CaptureAsync(CancellationToken.None);
			await sync.ReconcileAsync(CancellationToken.None);
			await coordinator.ReconcileAsync(CancellationToken.None);
		}
		await CycleAsync();
		var state = await api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Single(state.Observed, item => item.Status == "applied");
		var blocked = Assert.Single(state.Observed, item => item.Status == "conflict");
		var selection = Assert.Single(state.Desired, item => item.SkillId == blocked.SkillId);
		var revision = blocked.SkillId == first.SkillId ? first.RevisionId!.Value : second.RevisionId!.Value;
		await fixture.SendOwnerMutationAsync<DeviceSkillActionRequest, DeploymentSelection>(
			$"/api/devices/{enrolled.DeviceId:D}/deployment/skills/{blocked.SkillId:D}/action",
			new(Guid.NewGuid(), selection.OperationId, "keep-local", revision));
		await CycleAsync();
		if (legacyPolicy) {
			var policyPath = Path.Combine(paths.StateRoot, "deployment-observation-sequence.policies.json");
			var policy = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(policyPath))!.AsObject();
			Assert.True(policy["completed"]!.AsObject().ContainsKey(blocked.SkillId.ToString("D")));
			Assert.True(policy.Remove("localExceptionPaths"));
			await File.WriteAllTextAsync(policyPath, policy.ToJsonString());
		}
		await File.WriteAllTextAsync(file, "private edit");
		await CycleAsync();
		await CycleAsync();
		foreach (var skill in new[] { first, second }) {
			Assert.Equal("shared original", await fixture.Client.GetStringAsync($"/api/library/skills/{skill.SkillId:D}/files/SKILL.md"));
		}
		foreach (var skill in new[] { first, second }) {
			await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
				$"/api/library/skills/{skill.SkillId:D}/revisions",
				new(Guid.NewGuid(), skill.RevisionId!.Value, "same-name", Files("private edit")));
		}
		await CycleAsync();
		Assert.Equal("private edit", await File.ReadAllTextAsync(file));
		// An unrelated identity with equal bytes must not silently adopt the exception.
		var third = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills", new(Guid.NewGuid(), "same-name", Files("private edit")));
		await CycleAsync();
		await File.WriteAllTextAsync(file, "second private edit");
		await CycleAsync();
		Assert.Equal("second private edit", await File.ReadAllTextAsync(file));
		var inventory = (await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills;
		Assert.Contains(inventory, item => item.Location == Path.GetDirectoryName(file) && item.Relationship == "exception");
		foreach (var skill in new[] { first, second, third }) {
			Assert.Equal("private edit", await fixture.Client.GetStringAsync($"/api/library/skills/{skill.SkillId:D}/files/SKILL.md"));
		}
	}

	[Fact]
	public async Task RenamedSharedSkillCannotMoveOwnedFolderIntoAnAbsentLocalExceptionPath() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		LibraryFileInput[] Files(string text) => [new("SKILL.md", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(text)))];
		var first = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills", new(Guid.NewGuid(), "owned-x", Files("shared x")));
		var second = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills", new(Guid.NewGuid(), "reserved-y", Files("shared y")));
		var enrolled = await fixture.EnrollAsync("Synthetic renamed ownership");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		using var api = fixture.CreateApi(enrolled.Credential);
		async Task CycleAsync() {
			await using var sync = new BackgroundServiceReconciler(paths, api);
			var coordinator = new DeploymentCoordinator(paths, api, sync, options);
			await coordinator.CaptureAsync(CancellationToken.None);
			await sync.ReconcileAsync(CancellationToken.None);
			await coordinator.ReconcileAsync(CancellationToken.None);
		}
		await CycleAsync();
		var state = await api.GetDeploymentsAsync(CancellationToken.None);
		var selection = Assert.Single(state.Desired, item => item.SkillId == second.SkillId);
		await fixture.SendOwnerMutationAsync<DeviceSkillActionRequest, DeploymentSelection>(
			$"/api/devices/{enrolled.DeviceId:D}/deployment/skills/{second.SkillId:D}/action",
			new(Guid.NewGuid(), selection.OperationId, "keep-local", second.RevisionId!.Value));
		await CycleAsync();
		var root = Path.Combine(home, ".agents", "skills");
		var reserved = Path.Combine(root, "reserved-y");
		await File.WriteAllTextAsync(Path.Combine(reserved, "SKILL.md"), "moved private y");
		var moved = Path.Combine(home, "retained-private-y");
		Directory.Move(reserved, moved);
		await fixture.SendOwnerMutationAsync<RenameSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{first.SkillId:D}/rename",
			new(Guid.NewGuid(), first.RevisionId!.Value, "reserved-y"));
		await CycleAsync();
		await CycleAsync();
		Assert.False(Directory.Exists(reserved));
		Assert.Equal("moved private y", await File.ReadAllTextAsync(Path.Combine(moved, "SKILL.md")));
		Assert.Equal("shared x", await File.ReadAllTextAsync(Path.Combine(root, "owned-x", "SKILL.md")));
		var engine = new OwnedDeploymentEngine(Path.Combine(paths.StateRoot, "deployments"));
		var owned = Assert.Single(await engine.ListAsync());
		Assert.Equal(first.SkillId, owned.SkillId.Value);
		Assert.Equal(Path.Combine(root, "owned-x"), owned.Path);
		Assert.Equal("conflict", Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == first.SkillId).Status);
	}

}