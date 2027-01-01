using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Skillhold.Contracts.Events;
using Skillhold.Contracts.Transport;
using Skillhold.Server;
using Skillhold.Agent;

namespace Skillhold.Runtime.Tests;

public sealed class DeviceSynchronizationIntegrationTests {
	private const string BootstrapSecret = "fixture-device-sync-bootstrap-secret";
	private const string OwnerPassword = "fixture-device-sync-owner-password";

	[Fact]
	public async Task DeviceMutationReplaysDownloadsByteIdenticallyAndAcknowledges() {
		await using var fixture = await Fixture.CreateAsync();
		var first = await fixture.EnrollAsync("Device A");
		var second = await fixture.EnrollAsync("Device B");
		var promptReceived = new TaskCompletionSource<LibrarySyncPrompt>(
			TaskCreationOptions.RunContinuationsAsynchronously);
		await using var connection = fixture.CreateHubConnection(second.Credential);
		connection.On<LibrarySyncPrompt>("LibraryChanged", prompt => promptReceived.TrySetResult(prompt));
		await connection.StartAsync();

		var binary = new byte[] { 0, 1, 2, 127, 128, 254, 255 };
		var request = new DeviceCreateSkillRequest(
			Guid.NewGuid(),
			Guid.NewGuid(),
			"Device fixture",
			[
				new LibraryFileInput("SKILL.md", Convert.ToBase64String("# device"u8.ToArray())),
				new LibraryFileInput("assets/blob.bin", Convert.ToBase64String(binary)),
			],
			"device-test");
		var created = await fixture.SendDeviceAsync<DeviceCreateSkillRequest, LibraryMutationResponse>(
			first.Credential,
			HttpMethod.Post,
			"/api/devices/me/library/skills",
			request);
		var replay = await fixture.SendDeviceAsync<DeviceCreateSkillRequest, LibraryMutationResponse>(
			first.Credential,
			HttpMethod.Post,
			"/api/devices/me/library/skills",
			request);
		Assert.Equal(created, replay);

		var prompt = await promptReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.Equal(created.SkillId, prompt.SkillId);
		Assert.Equal(created.RevisionId, prompt.RevisionId);

		var snapshot = await fixture.SendDeviceAsync<object, DeviceLibrarySnapshotResponse>(
			second.Credential,
			HttpMethod.Get,
			$"/api/devices/me/library/skills/{created.SkillId:D}?revisionId={created.RevisionId:D}",
			null);
		Assert.False(snapshot.IsTombstone);
		Assert.Equal(binary, Convert.FromBase64String(snapshot.Files.Single(file => file.RelativePath == "assets/blob.bin").ContentBase64));

		await fixture.SendDeviceNoContentAsync(
			second.Credential,
			"/api/devices/me/library/acknowledgements",
			new DeviceLibraryAcknowledgementRequest(
				created.OperationId,
				created.SkillId,
				created.RevisionId,
				"applied"));
		await fixture.SendDeviceNoContentAsync(
			second.Credential,
			"/api/devices/me/library/acknowledgements",
			new DeviceLibraryAcknowledgementRequest(
				created.OperationId,
				created.SkillId,
				null,
				"pending"));
		var observations = await fixture.SendDeviceAsync<object, DeviceLibraryObservationListResponse>(
			second.Credential,
			HttpMethod.Get,
			"/api/devices/me/library/observations",
			null);
		var observed = Assert.Single(observations.Skills);
		Assert.Equal(created.RevisionId, observed.LocalStoredRevisionId);
		Assert.Equal("applied", observed.Status);

		await fixture.RevokeAsync(second.DeviceId);
		using var revokedRequest = Fixture.DeviceRequest(
			second.Credential,
			HttpMethod.Get,
			"/api/devices/me/library/changes?after=0");
		using var revokedResponse = await fixture.Client.SendAsync(revokedRequest);
		Assert.Equal(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
	}

	[Fact]
	public async Task TwoIsolatedComputersConvergeAndPreserveSimultaneousEdits() {
		await using var fixture = await Fixture.CreateAsync();
		_ = await ImportDeploymentTestSupport.CreateAsync(fixture, "Portable fixture", "base\r\n");
		await using var first = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Device A");
		await using var second = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Device B");
		await first.CycleAsync();
		await second.CycleAsync();
		var firstFile = first.File("Portable fixture");
		var secondFile = second.File("Portable fixture");
		Assert.Equal("base\r\n"u8.ToArray(), await File.ReadAllBytesAsync(firstFile));
		Assert.Equal(await File.ReadAllBytesAsync(firstFile), await File.ReadAllBytesAsync(secondFile));

		// Restart both computers, then edit the installed copies from the same base.
		// One revision wins and the other stays byte-for-byte in its folder and a server conflict.
		await first.RestartAsync();
		await second.RestartAsync();
		await File.WriteAllTextAsync(firstFile, "winner\n");
		await File.WriteAllTextAsync(secondFile, "preserved conflict\n");
		await first.CycleAsync();
		await second.CycleAsync();
		await second.RestartAsync();
		await second.CycleAsync();

		Assert.Equal("preserved conflict\n", await File.ReadAllTextAsync(secondFile));
		Assert.Single(await second.Sync.ListPendingAsync(CancellationToken.None),
			entry => entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
		var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
		Assert.Single(conflicts!.Conflicts);
		await first.CycleAsync();
		Assert.Equal("winner\n", await File.ReadAllTextAsync(firstFile));
	}

	[Fact]
	public async Task RunnerStartedOfflineQueuesAnInstalledEditOnceAndPublishesOnReconnect() {
		await using var fixture = await Fixture.CreateAsync();
		var created = await ImportDeploymentTestSupport.CreateAsync(fixture, "Offline capture", "base\n");
		await using var runner = await RunnerFixture.CreateAsync(fixture, "Offline runner");
		Assert.Equal(0, await runner.RunOnceAsync());
		var file = runner.File("Offline capture");
		Assert.Equal("base\n", await File.ReadAllTextAsync(file));

		// The server and its heartbeat are unreachable from the first request of each start.
		runner.Network.Offline = true;
		await File.WriteAllTextAsync(file, "offline edit\n");
		for (var start = 0; start < 2; start++) {
			await runner.RunUntilOfflineRetriesAsync(3);
			await using var database = new Skillhold.SyncCore.LocalSyncDatabase(runner.Paths.StateDatabasePath);
			var queued = Assert.Single(await database.ListOutstandingOutboxAsync(CancellationToken.None));
			Assert.Equal(Skillhold.SyncCore.LocalOperationKind.Publish, queued.Kind);
		}
		Assert.Equal("base\n", await fixture.Client.GetStringAsync($"/api/library/skills/{created.SkillId:D}/files/SKILL.md"));

		runner.Network.Offline = false;
		Assert.Equal(0, await runner.RunOnceAsync());
		Assert.Equal("offline edit\n", await fixture.Client.GetStringAsync($"/api/library/skills/{created.SkillId:D}/files/SKILL.md"));
		await using var reconnected = new Skillhold.SyncCore.LocalSyncDatabase(runner.Paths.StateDatabasePath);
		Assert.Empty(await reconnected.ListOutstandingOutboxAsync(CancellationToken.None));
	}

	[Fact]
	public async Task BrokenSyncDoesNotHoldBackUpdates() {
		await using var fixture = await Fixture.CreateAsync();
		await using var runner = await RunnerFixture.CreateAsync(fixture, "Broken sync");
		runner.InstallUpdater();
		File.WriteAllText(Path.Combine(runner.Paths.StateRoot, "deployment-observation-sequence.policies.json"), "null");

		Assert.Equal(6, await runner.RunOnceAsync());
		Assert.Contains("/api/devices/me/updates", runner.Network.Requested);

		// Failing to check for updates as well must not hide what is wrong with sync.
		runner.Network.OfflinePath = "/api/devices/me/updates";
		Assert.Equal(6, await runner.RunOnceAsync().WaitAsync(TimeSpan.FromSeconds(60)));
		Assert.True(runner.Network.Failures > 0);
	}

	[Fact]
	public async Task UpdaterCanStopAnAgentThatIsWaitingToRetry() {
		await using var fixture = await Fixture.CreateAsync();
		await using var runner = await RunnerFixture.CreateAsync(fixture, "Waiting to retry");
		runner.InstallUpdater();
		runner.Network.Offline = true;
		var firstFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		runner.Network.OnFailure = _ => firstFailure.TrySetResult();

		// The clock never moves, so only the stop request can end the first pause.
		var run = runner.RunOnceAsync(new StoppedClock());
		await firstFailure.Task.WaitAsync(TimeSpan.FromSeconds(30));
		await Task.Delay(TimeSpan.FromSeconds(3));
		var attempted = runner.Network.Failures;
		File.WriteAllText(Path.Combine(runner.Paths.StateRoot, "update-stop.json"), "{}");
		Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(30)));
		Assert.Equal(1, attempted);
	}

