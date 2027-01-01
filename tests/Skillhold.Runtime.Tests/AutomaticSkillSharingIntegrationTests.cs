using System.Net;
using System.Net.Http.Json;
using Skillhold.AgentAdapters;
using Skillhold.Contracts.Transport;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

using Agent = ImportDeploymentTestSupport.DeploymentTestAgent;

public sealed class AutomaticSkillSharingIntegrationTests {
	[Fact]
	public async Task PublishedPromotionRecoversAfterFailedPullWithoutPrematureApplicationAcknowledgement() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		using var transport = new PromotionPullFailureHandler();
		await using var source = await Agent.CreateAsync(fixture, "Interrupted promotion", transport);
		await WriteSkillAsync(source, "interrupted-promotion", "original", [1, 128, 255]);
		await source.CycleAsync();
		var personal = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		var timestamp = File.GetLastWriteTimeUtc(source.File("interrupted-promotion"));
		var request = new LocalSkillCommandRequest(Guid.NewGuid(), "promote", personal.SkillId, personal.RevisionId);
		var queued = await CommandAsync(fixture, source.DeviceId, source.Coordinator, request);
		Assert.Equal("ok", queued.Status);
		transport.FailDownloads = true;
		await Assert.ThrowsAsync<HttpRequestException>(() => source.CycleAsync());
		Assert.Equal(1, transport.Creates);
		Assert.Equal(0, transport.Acknowledgements);
		Assert.Empty(await source.Sync.ListSkillStatesAsync(CancellationToken.None));
		Assert.Empty(await source.Sync.ListPendingAsync(CancellationToken.None));
		using var published = await fixture.Client.GetAsync($"/api/library/skills/{personal.SkillId:D}");
		Assert.True(published.IsSuccessStatusCode);
		transport.FailDownloads = false;
		await source.RestartAsync();
		await source.CycleAsync();
		Assert.Equal(1, transport.Creates);
		Assert.Equal(1, transport.Acknowledgements);
		var delivery = await source.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("applied", Assert.Single(delivery.Observed).Status);
		Assert.DoesNotContain(delivery.LocalSkills, item => item.Location == personal.Location);
		Assert.Equal(timestamp, File.GetLastWriteTimeUtc(source.File("interrupted-promotion")));
		Assert.Equal(queued, await CommandAsync(fixture, source.DeviceId, source.Coordinator, request));
	}

	[Fact]
	public async Task EditAfterPromotionSnapshotRemainsAConflictUntilExplicitlyResolved() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var source = await Agent.CreateAsync(fixture, "Changed promotion source");
		await WriteSkillAsync(source, "changed-promotion", "frozen", [1, 255]);
		await source.CycleAsync();
		var personal = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		var request = new LocalSkillCommandRequest(Guid.NewGuid(), "promote", personal.SkillId, personal.RevisionId);
		var queued = await CommandAsync(fixture, source.DeviceId, source.Coordinator, request);
		Assert.Equal("ok", queued.Status);
		await File.WriteAllTextAsync(source.File("changed-promotion"), "new local edit");
		await source.RestartAsync();
		await source.CycleAsync();
		await source.RestartAsync();
		await source.CycleAsync();
		Assert.Equal("new local edit", await File.ReadAllTextAsync(source.File("changed-promotion")));
		Assert.Equal("frozen", await fixture.Client.GetStringAsync($"/api/library/skills/{personal.SkillId:D}/files/SKILL.md"));
		Assert.Equal("conflict", Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		Assert.Equal(queued, await CommandAsync(fixture, source.DeviceId, source.Coordinator, request));
		await source.CycleAsync();
		Assert.Equal("new local edit", await File.ReadAllTextAsync(source.File("changed-promotion")));
		Assert.Empty(await source.Sync.ListPendingAsync(CancellationToken.None));
	}

	[Fact]
	public async Task DiscoveredAgentsFolderPromotionAdoptsOriginalAndContinuesSyncAfterRestart() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var source = await Agent.CreateAsync(fixture, "Promotion source");
		await WriteSkillAsync(source, "promoted-folder", "original\r\n", [0, 128, 255]);
		await source.CycleAsync();
		var personal = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		var timestamp = File.GetLastWriteTimeUtc(source.File("promoted-folder"));
		var request = new LocalSkillCommandRequest(Guid.NewGuid(), "promote", personal.SkillId, personal.RevisionId);
		var queued = await CommandAsync(fixture, source.DeviceId, source.Coordinator, request);
		Assert.Equal("ok", queued.Status);
		Assert.Equal(personal.SkillId, queued.SkillId);
		await source.RestartAsync();
		await source.CycleAsync();
		var delivery = await source.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("applied", Assert.Single(delivery.Observed).Status);
		Assert.Equal(timestamp, File.GetLastWriteTimeUtc(source.File("promoted-folder")));
		Assert.DoesNotContain(delivery.LocalSkills, i => i.Location == personal.Location);
		Assert.NotNull(Assert.Single(await source.Sync.ListSkillStatesAsync(CancellationToken.None)).AppliedRevisionId);
		Assert.Equal(queued, await CommandAsync(fixture, source.DeviceId, source.Coordinator, request));
		await source.RestartAsync();
		await source.CycleAsync();
		await using var peer = await Agent.CreateAsync(fixture, "Promotion peer");
		await peer.CycleAsync();
		await File.WriteAllTextAsync(source.File("promoted-folder"), "continued edit");
		await source.Coordinator.ReconcileAsync(CancellationToken.None);
		var dirty = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills,
			i => i.Location == personal.Location);
		Assert.Equal("available", dirty.Status);
		Assert.Equal("following", dirty.Relationship);
		await source.CycleAsync();
		await peer.CycleAsync();
		Assert.Equal("continued edit", await File.ReadAllTextAsync(peer.File("promoted-folder")));
		Assert.Empty(await source.Sync.ListPendingAsync(CancellationToken.None));
	}

	[Fact]
	public async Task PairedHomesInstallCompleteSharedFoldersWithoutTargetSelectionsOrExecutables() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var created = await CreateAsync(fixture, "portable-skill", "shared", [0, 255, 13, 10]);
		await using var first = await Agent.CreateAsync(fixture, "First");
		await using var second = await Agent.CreateAsync(fixture, "Second");
		await first.CycleAsync();
		await second.CycleAsync();
		foreach (var agent in new[] { first, second }) {
			Assert.Equal("shared", await File.ReadAllTextAsync(agent.File("portable-skill")));
			Assert.Equal(new byte[] { 0, 255, 13, 10 }, await File.ReadAllBytesAsync(agent.File("portable-skill", "assets/blob.bin")));
			Assert.False(Directory.Exists(Path.Combine(agent.Directory("portable-skill"), ".skillhold")));
			var state = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
			Assert.Equal("agents", Assert.Single(state.Targets).TargetId);
			Assert.Equal("applied", Assert.Single(state.Observed, item => item.SkillId == created.SkillId).Status);
		}
	}

	[Theory]
	[InlineData("matching", "matching")]
	[InlineData("matching", "MATCHING")]
	[InlineData("caf\u00e9", "cafe\u0301")]
	public async Task EqualFolderOnNewDeviceJoinsWithoutRewritingThenPublishesExternalEdits(string canonicalName, string existingName) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var created = await CreateAsync(fixture, canonicalName, "same\r\n", [1, 128, 255]);
		await using var first = await Agent.CreateAsync(fixture, "Installed");
		await first.CycleAsync();
		await using var second = await Agent.CreateAsync(fixture, "Existing folder");
		await WriteSkillAsync(second, existingName, "same\r\n", [1, 128, 255]);
		var time = File.GetLastWriteTimeUtc(second.File(existingName));
		await second.CycleAsync();
		Assert.Equal(time, File.GetLastWriteTimeUtc(second.File(existingName)));
		Assert.False(Directory.Exists(Path.Combine(second.Directory(existingName), ".skillhold")));
		Assert.Equal("applied", Assert.Single((await second.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == created.SkillId).Status);
		await File.WriteAllTextAsync(second.File(existingName), "edited from joined folder");
		await second.CycleAsync();
		await first.CycleAsync();
		Assert.Equal("edited from joined folder", await File.ReadAllTextAsync(first.File(canonicalName)));
	}

	[UnixFact]
	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	public async Task MatchingFolderKeepsLocalExecutePermissionWithoutConflictOrUpload() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var run = new LibraryFileInput("run.sh", Convert.ToBase64String("#!/bin/sh\n"u8));
		var shared = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>("/api/library/skills",
			new(Guid.NewGuid(), "matching", [.. Inputs("same"), run]));
		await using var agent = await Agent.CreateAsync(fixture, "Existing script");
		await WriteSkillAsync(agent, "matching", "same");
		var script = agent.File("matching", "run.sh");
		await File.WriteAllTextAsync(script, "#!/bin/sh\n");
		File.SetUnixFileMode(script, File.GetUnixFileMode(script) | UnixFileMode.UserExecute);

		await agent.CycleAsync();
		Assert.Equal("applied", Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		await agent.RestartAsync();
		await agent.CycleAsync();
		Assert.True(File.GetUnixFileMode(script).HasFlag(UnixFileMode.UserExecute));
		var detail = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{shared.SkillId:D}");
		Assert.Equal(shared.RevisionId, detail!.Skill.RevisionId);

		await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{shared.SkillId:D}/revisions",
			new(Guid.NewGuid(), shared.RevisionId!.Value, "matching", [.. Inputs("remote edit"), run]));
		await agent.CycleAsync();
		Assert.Equal("remote edit", await File.ReadAllTextAsync(agent.File("matching")));
		Assert.True(File.GetUnixFileMode(script).HasFlag(UnixFileMode.UserExecute));

		await File.WriteAllTextAsync(agent.File("matching"), "local edit");
		await agent.CycleAsync();
		detail = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{shared.SkillId:D}");
		Assert.False(Assert.Single(detail!.Files, file => file.RelativePath == "run.sh").IsExecutable);
		Assert.True(File.GetUnixFileMode(script).HasFlag(UnixFileMode.UserExecute));

		File.SetUnixFileMode(script, File.GetUnixFileMode(script) & ~UnixFileMode.UserExecute);
		await agent.Coordinator.CaptureAsync(CancellationToken.None);
		var edit = Assert.Single(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.False(edit.Snapshot.GetFile("run.sh").IsExecutable);
	}

	[Fact]
	public async Task SameMarkdownWithDifferentBinaryPreservesPersonalVersionAndDoesNotBlockHealthySkill() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var collision = await CreateAsync(fixture, "collision", "same", [0, 1]);
		var healthy = await CreateAsync(fixture, "healthy", "healthy contents");
		await using var agent = await Agent.CreateAsync(fixture, "Collision device");
		await WriteSkillAsync(agent, "collision", "same", [0, 255]);
		await agent.CycleAsync();
		Assert.Equal(new byte[] { 0, 255 }, await File.ReadAllBytesAsync(agent.File("collision", "assets/blob.bin")));
		Assert.Equal("healthy contents", await File.ReadAllTextAsync(agent.File("healthy")));
		var state = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("conflict", Assert.Single(state.Observed, item => item.SkillId == collision.SkillId).Status);
		Assert.Equal("applied", Assert.Single(state.Observed, item => item.SkillId == healthy.SkillId).Status);
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
	}

	[Fact]
	public async Task BuiltInAndLegacyPersonalFoldersKeepTheirOriginsAndAreNeverRewrittenByDelivery() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await CreateAsync(fixture, "system-fixture", "shared version");
		await using var agent = await Agent.CreateAsync(fixture, "Origins");
		var builtin = Path.Combine(agent.Home, ".codex", "skills", ".system", "system-fixture");
		var legacy = Path.Combine(agent.Home, ".claude", "skills", "legacy-personal");
		Directory.CreateDirectory(builtin);
		Directory.CreateDirectory(legacy);
		await File.WriteAllTextAsync(Path.Combine(builtin, "SKILL.md"), "provider owned");
		await File.WriteAllTextAsync(Path.Combine(legacy, "SKILL.md"), "legacy personal bytes");
		await agent.CycleAsync();
		var inventory = (await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills;
		var system = Assert.Single(inventory, item => item.Location == builtin);
		Assert.Equal("system", system.Kind);
		var personal = Assert.Single(inventory, item => item.Location == legacy);
		Assert.Equal("personal", personal.Kind);
		Assert.Contains("claude-code", personal.TargetIds!);
		var refused = await CommandAsync(fixture, agent.DeviceId, agent.Coordinator,
			new(Guid.NewGuid(), "promote", system.SkillId, system.RevisionId));
		Assert.Equal("failed", refused.Status);
		await agent.CycleAsync();
		Assert.Equal("provider owned", await File.ReadAllTextAsync(Path.Combine(builtin, "SKILL.md")));
		Assert.Equal("legacy personal bytes", await File.ReadAllTextAsync(Path.Combine(legacy, "SKILL.md")));
		Assert.Equal("shared version", await File.ReadAllTextAsync(agent.File("system-fixture")));
		Assert.False(Directory.Exists(agent.Directory("legacy-personal")));
	}

	[Fact]
	public async Task KeepLocalAfterInterruptedFirstDeliveryCreatesTheCopyBeforeConfirming() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "interrupted", "base");
		await using var agent = await Agent.CreateAsync(fixture, "Interrupted delivery");
		await agent.Coordinator.CaptureAsync(CancellationToken.None);
		await agent.Sync.ReconcileAsync(CancellationToken.None);
		await SetActionAsync(fixture, agent, shared, "keep-local");
		await agent.RestartAsync();
		await agent.CycleAsync();
		var delivery = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("local", Assert.Single(delivery.Observed).Status);
		Assert.Equal("exception", Assert.Single(delivery.LocalSkills).Relationship);
		Assert.Equal("base", await File.ReadAllTextAsync(agent.File("interrupted")));
	}

	[Fact]
	public async Task KeepAllRetainsExistingCopiesWithoutInstallingOnANeverSyncedComputer() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "existing-copies", "retained shared contents");
		await using var existing = await Agent.CreateAsync(fixture, "Existing copy");
		await using var neverSynced = await Agent.CreateAsync(fixture, "No existing copy");
		await existing.CycleAsync();
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{shared.SkillId:D}/stop-sharing", new(Guid.NewGuid(), shared.RevisionId!.Value, "keep-all"));
		await existing.CycleAsync();
		await neverSynced.CycleAsync();
		Assert.Equal("retained shared contents", await File.ReadAllTextAsync(existing.File("existing-copies")));
		Assert.False(File.Exists(neverSynced.File("existing-copies")));
		Assert.Empty((await neverSynced.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		Assert.Equal("not-present", Assert.Single((await neverSynced.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		await neverSynced.RestartAsync();
		await neverSynced.CycleAsync();
		Assert.False(File.Exists(neverSynced.File("existing-copies")));
		Assert.Empty(await neverSynced.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("not-present", Assert.Single((await neverSynced.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
	}

	[Fact]
	public async Task ScopeResolutionCannotPublishBuiltInContentsEvenWithAHandWrittenOwnerRequest() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "ordinary-shared", "shared personal contents");
		await using var agent = await Agent.CreateAsync(fixture, "Built-in protection");
		var builtin = Path.Combine(agent.Home, ".codex", "skills", ".system", "provider-owned");
		Directory.CreateDirectory(builtin);
		await File.WriteAllTextAsync(Path.Combine(builtin, "SKILL.md"), "provider-owned contents");
		await agent.CycleAsync();
		var system = Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills, item => item.Kind == "system");
		await SetActionAsync(fixture, agent, shared, "use-local-everywhere", system);
		await agent.CycleAsync();
		Assert.Equal("conflict", Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("shared personal contents", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
		Assert.Equal("provider-owned contents", await File.ReadAllTextAsync(Path.Combine(builtin, "SKILL.md")));
	}

	[Fact]
	public async Task SameNamedPersonalFoldersStayPrivateUntilOneIsSharedWithItsExistingIdentity() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var first = await Agent.CreateAsync(fixture, "Personal source");
		await using var second = await Agent.CreateAsync(fixture, "Independent personal");
		await WriteSkillAsync(first, "personal", "private source");
		await WriteSkillAsync(second, "personal", "private other");
		await first.CycleAsync();
		await second.CycleAsync();
		var personal = Assert.Single((await first.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		using (var unavailable = await fixture.Client.GetAsync($"/api/library/skills/{personal.SkillId:D}"))
			Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
		var promoted = await CommandAsync(fixture, first.DeviceId, first.Coordinator,
			new(Guid.NewGuid(), "promote", personal.SkillId, personal.RevisionId));
		Assert.Equal("ok", promoted.Status);
		Assert.Equal(personal.SkillId, promoted.SkillId);
		await first.CycleAsync();
		await second.CycleAsync();
		Assert.Equal("private source", await File.ReadAllTextAsync(first.File("personal")));
		Assert.Equal("private other", await File.ReadAllTextAsync(second.File("personal")));
		Assert.Equal("conflict", Assert.Single((await second.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == promoted.SkillId).Status);
	}

	[Fact]
	public async Task LocalExceptionSurvivesCanonicalEditsAndRestartWithoutPublishingPersonalChanges() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "exception", "base");
		await using var first = await Agent.CreateAsync(fixture, "Following device");
		await using var second = await Agent.CreateAsync(fixture, "Exception device");
		await first.CycleAsync();
		await second.CycleAsync();
		await SetActionAsync(fixture, second, shared, "keep-local");
		await second.CycleAsync();
		await File.WriteAllTextAsync(second.File("exception"), "private exception edit");
		await File.WriteAllTextAsync(first.File("exception"), "new shared edit");
		await first.CycleAsync();
		await second.RestartAsync();
		await second.CycleAsync();
		await first.CycleAsync();
		Assert.Equal("private exception edit", await File.ReadAllTextAsync(second.File("exception")));
		Assert.Equal("new shared edit", await File.ReadAllTextAsync(first.File("exception")));
		Assert.Equal("new shared edit", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
		Assert.Empty(await second.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("local", Assert.Single((await second.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == shared.SkillId).Status);
		Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(second.Directory("exception"))!));
	}

	[Theory]
	[InlineData("use-shared", "canonical", "applied")]
	[InlineData("keep-local", "different personal", "local")]
	public async Task FolderReplacedWhileStoppedStaysPrivateUntilTheOwnerChooses(string action, string expected, string status) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "replaced", "canonical");
		await using var agent = await Agent.CreateAsync(fixture, "Replacing computer");
		await agent.CycleAsync();
		// While the companion is stopped, the folder moves aside and another personal skill takes its path.
		var aside = Path.Combine(agent.Home, "moved-aside");
		Directory.Move(agent.Directory("replaced"), aside);
		await WriteSkillAsync(agent, "replaced", "different personal");
		await agent.RestartAsync();
		await agent.CycleAsync();
		await agent.CycleAsync();

		var skillFile = $"/api/library/skills/{shared.SkillId:D}/files/SKILL.md";
		Assert.Equal("canonical", await fixture.Client.GetStringAsync(skillFile));
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("different personal", await File.ReadAllTextAsync(agent.File("replaced")));
		Assert.Equal("canonical", await File.ReadAllTextAsync(Path.Combine(aside, "SKILL.md")));
		var state = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("conflict", Assert.Single(state.Observed, item => item.SkillId == shared.SkillId).Status);
		var local = Assert.Single(state.LocalSkills, item => item.Location == agent.Directory("replaced"));

		await SetActionAsync(fixture, agent, shared, action, local);
		await agent.CycleAsync();
		await agent.CycleAsync();
		Assert.Equal(expected, await File.ReadAllTextAsync(agent.File("replaced")));
		Assert.Equal("canonical", await fixture.Client.GetStringAsync(skillFile));
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal(status, Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == shared.SkillId).Status);
	}

	[Theory]
	[InlineData("use-shared", "canonical")]
	[InlineData("use-local-everywhere", "personal")]
	public async Task ExplicitCollisionResolutionConvergesBothDevices(string action, string expected) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>("/api/library/skills",
			new(Guid.NewGuid(), "resolve", [.. Inputs("canonical"), new("tool", Convert.ToBase64String("original"u8), true)], null));
		await using var first = await Agent.CreateAsync(fixture, "Following");
		await using var second = await Agent.CreateAsync(fixture, "Different local");
		await WriteSkillAsync(second, "resolve", "personal");
		await File.WriteAllTextAsync(second.File("resolve", "tool"), "replacement");
		await first.CycleAsync();
		await second.CycleAsync();
		var local = Assert.Single((await second.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		await SetActionAsync(fixture, second, shared, action, local);
		await second.CycleAsync();
		await second.CycleAsync();
		await first.CycleAsync();
		Assert.Equal(expected, await File.ReadAllTextAsync(first.File("resolve")));
		Assert.Equal(expected, await File.ReadAllTextAsync(second.File("resolve")));
		var detail = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{shared.SkillId:D}");
		Assert.Equal(action == "use-shared" || OperatingSystem.IsWindows(), Assert.Single(detail!.Files, f => f.RelativePath == "tool").IsExecutable);
		Assert.Equal("applied", Assert.Single((await second.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == shared.SkillId).Status);
	}

	[Fact]
	public async Task UseSharedRejectsStaleSharedBaseAndPreservesNewLocalEditsAfterSelection() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "guarded", "canonical");
		await using var agent = await Agent.CreateAsync(fixture, "Guarded local version");
		await WriteSkillAsync(agent, "guarded", "personal");
		await agent.CycleAsync();
		var state = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		var local = Assert.Single(state.LocalSkills);
		var desired = Assert.Single(state.Desired);
		using var request = new HttpRequestMessage(HttpMethod.Post,
			$"/api/devices/{agent.DeviceId:D}/deployment/skills/{shared.SkillId:D}/action") {
			Content = JsonContent.Create(new DeviceSkillActionRequest(Guid.NewGuid(), desired.OperationId,
				"use-shared", Guid.NewGuid(), local.RevisionId, local.SkillId)),
		};
		request.Headers.Add("X-CSRF-Token", fixture.CsrfToken);
		using var stale = await fixture.Client.SendAsync(request);
		Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
		await SetActionAsync(fixture, agent, shared, "use-shared", local);
		await File.WriteAllTextAsync(agent.File("guarded"), "new personal edit after selection");
		await agent.CycleAsync();
		Assert.Equal("new personal edit after selection", await File.ReadAllTextAsync(agent.File("guarded")));
		Assert.Equal("conflict", Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		Assert.Equal("canonical", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
	}

	[Theory]
	[InlineData("keep-all")]
	[InlineData("keep-one")]
	public async Task StopSharingReachesRestartedDeviceAndPreservesDirtyVersion(string retention) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "stop", "base");
		await using var first = await Agent.CreateAsync(fixture, "Chosen keeper");
		await using var second = await Agent.CreateAsync(fixture, "Offline editor");
		await using var clean = await Agent.CreateAsync(fixture, "Offline clean device");
		await first.CycleAsync();
		await second.CycleAsync();
		await clean.CycleAsync();
		await File.WriteAllTextAsync(second.File("stop"), "offline unsent edit");
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{shared.SkillId:D}/stop-sharing",
			new(Guid.NewGuid(), shared.RevisionId!.Value, retention, retention == "keep-one" ? first.DeviceId : null));
		await first.CycleAsync();
		await second.RestartAsync();
		await second.CycleAsync();
		await clean.RestartAsync();
		await clean.CycleAsync();
		Assert.Equal(retention == "keep-all", File.Exists(clean.File("stop")));
		Assert.Equal("base", await File.ReadAllTextAsync(first.File("stop")));
		Assert.Equal("offline unsent edit", await File.ReadAllTextAsync(second.File("stop")));
		var observation = Assert.Single((await second.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == shared.SkillId);
		Assert.Equal(retention == "keep-all" ? "retained" : "conflict", observation.Status);
		Assert.Equal("base", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
	}

	[Theory]
	[InlineData("use-shared", "base")]
	[InlineData("use-local-everywhere", "private exception")]
	public async Task RenamedSharedSkillRejoinsOriginalExceptionIdentityWithoutDuplicateDiscovery(string action, string expected) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "old-name", "base");
		await using var source = await Agent.CreateAsync(fixture, "Rename follower");
		await using var exception = await Agent.CreateAsync(fixture, "Rename exception");
		await source.CycleAsync();
		await exception.CycleAsync();
		await SetActionAsync(fixture, exception, shared, "keep-local");
		await exception.CycleAsync();
		await File.WriteAllTextAsync(exception.File("old-name"), "private exception");
		await exception.CycleAsync();
		var original = Assert.Single((await exception.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		var renamed = await fixture.SendOwnerMutationAsync<RenameSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{shared.SkillId:D}/rename", new(Guid.NewGuid(), shared.RevisionId!.Value, "new-name"));
		await source.CycleAsync();
		await exception.CycleAsync();
		var currentLocal = Assert.Single((await exception.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		Assert.Equal(original.SkillId, currentLocal.SkillId);
		await SetActionAsync(fixture, exception, renamed, action, currentLocal);
		await exception.CycleAsync();
		await exception.CycleAsync();
		await source.CycleAsync();
		Assert.Equal(expected, await File.ReadAllTextAsync(exception.File("new-name")));
		Assert.Equal(expected, await File.ReadAllTextAsync(source.File("new-name")));
		Assert.False(Directory.Exists(exception.Directory("old-name")));
		Assert.Single(Directory.GetDirectories(Path.Combine(exception.Home, ".agents", "skills")));
		Assert.Contains(Directory.GetFiles(exception.Paths.DataRoot, "SKILL.md", SearchOption.AllDirectories),
			file => File.ReadAllText(file) == "private exception");
	}

	[Theory]
	[InlineData("keep-local", "local", "incoming edit", "canonical winner")]
	[InlineData("use-shared", "applied", "canonical winner", "canonical winner")]
	[InlineData("use-local-everywhere", "applied", "incoming edit", "incoming edit")]
	public async Task ScopeChoiceRetiresStaleDeploymentPublicationAndItsExactServerConflict(
		string action, string status, string localExpected, string canonicalExpected) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "conflicted", "base");
		await using var agent = await Agent.CreateAsync(fixture, "Conflicted deployment");
		await agent.CycleAsync();
		await File.WriteAllTextAsync(agent.File("conflicted"), "incoming edit");
		await agent.Coordinator.CaptureAsync(CancellationToken.None);
		Assert.Single(await agent.Sync.ListPendingAsync(CancellationToken.None));
		var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{shared.SkillId:D}/revisions",
			new(Guid.NewGuid(), shared.RevisionId!.Value, "conflicted", Inputs("canonical winner", null), null));
		_ = await agent.Sync.ReconcileAsync(CancellationToken.None);
		await agent.Coordinator.ReconcileAsync(CancellationToken.None);
		var unrelated = await CreateAsync(fixture, "unrelated-conflict", "other base");
		await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{unrelated.SkillId:D}/revisions",
			new(Guid.NewGuid(), unrelated.RevisionId!.Value, "unrelated-conflict", Inputs("other winner", null), null));
		var unrelatedConflict = await agent.Api.PublishAsync(unrelated.SkillId,
			new(Guid.NewGuid(), unrelated.RevisionId.Value, "unrelated-conflict", Inputs("other incoming", null), null), CancellationToken.None);
		Assert.NotNull(unrelatedConflict.ConflictId);
		var conflicts = (await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!;
		Assert.Equal(2, conflicts.Conflicts.Count);
		var local = Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		await SetActionAsync(fixture, agent, winner, action, local);
		await agent.CycleAsync();
		await agent.CycleAsync();
		await agent.RestartAsync();
		await agent.CycleAsync();
		Assert.Equal(localExpected, await File.ReadAllTextAsync(agent.File("conflicted")));
		Assert.Equal(canonicalExpected, await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal(unrelatedConflict.ConflictId, Assert.Single((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts).ConflictId);
		Assert.Equal(status, Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed, item => item.SkillId == shared.SkillId).Status);
	}

	[Fact]
	public async Task StopKeepsExistingExceptionAndQueuedDirtyPublicationLocalAcrossRestart() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "stop-queued", "base");
		await using var exception = await Agent.CreateAsync(fixture, "Existing exception");
		await using var dirty = await Agent.CreateAsync(fixture, "Queued dirty deployment");
		await exception.CycleAsync();
		await dirty.CycleAsync();
		await SetActionAsync(fixture, exception, shared, "keep-local");
		await exception.CycleAsync();
		await File.WriteAllTextAsync(exception.File("stop-queued"), "personal exception");
		await File.WriteAllTextAsync(dirty.File("stop-queued"), "queued before stop");
		await dirty.Coordinator.CaptureAsync(CancellationToken.None);
		Assert.Single(await dirty.Sync.ListPendingAsync(CancellationToken.None));
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{shared.SkillId:D}/stop-sharing",
			new(Guid.NewGuid(), shared.RevisionId!.Value, "keep-all"));
		await exception.RestartAsync();
		await dirty.RestartAsync();
		await exception.CycleAsync();
		await dirty.CycleAsync();
		Assert.Equal("personal exception", await File.ReadAllTextAsync(exception.File("stop-queued")));
		Assert.Equal("queued before stop", await File.ReadAllTextAsync(dirty.File("stop-queued")));
		Assert.Empty(await dirty.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("local", Assert.Single((await exception.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		Assert.Equal("base", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
	}

	[Fact]
	public async Task PersonalSourceCanShareAgainWithSameIdentityAndOldStopRetryDoesNotStopIt() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var source = await Agent.CreateAsync(fixture, "Reshared personal source");
		await WriteSkillAsync(source, "reshare", "first shared version");
		await File.WriteAllTextAsync(source.File("reshare", "run"), "#!/bin/sh\n");
		await source.CycleAsync();
		var personal = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		var firstShare = await CommandAsync(fixture, source.DeviceId, source.Coordinator,
			new(Guid.NewGuid(), "promote", personal.SkillId, personal.RevisionId));
		Assert.Equal("ok", firstShare.Status);
		await source.CycleAsync();
		var canonical = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{personal.SkillId:D}"))!.Skill;
		var disabled = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{personal.SkillId:D}/revisions", new(Guid.NewGuid(), canonical.RevisionId, "reshare",
				[.. Inputs("first shared version"), new("run", Convert.ToBase64String("#!/bin/sh\n"u8))]));
		await source.CycleAsync();
		var stop = new StopSharingRequest(Guid.NewGuid(), disabled.RevisionId!.Value, "keep-all");
		var stopped = await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{personal.SkillId:D}/stop-sharing", stop);
		await source.CycleAsync();
		await File.WriteAllTextAsync(source.File("reshare"), "second shared version");
		await source.CycleAsync();
		var retained = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		Assert.Equal(personal.SkillId, retained.SkillId);
		var secondShare = await CommandAsync(fixture, source.DeviceId, source.Coordinator,
			new(Guid.NewGuid(), "promote", retained.SkillId, retained.RevisionId));
		Assert.Equal("ok", secondShare.Status);
		Assert.Equal(personal.SkillId, secondShare.SkillId);
		await source.CycleAsync();
		Assert.True((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{personal.SkillId:D}/sharing"))!.IsShared);
		var replay = await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{personal.SkillId:D}/stop-sharing", stop);
		Assert.Equal(stopped, replay);
		Assert.True((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{personal.SkillId:D}/sharing"))!.IsShared);
		Assert.Equal("second shared version", await fixture.Client.GetStringAsync($"/api/library/skills/{personal.SkillId:D}/files/SKILL.md"));
		var reshared = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{personal.SkillId:D}");
		Assert.False(Assert.Single(reshared!.Files, file => file.RelativePath == "run").IsExecutable);
		Assert.Empty(await source.Sync.ListPendingAsync(CancellationToken.None));
		await source.RestartAsync();
		await source.CycleAsync();
		Assert.Equal("second shared version", await File.ReadAllTextAsync(source.File("reshare")));
		Assert.Equal("second shared version", await fixture.Client.GetStringAsync($"/api/library/skills/{personal.SkillId:D}/files/SKILL.md"));
		Assert.Empty(await source.Sync.ListPendingAsync(CancellationToken.None));
	}

	[Theory]
	[InlineData("keep-local", "local")]
	[InlineData("stop-retain", "retained")]
	public async Task CompletedRetentionRecoversOutstandingPublicationAfterRestart(string action, string expectedStatus) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "retained-recovery", "canonical base");
		await using var agent = await Agent.CreateAsync(fixture, "Interrupted retention");
		await agent.CycleAsync();
		await File.WriteAllTextAsync(agent.File("retained-recovery"), "retained personal edit");
		var engine = new OwnedDeploymentEngine(Path.Combine(agent.Paths.StateRoot, "deployments"));
		var captured = Assert.Single(await engine.ScanEditsAsync());
		if (action == "keep-local") {
			await SetActionAsync(fixture, agent, shared, action);
		} else {
			await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
				$"/api/library/skills/{shared.SkillId:D}/stop-sharing",
				new(Guid.NewGuid(), shared.RevisionId!.Value, "keep-all"));
		}
		await agent.CycleAsync();
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal(expectedStatus, Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		Assert.Empty(await engine.ListAsync());
		// Recreate the durable state after policy completion was saved but before outbox retirement.
		await agent.Sync.QueueEditAsync(Skillhold.Contracts.OperationId.New(),
			captured.Deployment.AppliedRevision, captured.Snapshot, CancellationToken.None);
		Assert.Single(await agent.Sync.ListPendingAsync(CancellationToken.None));
		await agent.RestartAsync();
		await agent.Coordinator.CaptureAsync(CancellationToken.None);
		var reconciled = await agent.Sync.ReconcileAsync(CancellationToken.None);
		await agent.Coordinator.ReconcileAsync(CancellationToken.None);
		Assert.Equal(0, reconciled.UploadedOperations);
		Assert.Equal(0, reconciled.Conflicts);
		Assert.Equal(0, reconciled.FailedOperations);
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("retained personal edit", await File.ReadAllTextAsync(agent.File("retained-recovery")));
		Assert.Single(Directory.GetDirectories(Path.Combine(agent.Home, ".agents", "skills")));
		Assert.Equal("canonical base", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
		Assert.Equal(expectedStatus, Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
	}

	[Fact]
	public async Task ChosenKeeperWhoseFolderWentMissingReceivesACompleteCopy() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var binary = new byte[] { 3, 0, 255 };
		var shared = await CreateAsync(fixture, "missing-keeper", "kept bytes", binary);
		await using var keeper = await Agent.CreateAsync(fixture, "Keeper without its folder");
		await keeper.CycleAsync();
		Directory.Delete(keeper.Directory("missing-keeper"), recursive: true);
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{shared.SkillId:D}/stop-sharing",
			new(Guid.NewGuid(), shared.RevisionId!.Value, "keep-one", keeper.DeviceId));
		await keeper.RestartAsync();
		await keeper.CycleAsync();
		await keeper.CycleAsync();
		Assert.Equal("kept bytes", await File.ReadAllTextAsync(keeper.File("missing-keeper")));
		Assert.Equal(binary, await File.ReadAllBytesAsync(keeper.File("missing-keeper", "assets/blob.bin")));
		Assert.Equal("retained", Assert.Single((await keeper.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
	}

	[Fact]
	public async Task EditQueuedBeforeDashboardDeletionWaitsForTheOwnersChoice() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "held-edit", "base");
		await using var agent = await Agent.CreateAsync(fixture, "Queued before deletion");
		await agent.CycleAsync();
		await File.WriteAllTextAsync(agent.File("held-edit"), "queued edit");
		await agent.Coordinator.CaptureAsync(CancellationToken.None);
		Assert.Single(await agent.Sync.ListPendingAsync(CancellationToken.None));
		var deleted = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{shared.SkillId:D}/delete", new(Guid.NewGuid(), shared.RevisionId!.Value));
		await agent.CycleAsync();
		await agent.CycleAsync();
		Assert.Empty((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts);
		Assert.True((await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{shared.SkillId:D}"))!.Skill.IsDeleted);
		Assert.Single(await agent.Sync.ListPendingAsync(CancellationToken.None));
		var state = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal(["keep-local", "discard-local"], Assert.Single(state.Observed).AllowedActions);
		Assert.Equal("queued edit", await File.ReadAllTextAsync(agent.File("held-edit")));
		await SetActionAsync(fixture, agent, deleted, "keep-local", Assert.Single(state.LocalSkills));
		await agent.CycleAsync();
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Empty((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts);
		Assert.Equal("queued edit", await File.ReadAllTextAsync(agent.File("held-edit")));
	}

	[Fact]
	public async Task RepeatingAnEditKeptLocallyAfterRejoiningSyncsIt() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "rejoined", "base");
		await using var agent = await Agent.CreateAsync(fixture, "Rejoining computer");
		await agent.CycleAsync();
		await File.WriteAllTextAsync(agent.File("rejoined"), "repeated edit");
		await agent.Coordinator.CaptureAsync(CancellationToken.None);
		await agent.Coordinator.ReconcileAsync(CancellationToken.None);
		await SetActionAsync(fixture, agent, shared, "keep-local",
			Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills));
		await agent.CycleAsync();
		await agent.CycleAsync();
		Assert.Equal("base", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
		await SetActionAsync(fixture, agent, shared, "use-shared",
			Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills));
		await agent.CycleAsync();
		await agent.CycleAsync();
		Assert.Equal("base", await File.ReadAllTextAsync(agent.File("rejoined")));

		// The same bytes as the kept edit belong to a new installation, so they are a new edit.
		await File.WriteAllTextAsync(agent.File("rejoined"), "repeated edit");
		await agent.CycleAsync();
		await agent.CycleAsync();
		Assert.Equal("repeated edit", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("applied", Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
	}

	[Fact]
	public async Task OfflineChosenKeeperReceivesCompleteLocalCopyWithoutEverHavingSyncedTheSharedSkill() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var keeper = await Agent.CreateAsync(fixture, "Offline chosen keeper");
		await using var source = await Agent.CreateAsync(fixture, "Original sharing device");
		await source.CycleAsync();
		var binary = new byte[] { 0, 255, 128, 13, 10 };
		var shared = await source.Api.CreateAsync(new DeviceCreateSkillRequest(Guid.NewGuid(), Guid.NewGuid(),
			"offline-retention", Inputs("retained complete skill", binary)), CancellationToken.None);
		await source.CycleAsync();
		Assert.True(File.Exists(source.File("offline-retention")));
		Assert.False(File.Exists(keeper.File("offline-retention")));
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{shared.SkillId:D}/stop-sharing",
			new(Guid.NewGuid(), shared.RevisionId!.Value, "keep-one", keeper.DeviceId));
		await source.CycleAsync();
		Assert.False(Directory.Exists(source.Directory("offline-retention")));
		await keeper.RestartAsync();
		await keeper.CycleAsync();
		Assert.Equal("retained complete skill", await File.ReadAllTextAsync(keeper.File("offline-retention")));
		Assert.Equal(binary, await File.ReadAllBytesAsync(keeper.File("offline-retention", "assets/blob.bin")));
		Assert.Equal(FileAttributes.None, File.GetAttributes(keeper.Directory("offline-retention")) & FileAttributes.ReparsePoint);
		Assert.False(Directory.Exists(Path.Combine(keeper.Directory("offline-retention"), ".skillhold")));
		var state = await keeper.Api.GetDeploymentsAsync(CancellationToken.None);
		var observed = Assert.Single(state.Observed, item => item.SkillId == shared.SkillId);
		Assert.Equal("retained", observed.Status);
		Assert.NotNull(observed.LocalSkillId);
		var local = Assert.Single(state.LocalSkills, item => item.SkillId == observed.LocalSkillId);
		Assert.Equal(keeper.Directory("offline-retention"), local.Location);
		Assert.Null(local.SharedSkillId);
		var ownership = new OwnedDeploymentEngine(Path.Combine(keeper.Paths.StateRoot, "deployments"));
		Assert.Empty(await ownership.ListAsync());
		await keeper.RestartAsync();
		await keeper.Coordinator.CaptureAsync(CancellationToken.None);
		var idle = await keeper.Sync.ReconcileAsync(CancellationToken.None);
		await keeper.Coordinator.ReconcileAsync(CancellationToken.None);
		await source.CycleAsync();
		Assert.Equal(0, idle.UploadedOperations);
		Assert.Equal(0, idle.FailedOperations);
		Assert.Empty(await keeper.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Empty(await ownership.ListAsync());
		Assert.Equal("retained complete skill", await File.ReadAllTextAsync(keeper.File("offline-retention")));
		Assert.False(Directory.Exists(source.Directory("offline-retention")));
		Assert.Equal(shared.RevisionId, (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{shared.SkillId:D}"))!.Skill.RevisionId);
	}

	[Fact]
	public async Task OfflineKeeperCollisionRequiresExplicitReplacementAndStaysLocalAfterResolution() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var keeper = await Agent.CreateAsync(fixture, "Offline keeper with personal collision");
		await using var source = await Agent.CreateAsync(fixture, "Shared collision source");
		var sharedBinary = new byte[] { 0, 1, 128 };
		var personalBinary = new byte[] { 0, 255, 129 };
		await WriteSkillAsync(keeper, "stopped-collision", "personal original", personalBinary);
		var shared = await CreateAsync(fixture, "stopped-collision", "shared original", sharedBinary);
		await source.CycleAsync();
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{shared.SkillId:D}/stop-sharing",
			new(Guid.NewGuid(), shared.RevisionId!.Value, "keep-one", keeper.DeviceId));
		await keeper.CycleAsync();
		Assert.Equal("conflict", Assert.Single((await keeper.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == shared.SkillId).Status);
		await keeper.CycleAsync();
		var collision = await keeper.Api.GetDeploymentsAsync(CancellationToken.None);
		var report = Assert.Single(collision.Observed, item => item.SkillId == shared.SkillId);
		Assert.Equal("conflict", report.Status);
		Assert.Equal(["keep-local", "use-shared"], report.AllowedActions);
		Assert.Equal("personal original", await File.ReadAllTextAsync(keeper.File("stopped-collision")));
		Assert.Equal(personalBinary, await File.ReadAllBytesAsync(keeper.File("stopped-collision", "assets/blob.bin")));
		Assert.Equal("shared original", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
		var personal = Assert.Single(collision.LocalSkills, item => item.Location == keeper.Directory("stopped-collision"));
		await SetActionAsync(fixture, keeper, shared, "use-shared", personal);
		Assert.False((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{shared.SkillId:D}/sharing"))!.IsShared);
		await keeper.CycleAsync();
		Assert.Equal("shared original", await File.ReadAllTextAsync(keeper.File("stopped-collision")));
		Assert.Equal(sharedBinary, await File.ReadAllBytesAsync(keeper.File("stopped-collision", "assets/blob.bin")));
		Assert.Equal(FileAttributes.None, File.GetAttributes(keeper.Directory("stopped-collision")) & FileAttributes.ReparsePoint);
		Assert.False(Directory.Exists(Path.Combine(keeper.Directory("stopped-collision"), ".skillhold")));
		var retainedCopies = Directory.GetFiles(keeper.Home, "SKILL.md", SearchOption.AllDirectories)
			.Concat(Directory.GetFiles(keeper.Paths.DataRoot, "SKILL.md", SearchOption.AllDirectories));
		Assert.Contains(retainedCopies, file => File.ReadAllText(file) == "personal original" &&
			File.Exists(Path.Combine(Path.GetDirectoryName(file)!, "assets", "blob.bin")) &&
			File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(file)!, "assets", "blob.bin")).SequenceEqual(personalBinary));
		var engine = new OwnedDeploymentEngine(Path.Combine(keeper.Paths.StateRoot, "deployments"));
		Assert.Empty(await engine.ListAsync());
		await keeper.RestartAsync();
		await keeper.CycleAsync();
		Assert.Equal("retained", Assert.Single((await keeper.Api.GetDeploymentsAsync(CancellationToken.None)).Observed,
			item => item.SkillId == shared.SkillId).Status);
		Assert.Equal("shared original", await File.ReadAllTextAsync(keeper.File("stopped-collision")));
		Assert.Equal(sharedBinary, await File.ReadAllBytesAsync(keeper.File("stopped-collision", "assets/blob.bin")));
		Assert.Empty(await engine.ListAsync());
		Assert.Empty(await keeper.Sync.ListPendingAsync(CancellationToken.None));
		Assert.False((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{shared.SkillId:D}/sharing"))!.IsShared);
		Assert.Equal(shared.RevisionId, (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{shared.SkillId:D}"))!.Skill.RevisionId);
	}

	[Theory]
	[InlineData("keep-local")]
	[InlineData("discard-local")]
	public async Task DirtyDeploymentAfterDeletionCanBeKeptOrDiscardedWithoutResurrection(string action) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "deleted-dirty", "shared original", [0, 128, 255]);
		await using var agent = await Agent.CreateAsync(fixture, "Deleted dirty copy");
		await agent.CycleAsync();
		await File.WriteAllTextAsync(agent.File("deleted-dirty"), "unsubmitted local edit");
		var deleted = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{shared.SkillId:D}/delete", new(Guid.NewGuid(), shared.RevisionId!.Value));
		await agent.CycleAsync();
		var state = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal("conflict", Assert.Single(state.Observed).Status);
		Assert.Equal(["keep-local", "discard-local"], Assert.Single(state.Observed).AllowedActions);
		var personal = Assert.Single(state.LocalSkills, i => i.Location == agent.Directory("deleted-dirty"));
		Assert.Equal("following", personal.Relationship);
		Assert.Empty((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts);
		await SetActionAsync(fixture, agent, deleted, action, personal);
		await agent.RestartAsync();
		await agent.CycleAsync();
		await agent.RestartAsync();
		await agent.CycleAsync();
		var resolved = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal(action == "keep-local" ? "local" : "disabled", Assert.Single(resolved.Observed).Status);
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Empty(await new OwnedDeploymentEngine(Path.Combine(agent.Paths.StateRoot, "deployments")).ListAsync());
		Assert.True((await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{shared.SkillId:D}"))!.Skill.IsDeleted);
		if (action == "keep-local") {
			Assert.Equal("unsubmitted local edit", await File.ReadAllTextAsync(agent.File("deleted-dirty")));
			Assert.Equal(new byte[] { 0, 128, 255 }, await File.ReadAllBytesAsync(agent.File("deleted-dirty", "assets/blob.bin")));
			Assert.Equal("exception", Assert.Single(resolved.LocalSkills, i => i.Location == personal.Location).Relationship);
		} else {
			Assert.False(Directory.Exists(agent.Directory("deleted-dirty")));
			Assert.DoesNotContain(resolved.LocalSkills, i => i.Status == "available" && i.Location == personal.Location);
			// A completed discard only answered that deletion; restoring the skill installs it again.
			await fixture.SendOwnerMutationAsync<RestoreSkillRequest, LibraryMutationResponse>(
				$"/api/library/skills/{shared.SkillId:D}/restore", new(Guid.NewGuid(), deleted.RevisionId!.Value, shared.RevisionId!.Value));
			await agent.CycleAsync();
			await agent.CycleAsync();
			Assert.Equal("shared original", await File.ReadAllTextAsync(agent.File("deleted-dirty")));
			Assert.Equal("applied", Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		}
	}

	[Fact]
	public async Task DiscardDeletedDeploymentRefusesInterveningLocalEditsAndActiveSharedSkills() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "guarded-discard", "shared original");
		await using var agent = await Agent.CreateAsync(fixture, "Discard guards");
		await agent.CycleAsync();
		await File.WriteAllTextAsync(agent.File("guarded-discard"), "local first");
		await agent.Coordinator.ReconcileAsync(CancellationToken.None);
		var active = await agent.Api.GetDeploymentsAsync(CancellationToken.None);
		var first = Assert.Single(active.LocalSkills, i => i.Location == agent.Directory("guarded-discard"));
		using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/devices/{agent.DeviceId:D}/deployment/skills/{shared.SkillId:D}/action") {
			Content = JsonContent.Create(new DeviceSkillActionRequest(Guid.NewGuid(), Assert.Single(active.Desired).OperationId,
				"discard-local", shared.RevisionId!.Value, first.RevisionId, first.SkillId))
		};
		request.Headers.Add("X-CSRF-Token", fixture.CsrfToken);
		using (var refused = await fixture.Client.SendAsync(request)) Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
		var deleted = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{shared.SkillId:D}/delete", new(Guid.NewGuid(), shared.RevisionId!.Value));
		await agent.CycleAsync();
		var personal = Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills, i => i.Location == agent.Directory("guarded-discard"));
		await SetActionAsync(fixture, agent, deleted, "discard-local", personal);
		await File.WriteAllTextAsync(agent.File("guarded-discard"), "intervening local edit");
		await agent.CycleAsync();
		Assert.Equal("intervening local edit", await File.ReadAllTextAsync(agent.File("guarded-discard")));
		Assert.Equal("conflict", Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
		var current = Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills, i => i.Location == personal.Location);
		await SetActionAsync(fixture, agent, deleted, "discard-local", current);
		await agent.CycleAsync();
		Assert.False(Directory.Exists(agent.Directory("guarded-discard")));
		Assert.True((await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{shared.SkillId:D}"))!.Skill.IsDeleted);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StoppingSharingKeepsSurvivingPersonalOriginalReadableAndEditable(bool deleteAfterStop) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var source = await Agent.CreateAsync(fixture, "Personal original owner");
		await using var keeper = await Agent.CreateAsync(fixture, "Shared copy keeper");
		var original = Path.Combine(source.Home, ".cursor", "skills", "surviving-original");
		Directory.CreateDirectory(original);
		await File.WriteAllTextAsync(Path.Combine(original, "SKILL.md"), "personal original");
		await source.CycleAsync();
		var personal = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		Assert.Equal("ok", (await CommandAsync(fixture, source.DeviceId, source.Coordinator,
			new(Guid.NewGuid(), "promote", personal.SkillId, personal.RevisionId))).Status);
		await source.CycleAsync();
		await keeper.CycleAsync();
		var shared = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{personal.SkillId:D}"))!.Skill;
		Assert.Equal("source", Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills, item => item.Location == original).Relationship);
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{shared.SkillId:D}/stop-sharing", new(Guid.NewGuid(), shared.RevisionId, "keep-one", keeper.DeviceId));
		if (deleteAfterStop) await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{shared.SkillId:D}/delete", new(Guid.NewGuid(), shared.RevisionId));
		await source.CycleAsync();
		await keeper.CycleAsync();
		await source.RestartAsync();
		await source.CycleAsync();
		var surviving = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills, item => item.Location == original);
		Assert.Equal("available", surviving.Status);
		Assert.Equal(shared.SkillId, surviving.SharedSkillId);
		Assert.Equal("source", surviving.Relationship);
		Assert.False((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{shared.SkillId:D}/sharing"))!.IsShared);
		Assert.False(Directory.Exists(source.Directory("surviving-original")));
		var read = await CommandAsync(fixture, source.DeviceId, source.Coordinator, new(Guid.NewGuid(), "read", surviving.SkillId));
		Assert.Equal("ok", read.Status);
		var saved = await CommandAsync(fixture, source.DeviceId, source.Coordinator,
			new(Guid.NewGuid(), "edit", surviving.SkillId, read.RevisionId, surviving.Name, Inputs("edited personal original", null)));
		Assert.Equal("ok", saved.Status);
		await source.CycleAsync();
		Assert.Equal("edited personal original", await File.ReadAllTextAsync(Path.Combine(original, "SKILL.md")));
		Assert.Equal("personal original", await File.ReadAllTextAsync(keeper.File("surviving-original")));
		Assert.Empty(await source.Sync.ListPendingAsync(CancellationToken.None));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ExplicitReshareOfStoppedExceptionTransfersOnlyItsOwnFolderAndSurvivesRestart(bool sameIdentity) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var source = await Agent.CreateAsync(fixture, "Exception re-share source");
		await using var privatePeer = await Agent.CreateAsync(fixture, "Independent exception");
		LibraryMutationResponse shared;
		if (sameIdentity) {
			await WriteSkillAsync(source, "exception-reshare", "shared original");
			await source.CycleAsync();
			var original = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
			Assert.Equal("ok", (await CommandAsync(fixture, source.DeviceId, source.Coordinator,
				new(Guid.NewGuid(), "promote", original.SkillId, original.RevisionId))).Status);
			await source.CycleAsync();
			var current = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{original.SkillId:D}"))!.Skill;
			shared = new(Guid.NewGuid(), current.SkillId, current.RevisionId, "published");
		} else shared = await CreateAsync(fixture, "exception-reshare", "shared original");
		await source.CycleAsync();
		await privatePeer.CycleAsync();
		await SetActionAsync(fixture, source, shared, "keep-local");
		await SetActionAsync(fixture, privatePeer, shared, "keep-local");
		await source.CycleAsync();
		await privatePeer.CycleAsync();
		await File.WriteAllTextAsync(source.File("exception-reshare"), "chosen private version");
		await File.WriteAllTextAsync(privatePeer.File("exception-reshare"), "other computer private version");
		await source.CycleAsync();
		await privatePeer.CycleAsync();
		await fixture.SendOwnerMutationAsync<StopSharingRequest, SkillSharingState>(
			$"/api/library/skills/{shared.SkillId:D}/stop-sharing", new(Guid.NewGuid(), shared.RevisionId!.Value, "keep-all"));
		await source.CycleAsync();
		await privatePeer.CycleAsync();
		var localVersion = Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills,
			item => item.Location == source.Directory("exception-reshare"));
		Assert.Equal("exception", localVersion.Relationship);
		Assert.Equal(sameIdentity, localVersion.SkillId == shared.SkillId);
		// The explicit read can be newer than the last deployment observation.
		await File.WriteAllTextAsync(source.File("exception-reshare"), "freshly read private version");
		var readVersion = await CommandAsync(fixture, source.DeviceId, source.Coordinator,
			new(Guid.NewGuid(), "read", localVersion.SkillId));
		Assert.NotEqual(localVersion.RevisionId, readVersion.RevisionId);
		var request = new LocalSkillCommandRequest(Guid.NewGuid(), "promote", localVersion.SkillId, readVersion.RevisionId);
		var queued = await CommandAsync(fixture, source.DeviceId, source.Coordinator, request);
		Assert.Equal("ok", queued.Status);
		await source.RestartAsync();
		await source.CycleAsync();
		await source.CycleAsync();
		await source.RestartAsync();
		await source.CycleAsync();
		var reshared = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{localVersion.SkillId:D}"))!.Skill;
		Assert.True(reshared.IsShared);
		Assert.Equal("freshly read private version", await fixture.Client.GetStringAsync($"/api/library/skills/{reshared.SkillId:D}/files/SKILL.md"));
		var replay = await CommandAsync(fixture, source.DeviceId, source.Coordinator, request);
		Assert.Equal(queued, replay);
		await source.CycleAsync();
		Assert.Equal(reshared.RevisionId, (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{reshared.SkillId:D}"))!.Skill.RevisionId);
		Assert.Equal("applied", Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).Observed, item => item.SkillId == reshared.SkillId).Status);
		if (!sameIdentity) {
			Assert.False((await fixture.Client.GetFromJsonAsync<SkillSharingState>($"/api/library/skills/{shared.SkillId:D}/sharing"))!.IsShared);
			Assert.Equal("disabled", Assert.Single((await source.Api.GetDeploymentsAsync(CancellationToken.None)).Observed, item => item.SkillId == shared.SkillId).Status);
		}
		await using var fresh = await Agent.CreateAsync(fixture, "Fresh shared follower");
		await fresh.CycleAsync();
		Assert.Equal("freshly read private version", await File.ReadAllTextAsync(fresh.File("exception-reshare")));
		await File.WriteAllTextAsync(source.File("exception-reshare"), "shared edit after rejoining");
		await source.CycleAsync();
		await fresh.CycleAsync();
		await privatePeer.CycleAsync();
		Assert.Equal("shared edit after rejoining", await File.ReadAllTextAsync(fresh.File("exception-reshare")));
		Assert.Equal("other computer private version", await File.ReadAllTextAsync(privatePeer.File("exception-reshare")));
		Assert.Empty(await privatePeer.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Empty(await source.Sync.ListPendingAsync(CancellationToken.None));
	}

	private sealed class PromotionPullFailureHandler : DelegatingHandler {
		public bool FailDownloads { get; set; }
		public int Creates { get; private set; }
		public int Acknowledgements { get; private set; }
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			var path = request.RequestUri!.AbsolutePath;
			if (request.Method == HttpMethod.Post && path == "/api/devices/me/library/skills") Creates++;
			if (path == "/api/devices/me/library/acknowledgements") Acknowledgements++;
			if (FailDownloads && request.Method == HttpMethod.Get && path.StartsWith("/api/devices/me/library/skills/", StringComparison.Ordinal))
				throw new HttpRequestException("Synthetic interrupted promotion download.");
			return base.SendAsync(request, cancellationToken);
		}
	}
}