using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Skillhold.Agent;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;
using static Skillhold.Runtime.Tests.ImportDeploymentTestSupport;

namespace Skillhold.Runtime.Tests;

public sealed class DeploymentCoordinatorTests {
	[Fact]
	public async Task IdleCycleLeavesInstalledFoldersAndInventoryReportAlone() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var shared = await CreateAsync(fixture, "idle-fixture", "idle");
		var counter = new InventoryReportCounter();
		await using var agent = await DeploymentTestAgent.CreateAsync(fixture, "Idle computer", counter);
		await agent.CycleAsync();
		await agent.CycleAsync();
		var events = new ConcurrentQueue<string>();
		using var watcher = new FileSystemWatcher(Path.Combine(agent.Home, ".agents", "skills")) {
			IncludeSubdirectories = true,
			NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
		};
		watcher.Changed += (_, args) => events.Enqueue(args.FullPath);
		watcher.Created += (_, args) => events.Enqueue(args.FullPath);
		watcher.Deleted += (_, args) => events.Enqueue(args.FullPath);
		watcher.Renamed += (_, args) => events.Enqueue(args.FullPath);
		watcher.EnableRaisingEvents = true;
		counter.Reports = 0;

		await agent.CycleAsync();
		await Task.Delay(500);
		Assert.Empty(events);
		Assert.Equal(1, counter.Reports);