	[Fact]
	public async Task RunOnceReportsADeliveryConflictInItsExitStatusAndCountsItOnce() {
		await using var fixture = await Fixture.CreateAsync();
		var created = await ImportDeploymentTestSupport.CreateAsync(fixture, "Deleted while edited", "base\n");
		await using var runner = await RunnerFixture.CreateAsync(fixture, "Exit status");
		Assert.Equal(0, await runner.RunOnceAsync());
		await File.WriteAllTextAsync(runner.File("Deleted while edited"), "unsent edit\n");
		_ = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/delete", new(Guid.NewGuid(), created.RevisionId!.Value));

		Assert.Equal(5, await runner.RunOnceAsync());
		Assert.Equal("unsent edit\n", await File.ReadAllTextAsync(runner.File("Deleted while edited")));
		var status = BackgroundServiceStatusStore.Read(runner.Paths, runner.DeviceId, DateTimeOffset.UtcNow)!;
		Assert.Equal("conflict", status.State);
		Assert.Equal(1, status.Conflicts);
	}

	[Fact]
	public async Task OfflineEditsQueueOnlyTheFoldersLatestStateAndARevertSendsNothing() {
		await using var fixture = await Fixture.CreateAsync();
		var created = await ImportDeploymentTestSupport.CreateAsync(fixture, "Superseded", "base\n");
		await using var runner = await RunnerFixture.CreateAsync(fixture, "Superseding runner");
		Assert.Equal(0, await runner.RunOnceAsync());
		var file = runner.File("Superseded");
		async Task<string[]> QueuedAsync() {
			await using var database = new Skillhold.SyncCore.LocalSyncDatabase(runner.Paths.StateDatabasePath);
			return (await database.ListOutstandingOutboxAsync(CancellationToken.None))
				.Select(entry => System.Text.Encoding.UTF8.GetString(entry.Snapshot.Files.Single().Content.Span)).ToArray();
		}

		runner.Network.Offline = true;
		await File.WriteAllTextAsync(file, "first\n");
		await runner.RunUntilOfflineRetriesAsync(2);
		Assert.Equal(["first\n"], await QueuedAsync());
		await File.WriteAllTextAsync(file, "base\n");
		await runner.RunUntilOfflineRetriesAsync(2);
		Assert.Empty(await QueuedAsync());
		await File.WriteAllTextAsync(file, "first\n");
		await runner.RunUntilOfflineRetriesAsync(2);
		Assert.Equal(["first\n"], await QueuedAsync());
		await File.WriteAllTextAsync(file, "second\n");
		await runner.RunUntilOfflineRetriesAsync(2);
		Assert.Equal(["second\n"], await QueuedAsync());

		runner.Network.Offline = false;
		Assert.Equal(0, await runner.RunOnceAsync());
		Assert.Equal("second\n", await fixture.Client.GetStringAsync($"/api/library/skills/{created.SkillId:D}/files/SKILL.md"));
		Assert.Empty((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts);
		Assert.Empty(await QueuedAsync());
	}

	[Fact]
	public async Task OneCycleCatchesUpOnMoreThanOnePageOfChanges() {
		await using var fixture = await Fixture.CreateAsync();
		var created = await ImportDeploymentTestSupport.CreateAsync(fixture, "Paged", "0");
		await using var agent = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Catching up");
		await agent.CycleAsync();
		var revision = created.RevisionId!.Value;
		for (var version = 1; version <= 120; version++) {
			revision = (await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
				$"/api/library/skills/{created.SkillId:D}/revisions",
				new(Guid.NewGuid(), revision, "Paged", ImportDeploymentTestSupport.Inputs(version.ToString(System.Globalization.CultureInfo.InvariantCulture)), null))).RevisionId!.Value;
		}
		await agent.CycleAsync();
		Assert.Equal("120", await File.ReadAllTextAsync(agent.File("Paged")));
	}

