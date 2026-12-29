using Skillhold.Contracts.Transport;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

public sealed class SkillFolderDiscoveryTests {
	[Fact]
	public async Task FoldersWithoutASkillFileAreNotListed() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var agent = await DeploymentTestAgent.CreateAsync(fixture, "Folder computer");
		await WriteSkillAsync(agent, "notes", "notes");
		Directory.CreateDirectory(agent.Directory("lowercase"));
		await File.WriteAllTextAsync(agent.File("lowercase", "skill.md"), "lowercase");
		Directory.CreateDirectory(agent.Directory("status"));
		var cached = Path.Combine(agent.Home, ".claude", "skills", "synced", "account", "docx");
		Directory.CreateDirectory(cached);
		await File.WriteAllTextAsync(Path.Combine(cached, "SKILL.md"), "cached");

		await agent.CycleAsync();

		var listed = (await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills;
		Assert.Equal(["lowercase", "notes"], listed.Select(skill => skill.Name).Order(StringComparer.Ordinal));
		Assert.True(Directory.Exists(agent.Directory("status")));
		Assert.True(File.Exists(Path.Combine(cached, "SKILL.md")));
	}

	[Fact]
	public async Task EmptyFolderInTheWayOfASharedSkillCanStillBeReplaced() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var agent = await DeploymentTestAgent.CreateAsync(fixture, "Blocked computer");
		Directory.CreateDirectory(agent.Directory("status"));
		var shared = await CreateAsync(fixture, "status", "shared");

		await agent.CycleAsync();
		var state = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("conflict", Assert.Single(state.Observed, item => item.SkillId == shared.SkillId).Status);
		var blocking = Assert.Single(state.LocalSkills);
		Assert.Equal("status", blocking.Name);

		await SetActionAsync(fixture, agent, shared, "use-shared", blocking);
		await agent.CycleAsync();
		Assert.Equal("shared", await File.ReadAllTextAsync(agent.File("status")));
	}

	[Fact]
	public async Task EmptyFolderNamedAfterADeletedSharedSkillIsNotListed() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var agent = await DeploymentTestAgent.CreateAsync(fixture, "Deleting computer");
		var shared = await CreateAsync(fixture, "status", "shared");
		await agent.CycleAsync();
		_ = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{shared.SkillId:D}/delete", new(Guid.NewGuid(), shared.RevisionId!.Value));
		await agent.CycleAsync();
		Assert.False(Directory.Exists(agent.Directory("status")));
		Directory.CreateDirectory(agent.Directory("status"));

		await agent.CycleAsync();

		Assert.DoesNotContain((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills,
			skill => skill.Status != "missing");
	}

	[Fact]
	public async Task SharedSkillStaysListedAfterItsSkillFileIsDeleted() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var agent = await DeploymentTestAgent.CreateAsync(fixture, "Editing computer");
		var shared = await CreateAsync(fixture, "notes", "shared", [1, 2]);
		await agent.CycleAsync();
		File.Delete(agent.File("notes"));

		await agent.Coordinator.ReconcileAsync(CancellationToken.None);

		var listed = Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		Assert.Equal(shared.SkillId, listed.SharedSkillId);
		Assert.Equal("following", listed.Relationship);
	}

	[Fact]
	public async Task ReadingASkillWithTooManyFilesSaysItIsTooLarge() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var agent = await DeploymentTestAgent.CreateAsync(fixture, "Large skill computer");
		await WriteSkillAsync(agent, "huge", "huge");
		for (var i = 0; i < 2_000; i++) await File.WriteAllTextAsync(agent.File("huge", $"{i}.txt"), "");
		await agent.CycleAsync();
		var listed = Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		Assert.Equal("invalid", listed.Status);

		var response = await CommandAsync(fixture, agent.DeviceId, agent.Coordinator,
			new LocalSkillCommandRequest(Guid.NewGuid(), "read", listed.SkillId, listed.RevisionId));

		Assert.Equal("failed", response.Status);
		Assert.Equal("local_skill_too_large", response.ErrorCode);
	}
}