		watcher.EnableRaisingEvents = false;
		await File.WriteAllTextAsync(agent.File("idle-fixture"), "edited");
		await agent.CycleAsync();
		Assert.Equal("edited", await fixture.Client.GetStringAsync($"/api/library/skills/{shared.SkillId:D}/files/SKILL.md"));
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
	}

	[Fact]
	public async Task CopiedSharedEditPublishesAndUpdatesObservedRevision() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var enrolled = await fixture.EnrollAsync("Copy fixture device");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills",
			new(Guid.NewGuid(), "shared-fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
		using var api = fixture.CreateApi(enrolled.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var copyPath = Path.Combine(home, ".agents", "skills", "shared-fixture");
		Assert.Equal("base", await File.ReadAllTextAsync(Path.Combine(copyPath, "SKILL.md")));

		await File.WriteAllTextAsync(Path.Combine(copyPath, "SKILL.md"), "external copy edit");
		await coordinator.CaptureAsync(CancellationToken.None);
		var pending = Assert.Single(await sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal(LocalOperationKind.Publish, pending.Kind);
		Assert.Equal(created.RevisionId, pending.ExpectedBaseRevisionId?.Value);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);

		var library = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>(
			$"/api/library/skills/{created.SkillId:D}"))!.Skill;
		Assert.NotEqual(created.RevisionId, library.RevisionId);
		var snapshot = await api.DownloadSnapshotAsync(created.SkillId, library.RevisionId, CancellationToken.None);
		Assert.Equal("external copy edit", System.Text.Encoding.UTF8.GetString(
			Convert.FromBase64String(Assert.Single(snapshot.Files).ContentBase64)));
		var state = await api.GetDeploymentsAsync(CancellationToken.None);
		var applied = Assert.Single(state.Observed, item => item.SkillId == created.SkillId && item.TargetId == "agents");
		Assert.Equal(Assert.Single(state.Desired).OperationId, applied.OperationId);
		Assert.Equal("applied", applied.Status);
		Assert.Equal(library.RevisionId, applied.AppliedRevisionId);
		var notices = await sync.NotificationJournal.GetDeliveryAsync(enrolled.DeviceId);
		Assert.DoesNotContain(notices.Items, item => item.Kind == Skillhold.Notifications.NotificationKind.Failure);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task PublishedCopyCanReceiveLaterRevisionOnlyWithoutFurtherEdits(bool editedAgain) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var enrolled = await fixture.EnrollAsync("Published copy device");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills",
			new(Guid.NewGuid(), "published-copy-fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
		using var api = fixture.CreateApi(enrolled.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var copiedFile = Path.Combine(home, ".agents", "skills", "published-copy-fixture", "SKILL.md");
		await File.WriteAllTextAsync(copiedFile, "published copy edit");
		await coordinator.CaptureAsync(CancellationToken.None);
		var pending = Assert.Single(await sync.ListPendingAsync(CancellationToken.None));

		// Accept the outbox operation before its response is durably recorded locally.
		// Its retry must recover publication while pulling both intervening revisions.
		var published = await api.PublishAsync(created.SkillId, new PublishSkillRevisionRequest(
			pending.OperationId.Value, created.RevisionId!.Value, pending.Snapshot.Name,
			pending.Snapshot.Files.Select(f => new LibraryFileInput(f.RelativePath,
				Convert.ToBase64String(f.Content.Span), f.IsExecutable)).ToArray(), "background-service"), CancellationToken.None);
		var newer = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/revisions",
			new(Guid.NewGuid(), published.RevisionId!.Value, "published-copy-fixture",
				[new("SKILL.md", Convert.ToBase64String("newer canonical bytes"u8.ToArray()))], null));
		if (editedAgain) await File.WriteAllTextAsync(copiedFile, "further copy edit");
		var reconciled = await sync.ReconcileAsync(CancellationToken.None);
		Assert.Equal(2, reconciled.AppliedChanges);
		Assert.Empty(await sync.ListPendingAsync(CancellationToken.None));
		await coordinator.ReconcileAsync(CancellationToken.None);

		Assert.Equal(editedAgain ? "further copy edit" : "newer canonical bytes", await File.ReadAllTextAsync(copiedFile));
		var deployments = await api.GetDeploymentsAsync(CancellationToken.None);
		var observed = Assert.Single(deployments.Observed, item => item.SkillId == created.SkillId && item.TargetId == "agents");
		Assert.Equal(editedAgain ? "conflict" : "applied", observed.Status);
		Assert.Equal(editedAgain ? created.RevisionId : newer.RevisionId, observed.AppliedRevisionId);
		var notification = await sync.NotificationJournal.GetDeliveryAsync(enrolled.DeviceId);
		Assert.True(editedAgain == notification.Items.Any(item =>
			item.Kind == Skillhold.Notifications.NotificationKind.Conflict && item.IsUnresolved),
			System.Text.Json.JsonSerializer.Serialize(notification));
		await coordinator.CaptureAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		Assert.Equal(editedAgain ? "further copy edit" : "newer canonical bytes", await File.ReadAllTextAsync(copiedFile));
		if (editedAgain) {
			var later = Assert.Single(await sync.ListPendingAsync(CancellationToken.None));
			Assert.NotEqual(pending.OperationId, later.OperationId);
			_ = await sync.ReconcileAsync(CancellationToken.None);
			Assert.Single(await sync.ListPendingAsync(CancellationToken.None), item => item.State == LocalOutboxState.Conflict);
			Assert.Equal("further copy edit", await File.ReadAllTextAsync(copiedFile));
		} else Assert.Empty(await sync.ListPendingAsync(CancellationToken.None));
	}

	[Fact]
	public async Task PersonalReadAndEditStayOnOwnerUntilExplicitSharingWithSameIdentity() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var enrolled = await fixture.EnrollAsync("Local fixture device");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var source = Path.Combine(home, ".agents", "skills", "personal-fixture");
		Directory.CreateDirectory(source);
		await File.WriteAllTextAsync(Path.Combine(source, "SKILL.md"), "private local bytes");
		using var api = fixture.CreateApi(enrolled.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var discovered = Assert.Single((await api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);
		Assert.Equal("personal", discovered.Kind);
		Assert.Equal(source, discovered.Location);
		var read = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
			new(Guid.NewGuid(), "read", discovered.SkillId, discovered.RevisionId));
		Assert.Equal(discovered.SkillId, read.SkillId);
		Assert.Equal("private local bytes", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(Assert.Single(read.Files!).ContentBase64)));
		var edited = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
			new(Guid.NewGuid(), "edit", discovered.SkillId, read.RevisionId, "personal-fixture",
				[new("SKILL.md", Convert.ToBase64String("edited local bytes"u8.ToArray()))]));
		Assert.Equal("ok", edited.Status);
		Assert.Equal(discovered.SkillId, edited.SkillId);
		Assert.Equal("edited local bytes", await File.ReadAllTextAsync(Path.Combine(source, "SKILL.md")));
		using (var unavailable = await fixture.Client.GetAsync($"/api/library/skills/{discovered.SkillId:D}"))
			Assert.Equal(HttpStatusCode.NotFound, unavailable.StatusCode);
		Assert.DoesNotContain("edited local bytes", await File.ReadAllTextAsync(Path.Combine(paths.DataRoot, "local-only", "inventory.json")), StringComparison.Ordinal);

		var otherDevice = await fixture.EnrollAsync("Other local fixture device");
		var (otherPaths, otherOptions, _) = IsolatedAgent(fixture.Root);
		using var otherApi = fixture.CreateApi(otherDevice.Credential);
		await using var otherSync = new BackgroundServiceReconciler(otherPaths, otherApi);
		_ = await otherSync.ReconcileAsync(CancellationToken.None);
		var otherCoordinator = new DeploymentCoordinator(otherPaths, otherApi, otherSync, otherOptions);
		await otherCoordinator.CaptureAsync(CancellationToken.None);
		await otherCoordinator.ReconcileAsync(CancellationToken.None);
		Assert.Empty((await otherApi.GetDeploymentsAsync(CancellationToken.None)).LocalSkills);

		var promoted = await CommandAsync(fixture, enrolled.DeviceId, coordinator,
			new(Guid.NewGuid(), "promote", discovered.SkillId, edited.RevisionId));
		Assert.Equal("ok", promoted.Status);
		Assert.Equal(discovered.SkillId, promoted.SkillId);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		var shared = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{promoted.SkillId:D}"))!.Skill;
		var snapshot = await api.DownloadSnapshotAsync(promoted.SkillId!.Value, shared.RevisionId, CancellationToken.None);
		Assert.Equal("edited local bytes", System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(Assert.Single(snapshot.Files).ContentBase64)));
		_ = await otherSync.ReconcileAsync(CancellationToken.None);
		await otherCoordinator.ReconcileAsync(CancellationToken.None);
		Assert.Equal("applied", Assert.Single((await otherApi.GetDeploymentsAsync(CancellationToken.None)).Observed).Status);
	}

	[Fact]
	public async Task CompetingComputerCopiesKeepBothEditsAndRecordAConflict() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var firstDevice = await fixture.EnrollAsync("First computer");
		var secondDevice = await fixture.EnrollAsync("Second computer");
		var first = IsolatedAgent(fixture.Root);
		var second = IsolatedAgent(fixture.Root);
		var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills", new(Guid.NewGuid(), "competing-fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))]));
		using var firstApi = fixture.CreateApi(firstDevice.Credential);
		using var secondApi = fixture.CreateApi(secondDevice.Credential);
		await using var firstSync = new BackgroundServiceReconciler(first.Paths, firstApi);
		await using var secondSync = new BackgroundServiceReconciler(second.Paths, secondApi);
		await firstSync.ReconcileAsync(CancellationToken.None);
		await secondSync.ReconcileAsync(CancellationToken.None);
		var firstCoordinator = new DeploymentCoordinator(first.Paths, firstApi, firstSync, first.Options);
		var secondCoordinator = new DeploymentCoordinator(second.Paths, secondApi, secondSync, second.Options);
		await firstCoordinator.CaptureAsync(CancellationToken.None);
		await secondCoordinator.CaptureAsync(CancellationToken.None);
		await firstCoordinator.ReconcileAsync(CancellationToken.None);
		await secondCoordinator.ReconcileAsync(CancellationToken.None);
		var firstCopy = Path.Combine(first.Home, ".agents", "skills", "competing-fixture", "SKILL.md");
		var secondCopy = Path.Combine(second.Home, ".agents", "skills", "competing-fixture", "SKILL.md");
		await File.WriteAllTextAsync(firstCopy, "first computer edit");
		await File.WriteAllTextAsync(secondCopy, "second computer edit");
		await firstCoordinator.CaptureAsync(CancellationToken.None);
		await secondCoordinator.CaptureAsync(CancellationToken.None);
		Assert.Single(await firstSync.ListPendingAsync(CancellationToken.None));
		Assert.Single(await secondSync.ListPendingAsync(CancellationToken.None));
		await firstSync.ReconcileAsync(CancellationToken.None);
		await secondSync.ReconcileAsync(CancellationToken.None);
		Assert.Single((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts);
		Assert.Equal("first computer edit", await File.ReadAllTextAsync(firstCopy));
		Assert.Equal("second computer edit", await File.ReadAllTextAsync(secondCopy));
		Assert.Single(await secondSync.ListPendingAsync(CancellationToken.None), item => item.Kind == LocalOperationKind.Publish && item.State == LocalOutboxState.Conflict);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ResolvedCopiedEditOnlyReplacesTheCapturedCopy(bool editedAgainAfterConflict) {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		var enrolled = await fixture.EnrollAsync("Copy resolution device");
		var (paths, options, home) = IsolatedAgent(fixture.Root);
		var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>(
			"/api/library/skills",
			new(Guid.NewGuid(), "copy-resolution-fixture", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))], null));
		using var api = fixture.CreateApi(enrolled.Credential);
		await using var sync = new BackgroundServiceReconciler(paths, api);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		var coordinator = new DeploymentCoordinator(paths, api, sync, options);
		await coordinator.CaptureAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);
		var copiedFile = Path.Combine(home, ".agents", "skills", "copy-resolution-fixture", "SKILL.md");
		await File.WriteAllTextAsync(copiedFile, "incoming copy");
		var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/revisions",
			new(Guid.NewGuid(), created.RevisionId!.Value, "copy-resolution-fixture",
				[new("SKILL.md", Convert.ToBase64String("winner"u8.ToArray()))], null));
		await coordinator.CaptureAsync(CancellationToken.None);
		_ = await sync.ReconcileAsync(CancellationToken.None);
		var conflicted = Assert.Single(await sync.ListPendingAsync(CancellationToken.None),
			item => item.Kind == LocalOperationKind.Publish && item.State == LocalOutboxState.Conflict);
		var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
		var conflict = Assert.Single(conflicts!.Conflicts);
		if (editedAgainAfterConflict)
			await File.WriteAllTextAsync(copiedFile, "later copy edit");

		_ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
			$"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
			new(Guid.NewGuid(), winner.RevisionId!.Value, LibraryConflictResolution.KeepCanonical));
		_ = await sync.ReconcileAsync(CancellationToken.None);
		await coordinator.ReconcileAsync(CancellationToken.None);

		Assert.DoesNotContain(await sync.ListPendingAsync(CancellationToken.None),
			item => item.OperationId == conflicted.OperationId && item.State == LocalOutboxState.Conflict);
		Assert.Equal(editedAgainAfterConflict ? "later copy edit" : "winner", await File.ReadAllTextAsync(copiedFile));
		var deployment = await api.GetDeploymentsAsync(CancellationToken.None);
		var observation = Assert.Single(deployment.Observed,
			item => item.SkillId == created.SkillId && item.TargetId == "agents");
		Assert.Equal(editedAgainAfterConflict ? "conflict" : "applied", observation.Status);
		if (editedAgainAfterConflict) {
			await coordinator.CaptureAsync(CancellationToken.None);
			var later = Assert.Single(await sync.ListPendingAsync(CancellationToken.None),
				item => item.Kind == LocalOperationKind.Publish && item.State == LocalOutboxState.Pending);
			Assert.NotEqual(conflicted.OperationId, later.OperationId);
			_ = await sync.ReconcileAsync(CancellationToken.None);
			Assert.Contains(await sync.ListPendingAsync(CancellationToken.None),
				item => item.OperationId == later.OperationId && item.State == LocalOutboxState.Conflict);
			Assert.Equal("later copy edit", await File.ReadAllTextAsync(copiedFile));
		}
	}

	[Fact]
	public async Task UnsharedSkillsReportTheirCurrentShortenedDescription() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var agent = await DeploymentTestAgent.CreateAsync(fixture, "Description device");
		static string Skill(string description) => $"---\nname: fixture\ndescription: {description}\n---\n";
		async Task<string?> ReportedAsync(string name) {
			await agent.CycleAsync();
			return Assert.Single((await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills, item => item.Name == name).Description;
		}
		await WriteSkillAsync(agent, "described", Skill("First words"));
		await WriteSkillAsync(agent, "plain", "# No front matter");
		// The cut falls inside an emoji, which must not be split in half.
		await WriteSkillAsync(agent, "wordy", Skill(new string('a', LocalSkillInventoryItem.MaxDescriptionLength - 2) + "😀 and more"));

		Assert.Equal("First words", await ReportedAsync("described"));
		Assert.Null(await ReportedAsync("plain"));
		Assert.Equal(new string('a', LocalSkillInventoryItem.MaxDescriptionLength - 2) + "…", await ReportedAsync("wordy"));

		await WriteSkillAsync(agent, "described", Skill("Edited words"));
		Assert.Equal("Edited words", await ReportedAsync("described"));
		await WriteSkillAsync(agent, "described", "# Description removed");
		Assert.Null(await ReportedAsync("described"));
	}

	[Fact]
	public async Task ManyLongDescriptionsStillFitInOneReport() {
		await using var fixture = await DeviceSynchronizationIntegrationTests.Fixture.CreateAsync();
		await using var agent = await DeploymentTestAgent.CreateAsync(fixture, "Crowded device", new InventoryReportCounter());
		// Each character takes six bytes in the report. The names and paths alone fill most of its 2 MiB.
		var prefix = new string('ż', 120);
		var text = $"---\ndescription: {new string('ż', LocalSkillInventoryItem.MaxDescriptionLength)}\n---\n";
		for (var index = 0; index < 900; index++) await WriteSkillAsync(agent, $"{prefix}{index:D3}", text);

		await agent.CycleAsync();

		var skills = (await agent.Api.GetDeploymentsAsync(CancellationToken.None)).LocalSkills;
		Assert.Equal(900, skills.Count);
		Assert.NotNull(skills.Single(item => item.Name == prefix + "000").Description);
		Assert.Null(skills.Single(item => item.Name == prefix + "899").Description);
	}

	private sealed class InventoryReportCounter : DelegatingHandler {
		public int Reports;
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			if (request.RequestUri!.AbsolutePath.EndsWith("/deployment/inventory", StringComparison.Ordinal)) {
				Interlocked.Increment(ref Reports);
				// The in-memory server only enforces its size limit on requests that declare their length.
				await request.Content!.LoadIntoBufferAsync(cancellationToken);
				_ = request.Content.Headers.ContentLength;
			}
			return await base.SendAsync(request, cancellationToken);
		}
	}
}