	[Fact]
	public async Task InstalledEditPreservesExplicitPermissionsAndDetectsNewWindowsScripts() {
		await using var fixture = await Fixture.CreateAsync();
		var tool = new LibraryFileInput("scripts/tool", Convert.ToBase64String("tool"u8), true);
		var script = new LibraryFileInput("scripts/run.sh", Convert.ToBase64String("#!/bin/sh\n"u8), true);
		var created = await fixture.SendOwnerMutationAsync<CreateSkillRequest, LibraryMutationResponse>("/api/library/skills",
			new(Guid.NewGuid(), "Executable", [.. ImportDeploymentTestSupport.Inputs("base"), tool, script]));
		await using var agent = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Script editor");
		await agent.CycleAsync();
		var disabled = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/revisions", new(Guid.NewGuid(), created.RevisionId!.Value, "Executable",
				[.. ImportDeploymentTestSupport.Inputs("base"), tool, script with { IsExecutable = false }]));
		await agent.CycleAsync();
		await File.WriteAllTextAsync(agent.File("Executable", "scripts/new"), "#!/bin/sh\n");
		await agent.CycleAsync();
		var detail = (await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{created.SkillId:D}"))!;
		Assert.NotEqual(disabled.RevisionId, detail.Skill.RevisionId);
		Assert.True(Assert.Single(detail.Files, file => file.RelativePath == tool.RelativePath).IsExecutable);
		Assert.False(Assert.Single(detail.Files, file => file.RelativePath == script.RelativePath).IsExecutable);
		Assert.Equal(OperatingSystem.IsWindows(), Assert.Single(detail.Files, file => file.RelativePath == "scripts/new").IsExecutable);
	}

	[Fact]
	public async Task RemovedFileSyncsButAMissingFolderIsRestoredInsteadOfDeleted() {
		await using var fixture = await Fixture.CreateAsync();
		var created = await ImportDeploymentTestSupport.CreateAsync(fixture, "Restore fixture", "kept\n", [0, 1, 255]);
		await using var first = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Editing computer");
		await using var second = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Receiving computer");
		await first.CycleAsync();
		await second.CycleAsync();
		Assert.True(File.Exists(second.File("Restore fixture", "assets/blob.bin")));

		File.Delete(first.File("Restore fixture", "assets/blob.bin"));
		await first.CycleAsync();
		await second.CycleAsync();
		Assert.False(File.Exists(second.File("Restore fixture", "assets/blob.bin")));
		Assert.Equal("kept\n", await File.ReadAllTextAsync(second.File("Restore fixture")));

		Directory.Delete(second.Directory("Restore fixture"), recursive: true);
		await second.RestartAsync();
		await second.CycleAsync();
		Assert.Equal("kept\n", await File.ReadAllTextAsync(second.File("Restore fixture")));
		Assert.Empty(await second.Sync.ListPendingAsync(CancellationToken.None));
		var detail = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{created.SkillId:D}");
		Assert.False(detail!.Skill.IsDeleted);
		await first.CycleAsync();
		Assert.Equal("kept\n", await File.ReadAllTextAsync(first.File("Restore fixture")));
	}

	[Theory]
	[InlineData(LibraryConflictResolution.KeepCanonical)]
	[InlineData(LibraryConflictResolution.UseIncoming)]
	[InlineData(LibraryConflictResolution.KeepBoth)]
	public async Task ServerResolutionReleasesConflictedComputerForLaterChanges(LibraryConflictResolution resolution) {
		await using var fixture = await Fixture.CreateAsync();
		var created = await ImportDeploymentTestSupport.CreateAsync(fixture, "Resolution fixture", "base");
		await using var agent = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Conflicted computer");
		await agent.CycleAsync();
		var file = agent.File("Resolution fixture");
		await File.WriteAllTextAsync(file, "incoming");
		var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/revisions",
			new(Guid.NewGuid(), created.RevisionId!.Value, "Resolution fixture",
				[new("SKILL.md", Convert.ToBase64String("winner"u8.ToArray()))], null));
		await agent.CycleAsync();
		Assert.Equal("incoming", await File.ReadAllTextAsync(file));
		var conflictedOutbox = Assert.Single(await agent.Sync.ListPendingAsync(CancellationToken.None),
			entry => entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
		var conflicts = await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts");
		var conflict = Assert.Single(conflicts!.Conflicts);
		Assert.Equal(conflict.ConflictId.ToString("D"), conflictedOutbox.LastErrorMessage);

		_ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
			$"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
			new(Guid.NewGuid(), winner.RevisionId!.Value, resolution,
				resolution == LibraryConflictResolution.KeepBoth ? "Preserved incoming" : null));
		await agent.RestartAsync();
		await agent.CycleAsync();
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal(resolution == LibraryConflictResolution.UseIncoming ? "incoming" : "winner",
			await File.ReadAllTextAsync(file));
		if (resolution == LibraryConflictResolution.KeepBoth)
			Assert.Equal("incoming", await File.ReadAllTextAsync(agent.File("Preserved incoming")));

		var current = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>(
			$"/api/library/skills/{created.SkillId:D}");
		_ = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/revisions",
			new(Guid.NewGuid(), current!.Skill.RevisionId, "Resolution fixture",
				[new("SKILL.md", Convert.ToBase64String("later"u8.ToArray()))], null));
		await agent.CycleAsync();
		Assert.Equal("later", await File.ReadAllTextAsync(file));

		await File.WriteAllTextAsync(file, "computer resumes");
		await agent.CycleAsync();
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("computer resumes", await fixture.Client.GetStringAsync(
			$"/api/library/skills/{created.SkillId:D}/files/SKILL.md"));
	}

	[Theory]
	[InlineData(LibraryConflictResolution.KeepCanonical)]
	[InlineData(LibraryConflictResolution.UseIncoming)]
	[InlineData(LibraryConflictResolution.KeepBoth)]
	public async Task ResolutionOfAnotherComputersConflictDoesNotReleaseLocalConflict(LibraryConflictResolution resolution) {
		await using var fixture = await Fixture.CreateAsync();
		var created = await ImportDeploymentTestSupport.CreateAsync(fixture, "Shared conflict", "base");
		await using var first = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "First conflicted computer");
		await using var second = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Second conflicted computer");
		await first.CycleAsync();
		await second.CycleAsync();
		await File.WriteAllTextAsync(first.File("Shared conflict"), "first incoming");
		await File.WriteAllTextAsync(second.File("Shared conflict"), "second incoming");
		var winner = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/revisions",
			new(Guid.NewGuid(), created.RevisionId!.Value, "Shared conflict",
				[new("SKILL.md", Convert.ToBase64String("winner"u8.ToArray()))]));
		await first.CycleAsync();
		await second.CycleAsync();
		var conflicts = (await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts;
		Assert.Equal(2, conflicts.Count);
		var firstConflict = Assert.Single(await first.Sync.ListPendingAsync(CancellationToken.None),
			entry => entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
		var ownConflict = Guid.Parse(firstConflict.LastErrorMessage!);
		var otherConflict = Assert.Single(conflicts, conflict => conflict.ConflictId != ownConflict);
		_ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
			$"/api/library/conflicts/{otherConflict.ConflictId:D}/resolve",
			new(Guid.NewGuid(), winner.RevisionId!.Value, resolution,
				resolution == LibraryConflictResolution.KeepBoth ? "Other incoming" : null));
		await first.CycleAsync();
		Assert.Equal("first incoming", await File.ReadAllTextAsync(first.File("Shared conflict")));
		Assert.Contains(await first.Sync.ListPendingAsync(CancellationToken.None),
			entry => entry.OperationId == firstConflict.OperationId && entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
		var current = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{created.SkillId:D}");
		_ = await fixture.SendOwnerMutationAsync<ResolveLibraryConflictRequest, LibraryMutationResponse>(
			$"/api/library/conflicts/{ownConflict:D}/resolve",
			new(Guid.NewGuid(), current!.Skill.RevisionId, LibraryConflictResolution.KeepCanonical));
		await first.CycleAsync();
		Assert.DoesNotContain(await first.Sync.ListPendingAsync(CancellationToken.None),
			entry => entry.OperationId == firstConflict.OperationId);
		Assert.Equal(await fixture.Client.GetStringAsync($"/api/library/skills/{created.SkillId:D}/files/SKILL.md"),
			await File.ReadAllTextAsync(first.File("Shared conflict")));
	}

	[Fact]
	public async Task ForegroundServiceStartedOfflineReconnectsWhenServerReturns() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-offline-start-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var serverUri = new Uri($"http://127.0.0.1:{ReservePort()}");
		Process? server = null;
		Process? service = null;
		Task<string>? serverOutput = null;
		Task<string>? serverError = null;
		Task<string>? serviceOutput = null;
		Task<string>? serviceError = null;
		try {
			server = StartServerProcess(root, serverUri);
			serverOutput = server.StandardOutput.ReadToEndAsync();
			serverError = server.StandardError.ReadToEndAsync();
			using var client = new HttpClient { BaseAddress = serverUri };
			await WaitForServerAsync(client, server, serverOutput, serverError);
			var session = await SetupOwnerAsync(client);
			var device = await EnrollAsync(client, session.CsrfToken!, "Offline start");
			using var create = new HttpRequestMessage(HttpMethod.Post, "/api/library/skills") {
				Content = JsonContent.Create(new CreateSkillRequest(
					Guid.NewGuid(), "Reconnect fixture",
					[new LibraryFileInput("SKILL.md", Convert.ToBase64String("reconnected\n"u8.ToArray()))], null)),
			};
			create.Headers.Add("X-CSRF-Token", session.CsrfToken!);
			using var created = await client.SendAsync(create);
			created.EnsureSuccessStatusCode();
			var paths = BackgroundServicePaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data"));
			await BackgroundServiceConfigStore.SaveAsync(paths,
				new(serverUri, device.DeviceId, "Offline start", device.Credential,
					device.CredentialExpiresAt, device.NegotiatedProtocol, AllowInsecureHttp: true),
				CancellationToken.None);

			server.Kill(entireProcessTree: true);
			await server.WaitForExitAsync();
			await Task.WhenAll(serverOutput, serverError);
			server.Dispose();
			server = null;
			serverOutput = null;
			serverError = null;

			// Run from the app output, which carries the SignalR dependencies used by continuous mode.
			var agentAssembly = Path.GetFullPath(Path.Combine(
				AppContext.BaseDirectory, "../../../../../apps/agent/bin",
				new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name,
				"net10.0/Skillhold.Agent.dll"));
			var start = DotnetProcess(agentAssembly);
			start.Environment["SKILLHOLD_TARGET_HOME"] = Path.Combine(paths.DataRoot, "target-home");
			start.ArgumentList.Add("run");
			start.ArgumentList.Add("--config-root");
			start.ArgumentList.Add(paths.ConfigRoot);
			start.ArgumentList.Add("--data-root");
			start.ArgumentList.Add(paths.DataRoot);
			service = Process.Start(start)!;
			serviceOutput = service.StandardOutput.ReadToEndAsync();
			serviceError = service.StandardError.ReadToEndAsync();
			await Task.Delay(TimeSpan.FromSeconds(2));
			Assert.False(service.HasExited, "Service exited while the server was offline.");

			server = StartServerProcess(root, serverUri);
			serverOutput = server.StandardOutput.ReadToEndAsync();
			serverError = server.StandardError.ReadToEndAsync();
			await WaitForServerAsync(client, server, serverOutput, serverError);
			var deadline = Stopwatch.StartNew();
			string[] downloaded;
			do {
				Assert.False(service.HasExited, service.HasExited ? await serviceError : "Service exited after restart.");
				var installed = Path.Combine(paths.DataRoot, "target-home", ".agents", "skills");
				downloaded = Directory.Exists(installed)
					? Directory.GetFiles(installed, "SKILL.md", SearchOption.AllDirectories)
					: [];
				if (downloaded.Length > 0) break;
				await Task.Delay(100);
			} while (deadline.Elapsed < TimeSpan.FromSeconds(15));

			var skillFile = Assert.Single(downloaded);
			Assert.Equal("reconnected\n", await File.ReadAllTextAsync(skillFile));
		} finally {
			if (service is not null) {
				if (!service.HasExited) service.Kill(entireProcessTree: true);
				await service.WaitForExitAsync();
				if (serviceOutput is not null && serviceError is not null)
					await Task.WhenAll(serviceOutput, serviceError);
				service.Dispose();
			}
			if (server is not null) {
				if (!server.HasExited) server.Kill(entireProcessTree: true);
				await server.WaitForExitAsync();
				if (serverOutput is not null && serverError is not null)
					await Task.WhenAll(serverOutput, serverError);
				server.Dispose();
			}
			var cleanupTimer = Stopwatch.StartNew();
			while (Directory.Exists(root)) {
				try {
					Directory.Delete(root, recursive: true);
					break;
				} catch (IOException) when (OperatingSystem.IsWindows() && cleanupTimer.Elapsed < TimeSpan.FromSeconds(5)) {
					await Task.Delay(100);
				}
			}
		}
	}

	[Fact]
	public async Task TwoForegroundProcessesConvergeAcrossRestart() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-process-sync-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		var port = ReservePort();
		var serverUri = new Uri($"http://127.0.0.1:{port}");
		using var server = StartServerProcess(root, serverUri);
		var serverOutput = server.StandardOutput.ReadToEndAsync();
		var serverError = server.StandardError.ReadToEndAsync();
		try {
			using var client = new HttpClient { BaseAddress = serverUri };
			await WaitForServerAsync(client, server, serverOutput, serverError);
			var session = await SetupOwnerAsync(client);
			var first = await EnrollAsync(client, session.CsrfToken!, "Process A");
			var second = await EnrollAsync(client, session.CsrfToken!, "Process B");
			var firstPaths = BackgroundServicePaths.Resolve(
				Path.Combine(root, "a-config"),
				Path.Combine(root, "a-data"));
			var secondPaths = BackgroundServicePaths.Resolve(
				Path.Combine(root, "b-config"),
				Path.Combine(root, "b-data"));
			await BackgroundServiceConfigStore.SaveAsync(
				firstPaths,
				new(serverUri, first.DeviceId, "Process A", first.Credential, first.CredentialExpiresAt, first.NegotiatedProtocol, AllowInsecureHttp: true),
				CancellationToken.None);
			await BackgroundServiceConfigStore.SaveAsync(
				secondPaths,
				new(serverUri, second.DeviceId, "Process B", second.Credential, second.CredentialExpiresAt, second.NegotiatedProtocol, AllowInsecureHttp: true),
				CancellationToken.None);
			using var create = new HttpRequestMessage(HttpMethod.Post, "/api/library/skills") {
				Content = JsonContent.Create(new CreateSkillRequest(Guid.NewGuid(), "Process fixture",
					[new LibraryFileInput("SKILL.md", Convert.ToBase64String(new byte[] { 0, 1, 2, 13, 10, 128, 254, 255 }))], null)),
			};
			create.Headers.Add("X-CSRF-Token", session.CsrfToken!);
			using (var created = await client.SendAsync(create)) created.EnsureSuccessStatusCode();
			static string Installed(BackgroundServicePaths paths) =>
				Path.Combine(paths.DataRoot, "target-home", ".agents", "skills", "Process fixture", "SKILL.md");

			var firstRun = await RunBackgroundServiceProcessAsync(firstPaths);
			Assert.True(firstRun.ExitCode == 0, firstRun.Output + firstRun.Error);
			await File.WriteAllBytesAsync(Installed(firstPaths), new byte[] { 3, 13, 10, 0, 255 });
			var restart = await RunBackgroundServiceProcessAsync(firstPaths);
			Assert.True(restart.ExitCode == 0, restart.Output + restart.Error);
			var secondRun = await RunBackgroundServiceProcessAsync(secondPaths);
			Assert.True(secondRun.ExitCode == 0, secondRun.Output + secondRun.Error);

			Assert.Equal(new byte[] { 3, 13, 10, 0, 255 }, await File.ReadAllBytesAsync(Installed(secondPaths)));
		} finally {
			if (!server.HasExited) {
				server.Kill(entireProcessTree: true);
			}

			await server.WaitForExitAsync();
			await Task.WhenAll(serverOutput, serverError);

			var cleanupTimer = Stopwatch.StartNew();
			while (Directory.Exists(root)) {
				try {
					Directory.Delete(root, recursive: true);
					break;
				} catch (IOException) when (OperatingSystem.IsWindows() && cleanupTimer.Elapsed < TimeSpan.FromSeconds(5)) {
					// Windows can briefly retain file handles after the external server exits.
					await Task.Delay(100);
				}
			}
		}
	}

	[Fact]
	public async Task RenameAndDeleteAgainstOfflineEditsKeepTheEditedFolders() {
		await using var fixture = await Fixture.CreateAsync();
		var renamedSkill = await ImportDeploymentTestSupport.CreateAsync(fixture, "Rename fixture", "base rename\n");
		var deletedSkill = await ImportDeploymentTestSupport.CreateAsync(fixture, "Delete fixture", "base delete\n");
		await using var agent = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Offline editor");
		await agent.CycleAsync();
		await File.WriteAllTextAsync(agent.File("Rename fixture"), "offline rename edit\n");
		await File.WriteAllTextAsync(agent.File("Delete fixture"), "offline delete edit\n");
		_ = await fixture.SendOwnerMutationAsync<RenameSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{renamedSkill.SkillId:D}/rename",
			new(Guid.NewGuid(), renamedSkill.RevisionId!.Value, "Renamed on server"));
		_ = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{deletedSkill.SkillId:D}/delete",
			new(Guid.NewGuid(), deletedSkill.RevisionId!.Value));
		await agent.CycleAsync();
		await agent.RestartAsync();
		await agent.CycleAsync();

		Assert.Equal("offline rename edit\n", await File.ReadAllTextAsync(agent.File("Rename fixture")));
		Assert.Equal("offline delete edit\n", await File.ReadAllTextAsync(agent.File("Delete fixture")));
		Assert.False(Directory.Exists(agent.Directory("Renamed on server")));
		var conflict = Assert.Single(await agent.Sync.ListPendingAsync(CancellationToken.None),
			entry => entry.State == Skillhold.SyncCore.LocalOutboxState.Conflict);
		Assert.Equal(renamedSkill.SkillId, conflict.SkillId.Value);
		// A deletion cannot accept the edit, so the computer offers keep or discard instead.
		var observed = (await agent.Api.GetDeploymentsAsync(CancellationToken.None)).Observed;
		Assert.Equal("conflict", Assert.Single(observed, item => item.SkillId == deletedSkill.SkillId).Status);
	}

	[Fact]
	public async Task RemoteRenameMovesTheCleanFolderThroughLaterChanges() {
		await using var fixture = await Fixture.CreateAsync();
		var created = await ImportDeploymentTestSupport.CreateAsync(fixture, "Original name", "base\n");
		await using var agent = await ImportDeploymentTestSupport.DeploymentTestAgent.CreateAsync(fixture, "Rename observer");
		await agent.CycleAsync();
		Assert.Equal("base\n", await File.ReadAllTextAsync(agent.File("Original name")));

		var renamed = await fixture.SendOwnerMutationAsync<RenameSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/rename",
			new(Guid.NewGuid(), created.RevisionId!.Value, "Synchronized name"));
		await agent.CycleAsync();
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.False(Directory.Exists(agent.Directory("Original name")));
		var file = agent.File("Synchronized name");
		Assert.Equal("base\n", await File.ReadAllTextAsync(file));

		_ = await fixture.SendOwnerMutationAsync<PublishSkillRevisionRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/revisions",
			new(Guid.NewGuid(), renamed.RevisionId!.Value, "Synchronized name",
				[new("SKILL.md", Convert.ToBase64String("remote update\n"u8.ToArray()))], null));
		await agent.CycleAsync();
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.Equal("remote update\n", await File.ReadAllTextAsync(file));

		await File.WriteAllTextAsync(file, "local edit\n");
		await agent.CycleAsync();
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		var detail = await fixture.Client.GetFromJsonAsync<LibrarySkillDetail>($"/api/library/skills/{created.SkillId:D}");
		Assert.Equal("Synchronized name", detail!.Skill.Name);
		Assert.Equal("local edit\n", await fixture.Client.GetStringAsync(
			$"/api/library/skills/{created.SkillId:D}/files/SKILL.md"));

		_ = await fixture.SendOwnerMutationAsync<DeleteSkillRequest, LibraryMutationResponse>(
			$"/api/library/skills/{created.SkillId:D}/delete",
			new(Guid.NewGuid(), detail.Skill.RevisionId));
		await agent.CycleAsync();
		Assert.Empty(await agent.Sync.ListPendingAsync(CancellationToken.None));
		Assert.False(Directory.Exists(agent.Directory("Synchronized name")));
	}

	/// <summary>Drives the real background runner against the in-process server with a switchable network.</summary>
	private sealed class RunnerFixture : IAsyncDisposable {
		private readonly BackgroundServiceConfig config;
		private readonly BackgroundServiceApiClient api;
		private readonly string home;
		private RunnerFixture(BackgroundServicePaths paths, BackgroundServiceConfig config, BackgroundServiceApiClient api,
			string home, SwitchableNetwork network) {
			Paths = paths;
			this.config = config;
			this.api = api;
			this.home = home;
			Network = network;
		}
		public BackgroundServicePaths Paths { get; }
		public SwitchableNetwork Network { get; }
		public Guid DeviceId => config.DeviceId;
		public string File(string name) => Path.Combine(home, ".agents", "skills", name, "SKILL.md");

		public static async Task<RunnerFixture> CreateAsync(Fixture fixture, string name) {
			var enrolled = await fixture.EnrollAsync(name);
			var (paths, options, home) = ImportDeploymentTestSupport.IsolatedAgent(fixture.Root);
			Directory.CreateDirectory(paths.ConfigRoot);
			await System.IO.File.WriteAllTextAsync(Path.Combine(paths.ConfigRoot, "targets.json"), JsonSerializer.Serialize(options));
			var network = new SwitchableNetwork();
			return new(paths, new(fixture.Client.BaseAddress!, enrolled.DeviceId, name, enrolled.Credential,
				enrolled.CredentialExpiresAt, enrolled.NegotiatedProtocol, AllowInsecureHttp: true),
				fixture.CreateApi(enrolled.Credential, network), home, network);
		}

		/// <summary>Lets the runner receive updates, like an installed release.</summary>
		public void InstallUpdater() {
			var install = Path.Combine(Paths.DataRoot, "app");
			Directory.CreateDirectory(install);
			Directory.CreateDirectory(Paths.StateRoot);
			using var signer = System.Security.Cryptography.RSA.Create(3072);
			var key = Path.Combine(Paths.ConfigRoot, "release-public-key.pem");
			var helper = Path.Combine(install, "helper");
			System.IO.File.WriteAllText(key, signer.ExportSubjectPublicKeyInfoPem());
			System.IO.File.WriteAllText(helper, "fixture");
			Skillhold.Updater.UpdateFiles.Write(Path.Combine(Paths.ConfigRoot, "update-config.json"),
				new Skillhold.Updater.UpdateInstallation(install, Paths.ConfigRoot, Paths.DataRoot, Paths.StateRoot,
					"http://127.0.0.1:1/releases", key, helper, "1.0.0", "process", FixtureMode: true));
		}

		public async Task<int> RunOnceAsync(TimeProvider? clock = null) {
			await using var runner = new BackgroundServiceRunner(Paths, config, api, clock);
			return await runner.RunAsync(true, CancellationToken.None);
		}

		/// <summary>Starts the runner offline and stops it once it has retried the given number of times.</summary>
		public async Task RunUntilOfflineRetriesAsync(int failures) {
			using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
			Network.Failures = 0;
			Network.OnFailure = count => { if (count >= failures) stop.Cancel(); };
			await using var runner = new BackgroundServiceRunner(Paths, config, api);
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(true, stop.Token));
			Assert.True(Network.Failures >= failures);
		}

		public ValueTask DisposeAsync() {
			api.Dispose();
			return ValueTask.CompletedTask;
		}
	}

	private sealed class StoppedClock : TimeProvider {
		public override long GetTimestamp() => 0;
	}

	private sealed class SwitchableNetwork : DelegatingHandler {
		public System.Collections.Concurrent.ConcurrentQueue<string> Requested { get; } = new();
		public volatile bool Offline;
		public volatile string? OfflinePath;
		public int Failures;
		public Action<int>? OnFailure;
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			Requested.Enqueue(request.RequestUri!.AbsolutePath);
			if (!Offline && request.RequestUri.AbsolutePath != OfflinePath) return base.SendAsync(request, cancellationToken);
			var failures = Interlocked.Increment(ref Failures);
			OnFailure?.Invoke(failures);
			throw new HttpRequestException("Synthetic network outage.");
		}
	}

	private static async Task<SessionResponse> SetupOwnerAsync(HttpClient client) {
		using var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup") {
			Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
		};
		setup.Headers.Add("X-Skillhold-Bootstrap", BootstrapSecret);
		using var response = await client.SendAsync(setup);
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
	}

	private static async Task<ClaimPairingResponse> EnrollAsync(
		HttpClient client,
		string csrfToken,
		string name) {
		using var begin = await client.PostAsJsonAsync(
			"/api/pairings",
			new BeginPairingRequest(
				name,
				"fixture-process",
				"0.3.0-test",
				new ProtocolRange(1, 1, 1),
				["shared-library-sync-v1"]));
		begin.EnsureSuccessStatusCode();
		var pairing = (await begin.Content.ReadFromJsonAsync<BeginPairingResponse>())!;
		using var approve = new HttpRequestMessage(HttpMethod.Post, $"/api/pairings/{pairing.PairingId:D}/approve");
		approve.Headers.Add("X-CSRF-Token", csrfToken);
		using var approved = await client.SendAsync(approve);
		approved.EnsureSuccessStatusCode();
		using var claim = Fixture.DeviceRequest(
			pairing.PendingSecret,
			HttpMethod.Post,
			$"/api/pairings/{pairing.PairingId:D}/claim");
		using var claimed = await client.SendAsync(claim);
		claimed.EnsureSuccessStatusCode();
		return (await claimed.Content.ReadFromJsonAsync<ClaimPairingResponse>())!;
	}

	private static Process StartServerProcess(string root, Uri serverUri) {
		var start = DotnetProcess(typeof(Skillhold.Server.Program).Assembly.Location);
		start.ArgumentList.Add("--urls");
		start.ArgumentList.Add(serverUri.ToString());
		start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
		start.Environment["Authority__DatabasePath"] = Path.Combine(root, "authority.sqlite3");
		start.Environment["Authority__BootstrapSecret"] = BootstrapSecret;
		start.Environment["Authority__AllowInsecureCookies"] = "true";
		start.Environment["Library__StoreRoot"] = Path.Combine(root, "store");
		return Process.Start(start) ?? throw new InvalidOperationException("The server process did not start.");
	}

	private static async Task<(int ExitCode, string Output, string Error)> RunBackgroundServiceProcessAsync(
		BackgroundServicePaths paths) {
		var start = DotnetProcess(typeof(Skillhold.Agent.Program).Assembly.Location);
		start.Environment["SKILLHOLD_TARGET_HOME"] = Path.Combine(paths.DataRoot, "target-home");
		start.ArgumentList.Add("run");
		start.ArgumentList.Add("--once");
		start.ArgumentList.Add("--config-root");
		start.ArgumentList.Add(paths.ConfigRoot);
		start.ArgumentList.Add("--data-root");
		start.ArgumentList.Add(paths.DataRoot);
		using var process = Process.Start(start) ?? throw new InvalidOperationException("The background service process did not start.");
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
		return (process.ExitCode, await output, await error);
	}

	private static ProcessStartInfo DotnetProcess(string assemblyPath) {
		var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ??
			Environment.ProcessPath ??
			"dotnet";
		var start = new ProcessStartInfo(host) {
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			WorkingDirectory = Path.GetDirectoryName(assemblyPath)!,
		};
		start.ArgumentList.Add(assemblyPath);
		return start;
	}

	private static int ReservePort() {
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
	}

	private static async Task WaitForServerAsync(
		HttpClient client,
		Process server,
		Task<string> output,
		Task<string> error) {
		for (var attempt = 0; attempt < 100; attempt++) {
			if (server.HasExited) {
				throw new InvalidOperationException(
					$"Server exited with {server.ExitCode}. Output: {await output} Error: {await error}");
			}

			try {
				using var response = await client.GetAsync("/api/bootstrap");
				if (response.IsSuccessStatusCode) {
					return;
				}
			} catch (HttpRequestException) {
			}

			await Task.Delay(50);
		}

		throw new TimeoutException("The server process did not become ready.");
	}

	internal sealed class Fixture : IAsyncDisposable {
		private readonly string root;
		private readonly ServerTestFactory factory;

		private Fixture(string root, ServerTestFactory factory, HttpClient client, string csrfToken) {
			this.root = root;
			this.factory = factory;
			Client = client;
			CsrfToken = csrfToken;
		}

		public HttpClient Client { get; }

		public string Root => root;

		public string CsrfToken { get; }

		public static async Task<Fixture> CreateAsync() {
			var root = Path.Combine(Path.GetTempPath(), $"skillhold-device-sync-{Guid.NewGuid():N}");
			Directory.CreateDirectory(root);
			var factory = new ServerTestFactory(root, new Dictionary<string, string?> { ["Authority:BootstrapSecret"] = BootstrapSecret });
			var client = factory.CreateClient();
			using var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup") {
				Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
			};
			setup.Headers.Add("X-Skillhold-Bootstrap", BootstrapSecret);
			using var setupResponse = await client.SendAsync(setup);
			setupResponse.EnsureSuccessStatusCode();
			var session = await setupResponse.Content.ReadFromJsonAsync<SessionResponse>();
			return new(root, factory, client, session!.CsrfToken!);
		}

		public async Task<ClaimPairingResponse> EnrollAsync(string name) {
			using var beginResponse = await Client.PostAsJsonAsync(
				"/api/pairings",
				new BeginPairingRequest(
					name,
					"fixture-linux",
					"0.3.0-test",
					new ProtocolRange(1, 1, 1),
					["shared-library-sync-v1"]));
			beginResponse.EnsureSuccessStatusCode();
			var pairing = (await beginResponse.Content.ReadFromJsonAsync<BeginPairingResponse>())!;

			using var approve = new HttpRequestMessage(
				HttpMethod.Post,
				$"/api/pairings/{pairing.PairingId:D}/approve");
			approve.Headers.Add("X-CSRF-Token", CsrfToken);
			using var approveResponse = await Client.SendAsync(approve);
			approveResponse.EnsureSuccessStatusCode();

			using var claim = DeviceRequest(
				pairing.PendingSecret,
				HttpMethod.Post,
				$"/api/pairings/{pairing.PairingId:D}/claim");
			using var claimResponse = await Client.SendAsync(claim);
			claimResponse.EnsureSuccessStatusCode();
			return (await claimResponse.Content.ReadFromJsonAsync<ClaimPairingResponse>())!;
		}

		public async Task RevokeAsync(Guid deviceId) {
			using var revoke = new HttpRequestMessage(HttpMethod.Post, $"/api/devices/{deviceId:D}/revoke");
			revoke.Headers.Add("X-CSRF-Token", CsrfToken);
			using var response = await Client.SendAsync(revoke);
			response.EnsureSuccessStatusCode();
		}

		public async Task<TResponse> SendDeviceAsync<TRequest, TResponse>(
			string credential,
			HttpMethod method,
			string path,
			TRequest? body) {
			using var request = DeviceRequest(credential, method, path, body is null ? null : JsonContent.Create(body));
			using var response = await Client.SendAsync(request);
			var detail = await response.Content.ReadAsStringAsync();
			Assert.True(response.IsSuccessStatusCode, detail);
			return (await response.Content.ReadFromJsonAsync<TResponse>())!;
		}

		public async Task SendDeviceNoContentAsync<TRequest>(string credential, string path, TRequest body) {
			using var request = DeviceRequest(credential, HttpMethod.Post, path, JsonContent.Create(body));
			using var response = await Client.SendAsync(request);
			Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		}

		public async Task<TResponse> SendOwnerMutationAsync<TRequest, TResponse>(string path, TRequest body) {
			using var request = new HttpRequestMessage(HttpMethod.Post, path) {
				Content = JsonContent.Create(body),
			};
			request.Headers.Add("X-CSRF-Token", CsrfToken);
			using var response = await Client.SendAsync(request);
			var detail = await response.Content.ReadAsStringAsync();
			Assert.True(response.IsSuccessStatusCode, detail);
			return (await response.Content.ReadFromJsonAsync<TResponse>())!;
		}

		public static HttpRequestMessage DeviceRequest(
			string credential,
			HttpMethod method,
			string path,
			HttpContent? content = null) {
			var request = new HttpRequestMessage(method, path) { Content = content };
			request.Headers.Authorization = new("Bearer", credential);
			request.Headers.Add("X-Skillhold-Protocol", "1");
			return request;
		}

		public HubConnection CreateHubConnection(string credential) =>
			new HubConnectionBuilder()
				.WithUrl(
					new Uri(Client.BaseAddress!, "/hubs/device-events"),
					options => {
						options.Transports = HttpTransportType.LongPolling;
						options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
						options.Headers.Add("Authorization", $"Bearer {credential}");
						options.Headers.Add("X-Skillhold-Protocol", "1");
					})
				.Build();

		public BackgroundServiceApiClient CreateApi(string credential, DelegatingHandler? handler = null) {
			var transport = factory.Server.CreateHandler();
			if (handler is not null) {
				handler.InnerHandler = transport;
				transport = handler;
			}
			return new(Client.BaseAddress!, credential, transport);
		}

		public async ValueTask DisposeAsync() {
			Client.Dispose();
			await factory.DisposeAsync();
			if (Directory.Exists(root)) {
				Directory.Delete(root, recursive: true);
			}
		}
	}

}