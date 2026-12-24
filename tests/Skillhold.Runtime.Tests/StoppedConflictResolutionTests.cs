using System.Net;
using System.Net.Http.Json;
using Skillhold.Contracts.Transport;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

using Agent = ImportDeploymentTestSupport.DeploymentTestAgent;

public sealed class StoppedConflictResolutionTests {
	[Theory]
	[InlineData(LibraryConflictResolution.UseIncoming)]
	[InlineData(LibraryConflictResolution.KeepCanonical)]
	public async Task OldConflictCannotChangeStoppedRevisionOrBlockPendingKeeper(LibraryConflictResolution resolution) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var keeper = await Agent.CreateAsync(fixture, "Pending keeper");
		await WriteSkillAsync(keeper, "stopped-conflict", "different personal contents");
		var initial = await CreateAsync(fixture, "stopped-conflict", "initial");
		var current = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{initial.SkillId:D}/revisions",
			new(Guid.NewGuid(), initial.RevisionId!.Value, "stopped-conflict", Inputs("retained canonical", null), null));
		var conflict = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{initial.SkillId:D}/revisions",
			new(Guid.NewGuid(), initial.RevisionId.Value, "stopped-conflict", Inputs("incoming conflict", null), null));
		Assert.Equal("conflict", conflict.Outcome);
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{initial.SkillId:D}/stop-sharing",
			new(Guid.NewGuid(), current.RevisionId!.Value, "keep-one", keeper.DeviceId));
		var request = new ResolveLibraryConflictRequest(Guid.NewGuid(), current.RevisionId.Value, resolution);
		for (var attempt = 0; attempt < 2; attempt++) {
			using var message = new HttpRequestMessage(HttpMethod.Post, $"/api/library/conflicts/{conflict.ConflictId:D}/resolve") {
				Content = JsonContent.Create(request)
			};
			message.Headers.Add("X-CSRF-Token", fixture.CsrfToken);
			using var refused = await fixture.Client.SendAsync(message);
			Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
			Assert.Contains("sharing_stopped", await refused.Content.ReadAsStringAsync());
		}
		Assert.Equal(current.RevisionId, (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{initial.SkillId:D}"))!.Skill.RevisionId);
		Assert.Single((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts);
		await keeper.CycleAsync();
		var pending = await keeper.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("conflict", Assert.Single(pending.Observed, item => item.SkillId == initial.SkillId).Status);
		var local = Assert.Single(pending.LocalSkills, item => item.Location == keeper.Directory("stopped-conflict"));
		await SetActionAsync(fixture, keeper, current, "use-shared", local);
		await keeper.CycleAsync();
		await keeper.RestartAsync();
		await keeper.CycleAsync();
		Assert.Equal("retained canonical", await File.ReadAllTextAsync(keeper.File("stopped-conflict")));
		Assert.Equal("retained", Assert.Single((await keeper.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == initial.SkillId).Status);
		Assert.False((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{initial.SkillId:D}/sharing"))!.IsShared);
		Assert.Equal(current.RevisionId, (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{initial.SkillId:D}"))!.Skill.RevisionId);
		Assert.Empty(await keeper.Sync.ListPendingAsync(CancellationToken.None));
	}

	[Fact]
	public async Task KeepingIncomingAsNewSkillPreservesStoppedRevisionAndReplays() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var initial = await CreateAsync(fixture, "stopped-original", "base");
		var current = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{initial.SkillId:D}/revisions",
			new(Guid.NewGuid(), initial.RevisionId!.Value, "stopped-original", Inputs("canonical", null), null));
		var conflict = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{initial.SkillId:D}/revisions",
			new(Guid.NewGuid(), initial.RevisionId.Value, "stopped-original", Inputs("incoming", null), null));
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{initial.SkillId:D}/stop-sharing", new(Guid.NewGuid(), current.RevisionId!.Value, "keep-all"));
		var request = new ResolveLibraryConflictRequest(Guid.NewGuid(), current.RevisionId.Value, LibraryConflictResolution.KeepBoth, "preserved-incoming");
		var result = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
			$"/api/library/conflicts/{conflict.ConflictId:D}/resolve", request);
		var replay = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
			$"/api/library/conflicts/{conflict.ConflictId:D}/resolve", request);
		Assert.Equal(result, replay);
		Assert.NotEqual(initial.SkillId, result.SkillId);
		Assert.Equal("incoming", await fixture.Client.GetStringAsync($"/api/library/skills/{result.SkillId:D}/files/SKILL.md"));
		Assert.Equal(current.RevisionId, (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{initial.SkillId:D}"))!.Skill.RevisionId);
		Assert.False((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{initial.SkillId:D}/sharing"))!.IsShared);
	}

	[Theory]
	[InlineData(LibraryConflictResolution.UseIncoming)]
	[InlineData(LibraryConflictResolution.KeepCanonical)]
	public async Task AcceptedResolutionStillReplaysAfterSharingStops(LibraryConflictResolution resolution) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var initial = await CreateAsync(fixture, "resolved-before-stop", "base");
		var current = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{initial.SkillId:D}/revisions",
			new(Guid.NewGuid(), initial.RevisionId!.Value, "resolved-before-stop", Inputs("canonical", null), null));
		var conflict = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{initial.SkillId:D}/revisions",
			new(Guid.NewGuid(), initial.RevisionId.Value, "resolved-before-stop", Inputs("incoming", null), null));
		var request = new ResolveLibraryConflictRequest(Guid.NewGuid(), current.RevisionId!.Value, resolution);
		var accepted = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
			$"/api/library/conflicts/{conflict.ConflictId:D}/resolve", request);
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{initial.SkillId:D}/stop-sharing", new(Guid.NewGuid(), accepted.RevisionId!.Value, "keep-all"));
		var replay = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
			$"/api/library/conflicts/{conflict.ConflictId:D}/resolve", request);
		Assert.Equal(accepted, replay);
		Assert.Equal(accepted.RevisionId, (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{initial.SkillId:D}"))!.Skill.RevisionId);
		Assert.False((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{initial.SkillId:D}/sharing"))!.IsShared);
	}
}