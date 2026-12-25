using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Devices;
using Skillhold.Server.Library;

namespace Skillhold.Runtime.Tests;

public sealed class DeploymentApiIntegrationTests {
	private const string BootstrapSecret = "fixture-deployment-bootstrap-secret";
	private const string OwnerPassword = "fixture-deployment-owner-password";

	private static void AssertReport(DeploymentObservation expected, DeploymentObservation actual) {
		Assert.False(actual.NeedsAttention);
		Assert.Equal(["keep-local"], actual.AllowedActions);
		Assert.Equal(expected, actual with { NeedsAttention = null, AllowedActions = null });
	}

	[Fact]
	public async Task KeepLocalRequiresCurrentConfirmationAndDeviceCannotChooseActions() {
		await using var fixture = await Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Fixture computer");
		var shared = await fixture.CreateSharedAsync();
		async Task<DeploymentObservation> ReadAsync() => Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).Observed);
		var follow = await ReadAsync();
		var request = new DeviceSkillActionRequest(Guid.NewGuid(), follow.OperationId, "keep-local", shared.RevisionId!.Value);
		await fixture.ActionAsync($"/api/devices/{device.DeviceId:D}/deployment/skills/{shared.SkillId:D}/action", request);
		var offline = await ReadAsync();
		Assert.Equal("offline", offline.Status);
		Assert.Empty(offline.AllowedActions!);
		var copy = new LocalSkillInventoryItem(Guid.NewGuid(), "fixture", Guid.NewGuid(), "personal", "available",
			SharedSkillId: shared.SkillId, Relationship: "exception");
		await fixture.ReportAsync(device.Credential, new([], [copy]));
		await fixture.ObserveAsync(device.Credential, follow with { Status = "local" });
		var pending = await ReadAsync();
		Assert.Equal("pending", pending.Status);
		Assert.Empty(pending.AllowedActions!);
		await fixture.ObserveAsync(device.Credential, pending with { Status = "conflict", NeedsAttention = false, AllowedActions = ["discard-local"] });
		var conflict = await ReadAsync();
		Assert.True(conflict.NeedsAttention);
		Assert.Equal("conflict", conflict.Status);
		Assert.Equal(["use-shared", "use-local-everywhere"], conflict.AllowedActions);
		await fixture.ObserveAsync(device.Credential, pending with { Status = "local" });
		var confirmed = await ReadAsync();
		Assert.False(confirmed.NeedsAttention);
		Assert.Equal("local", confirmed.Status);
		Assert.Equal(copy.SkillId, confirmed.LocalSkillId);
		Assert.Equal(copy.RevisionId, confirmed.LocalRevisionId);
		Assert.Equal(["use-shared", "use-local-everywhere"], confirmed.AllowedActions);
	}

	[Fact]
	public async Task ResolvedConflictStopsNeedingAttentionBeforeTheDeviceReportsAgain() {
		await using var fixture = await Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Fixture computer");
		var shared = await fixture.CreateSharedAsync();
		PublishSkillRevisionRequest Edit(string text) => new(Guid.NewGuid(), shared.RevisionId!.Value, "synthetic-shared",
			[new("SKILL.md", Convert.ToBase64String(Encoding.UTF8.GetBytes(text)))]);
		var revisions = $"/api/library/skills/{shared.SkillId:D}/revisions";
		using (var published = await fixture.OwnerPostAsync(revisions, Edit("# Dashboard"))) published.EnsureSuccessStatusCode();
		using (var request = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, $"/api/devices/me/library/skills/{shared.SkillId:D}/revisions", JsonContent.Create(Edit("# Device"))))
		using (var published = await fixture.DeviceClient.SendAsync(request)) published.EnsureSuccessStatusCode();
		await fixture.ReportAsync(device.Credential, new([], []));
		async Task<DeploymentObservation> ReadAsync() => Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).Observed);
		var reported = await ReadAsync() with { Status = "conflict", ErrorCode = "versions_differ" };
		await fixture.ObserveAsync(device.Credential, reported);
		Assert.True((await ReadAsync()).NeedsAttention);

		var conflict = Assert.Single((await fixture.Client.GetFromJsonAsync<LibraryConflictListResponse>("/api/library/conflicts"))!.Conflicts);
		using (var resolved = await fixture.OwnerPostAsync($"/api/library/conflicts/{conflict.ConflictId:D}/resolve",
			new ResolveLibraryConflictRequest(Guid.NewGuid(), conflict.CanonicalRevisionId, LibraryConflictResolution.UseIncoming, null)))
			resolved.EnsureSuccessStatusCode();
		// A sync pass uploads the inventory first, so a newer one says nothing about this skill yet.
		await fixture.ReportAsync(device.Credential, new([], []));
		var waiting = await ReadAsync();
		Assert.Equal("pending", waiting.Status);
		Assert.False(waiting.NeedsAttention);

		await fixture.ObserveAsync(device.Credential, reported);
		Assert.True((await ReadAsync()).NeedsAttention);
	}

	[Fact]
	public async Task InventoryDescriptionsAreOptionalAndBounded() {
		await using var fixture = await Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Fixture device");
		async Task<HttpStatusCode> ReportAsync(object skill) {
			using var request = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, "/api/devices/me/deployment/inventory",
				JsonContent.Create(new { targets = Array.Empty<object>(), localSkills = new[] { skill } }));
			using var response = await fixture.DeviceClient.SendAsync(request);
			return response.StatusCode;
		}
		async Task<string?> StoredAsync() => Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).LocalSkills).Description;
		var id = Guid.NewGuid();
		// Device versions before descriptions send no such member.
		Assert.Equal(HttpStatusCode.NoContent, await ReportAsync(new { skillId = id, name = "fixture", revisionId = id, kind = "personal", status = "available" }));
		Assert.Null(await StoredAsync());
		var limit = new string('a', LocalSkillInventoryItem.MaxDescriptionLength);
		var current = new LocalSkillInventoryItem(id, "fixture", id, "personal", "available", Description: limit);
		Assert.Equal(HttpStatusCode.NoContent, await ReportAsync(current));
		Assert.Equal(limit, await StoredAsync());
		Assert.Equal(HttpStatusCode.BadRequest, await ReportAsync(current with { Description = limit + "a" }));
	}

	[Theory]
	[InlineData("managed")]
	[InlineData("plugin")]
	public async Task LegacyInventoryAndCoupledReportsAreStillAccepted(string kind) {
		await using var fixture = await Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Fixture legacy device");
		await fixture.CreateSharedAsync();
		var observation = Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).Observed);
		var id = Guid.NewGuid();
		using var request = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, "/api/devices/me/deployment/inventory",
			JsonContent.Create(new {
				targets = Array.Empty<object>(),
				localSkills = new[] {
				new { skillId = id, name = "legacy", kind, status = "available", relationship = "alias", sourceSkillId = Guid.NewGuid() }
			}
			}));
		using var response = await fixture.DeviceClient.SendAsync(request);
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		var stored = Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).LocalSkills);
		Assert.Equal(kind, stored.Kind);
		Assert.Equal("alias", stored.Relationship);
		await fixture.ObserveAsync(device.Credential, observation with { Status = "coupled" });
	}

	[Theory]
	[InlineData("pending", "revision_pending", false)]
	[InlineData("pending", "publishing_local_version", false)]
	[InlineData("pending", "unknown_error", true)]
	[InlineData("conflict", null, true)]
	[InlineData("failed", null, true)]
	[InlineData("pending", null, false)]
	public async Task OnlyUnexpectedReportsNeedAttention(string status, string? errorCode, bool expected) {
		await using var fixture = await Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Fixture computer");
		await fixture.CreateSharedAsync();
		var follow = Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).Observed);
		await fixture.ObserveAsync(device.Credential, follow with { Status = status, ErrorCode = errorCode });
		Assert.Equal(expected, Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).Observed).NeedsAttention);
	}

	[Fact]
	public async Task OnlyOwnerCanChangeScopeAndStaleActionsCannotReplaceNewerState() {
		await using var fixture = await Fixture.CreateAsync();
		var first = await fixture.EnrollAsync("Fixture device one");
		var second = await fixture.EnrollAsync("Fixture device two");
		var shared = await fixture.CreateSharedAsync();
		var localId = Guid.NewGuid();
		var localRevision = Guid.NewGuid();
		await fixture.ReportAsync(first.Credential, new(
			[new("agents", "available", "/fixture/home/.agents/skills", ["/fixture/home/.agents/skills"], [], null)],
			[new(localId, "synthetic-shared", localRevision, "personal", "available", Location: "/fixture/home/.agents/skills/synthetic-shared")]));
		await fixture.ReportAsync(second.Credential, new([], []));
		var firstState = await fixture.OwnerStateAsync(first.DeviceId);
		Assert.Single(firstState.LocalSkills);
		Assert.Empty((await fixture.OwnerStateAsync(second.DeviceId)).LocalSkills);
		var automatic = Assert.Single(firstState.Desired);
		Assert.Equal("agents", automatic.TargetId);
		Assert.Equal("follow", automatic.Action);
		var path = $"/api/devices/{first.DeviceId:D}/deployment/skills/{shared.SkillId:D}/action";
		var initial = new DeviceSkillActionRequest(Guid.NewGuid(), automatic.OperationId, "keep-local", shared.RevisionId!.Value, localRevision, localId);
		using (var deviceAttempt = Fixture.DeviceRequest(first.Credential, HttpMethod.Post, path, JsonContent.Create(initial)))
		using (var denied = await fixture.DeviceClient.SendAsync(deviceAttempt)) Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
		using (var noCsrf = await fixture.Client.PostAsJsonAsync(path, initial)) Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
		var separate = await fixture.ActionAsync(path, initial);
		Assert.Equal("keep-local", separate.Action);
		var newer = initial with { OperationId = Guid.NewGuid(), ExpectedOperationId = separate.OperationId, Action = "use-shared" };
		var following = await fixture.ActionAsync(path, newer);
		Assert.Equal("use-shared", following.Action);
		using (var stale = await fixture.OwnerPostAsync(path, initial with { OperationId = Guid.NewGuid() })) {
			Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
			Assert.Contains("selection_changed", await stale.Content.ReadAsStringAsync(), StringComparison.Ordinal);
		}
		using (var staleRevision = await fixture.OwnerPostAsync(path, newer with { OperationId = Guid.NewGuid(), ExpectedOperationId = following.OperationId, ExpectedSharedRevisionId = Guid.NewGuid() })) {
			Assert.Equal(HttpStatusCode.Conflict, staleRevision.StatusCode);
			Assert.Contains("shared_revision_changed", await staleRevision.Content.ReadAsStringAsync(), StringComparison.Ordinal);
		}
		Assert.Equal(separate, await fixture.ActionAsync(path, initial));
		Assert.Equal(following, Assert.Single((await fixture.OwnerStateAsync(first.DeviceId)).Desired));
		var staleObservation = new DeploymentObservation("agents", shared.SkillId, separate.OperationId, shared.RevisionId, shared.RevisionId, "applied");
		await fixture.ObserveAsync(first.Credential, staleObservation);
		var pending = new DeploymentObservation("agents", shared.SkillId, following.OperationId, null, null, "pending");
		AssertReport(pending, Assert.Single((await fixture.OwnerStateAsync(first.DeviceId)).Observed));
		var currentObservation = staleObservation with { OperationId = following.OperationId };
		await fixture.ObserveAsync(second.Credential, currentObservation);
		AssertReport(pending, Assert.Single((await fixture.OwnerStateAsync(first.DeviceId)).Observed));
		await fixture.ObserveAsync(first.Credential, currentObservation);
		await fixture.ObserveAsync(first.Credential, staleObservation);
		AssertReport(currentObservation, Assert.Single((await fixture.OwnerStateAsync(first.DeviceId)).Observed));
		Assert.Equal("pending", Assert.Single((await fixture.OwnerStateAsync(second.DeviceId)).Observed).Status);
	}

	[Fact]
	public async Task DelayedObservationForSameAutomaticSelectionCannotRevertAppliedRevision() {
		await using var fixture = await Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Fixture delayed reporter");
		var shared = await fixture.CreateSharedAsync();
		await fixture.ReportAsync(device.Credential, new([], []));
		var selection = Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).Desired);
		using var published = await fixture.OwnerPostAsync($"/api/library/skills/{shared.SkillId:D}/revisions",
			new PublishSkillRevisionRequest(Guid.NewGuid(), shared.RevisionId!.Value, "synthetic-shared", [new("SKILL.md", Convert.ToBase64String("newer"u8.ToArray()))]));
		published.EnsureSuccessStatusCode();
		var update = (await published.Content.ReadFromJsonAsync<LibraryMutationResponse>())!;
		Assert.Equal(selection, Assert.Single((await fixture.OwnerStateAsync(device.DeviceId)).Desired));
		var newer = new DeploymentObservation("agents", shared.SkillId, selection.OperationId, update.RevisionId, update.RevisionId, "applied");
		var older = newer with { LocalRevisionId = shared.RevisionId, AppliedRevisionId = shared.RevisionId };
		await fixture.ObserveAsync(device.Credential, newer, sequence: 20);
		var state = await fixture.OwnerStateAsync(device.DeviceId);
		Assert.Equal(20L, state.ObservationSequence);
		AssertReport(newer, Assert.Single(state.Observed));
		await fixture.ObserveAsync(device.Credential, older, sequence: 19);
		await fixture.ObserveAsync(device.Credential, older, sequence: 20);
		state = await fixture.OwnerStateAsync(device.DeviceId);
		Assert.Equal(20L, state.ObservationSequence);
		AssertReport(newer, Assert.Single(state.Observed));
	}

	[Fact]
	public async Task LocalRelayRequiresOnlineOwnerAndBoundsResponsesToOwningDevice() {
		var relay = new LocalSkillRelay(TimeProvider.System);
		var deviceId = Guid.NewGuid();
		var request = new LocalSkillCommandRequest(Guid.NewGuid(), "read", Guid.NewGuid());
		var offline = await Assert.ThrowsAsync<LibraryException>(() =>
			relay.RequestAsync(deviceId, request, CancellationToken.None));
		Assert.Equal("device_offline", offline.Code);

		relay.Poll(deviceId);
		using var cancellation = new CancellationTokenSource();
		var waiting = relay.RequestAsync(deviceId, request, cancellation.Token);
		var command = Assert.Single(relay.Poll(deviceId).Commands);
		Assert.Equal(request, command.Request);
		var readResponse = new LocalSkillCommandResponse("ok", request.SkillId, Guid.NewGuid(),
			"Synthetic local skill", [new LibraryFileInput("SKILL.md", Convert.ToBase64String("fixture"u8))]);
		Assert.False(relay.Complete(Guid.NewGuid(), command.RequestId, readResponse));
		Assert.False(waiting.IsCompleted);
		foreach (var invalid in new[]
		{
			readResponse with { Files = null },
			readResponse with { SkillId = Guid.NewGuid() },
			readResponse with { RevisionId = null },
			readResponse with { Name = " " },
		}) {
			var error = Assert.Throws<LibraryException>(() => relay.Complete(deviceId, command.RequestId, invalid));
			Assert.Equal("invalid_local_response", error.Code);
			Assert.False(waiting.IsCompleted);
		}
		Assert.True(relay.Complete(deviceId, command.RequestId, readResponse));
		Assert.Equal("ok", (await waiting).Status);

		var oversized = new LocalSkillCommandResponse("ok", Files:
			[new LibraryFileInput("SKILL.md", new string('a', LocalSkillRelay.MaximumEncodedBytes + 1))]);
		var limit = Assert.Throws<LibraryException>(() => relay.Complete(deviceId, Guid.NewGuid(), oversized));
		Assert.Equal("local_transfer_limit", limit.Code);

		var cancelled = relay.RequestAsync(deviceId, request with { OperationId = Guid.NewGuid() }, cancellation.Token);
		Assert.Single(relay.Poll(deviceId).Commands);
		cancellation.Cancel();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
		var next = relay.RequestAsync(deviceId, request with { OperationId = Guid.NewGuid() }, CancellationToken.None);
		var nextCommand = Assert.Single(relay.Poll(deviceId).Commands);
		Assert.True(relay.Complete(deviceId, nextCommand.RequestId, readResponse));
		await next;

		var share = new LocalSkillCommandRequest(Guid.NewGuid(), "promote", Guid.NewGuid(), Guid.NewGuid());
		var sharing = relay.RequestAsync(deviceId, share, CancellationToken.None);
		var shareCommand = Assert.Single(relay.Poll(deviceId).Commands);
		var shareResponse = new LocalSkillCommandResponse("ok", share.SkillId, Guid.NewGuid(),
			"Shared personal skill");
		var unexpectedFiles = Assert.Throws<LibraryException>(() => relay.Complete(deviceId,
			shareCommand.RequestId, shareResponse with { Files = readResponse.Files }));
		Assert.Equal("invalid_local_response", unexpectedFiles.Code);
		Assert.False(sharing.IsCompleted);
		Assert.True(relay.Complete(deviceId, shareCommand.RequestId, shareResponse));
		Assert.Equal(shareResponse, await sharing);
	}

	[Fact]
	public async Task NullInventoryAndObservationEntriesAreRejected() {
		await using var fixture = await Fixture.CreateAsync();
		var device = await fixture.EnrollAsync("Fixture malformed reporter");
		foreach (var (path, body) in new[]
		{
			("/api/devices/me/deployment/inventory", "{\"targets\":[null],\"localSkills\":[]}"),
			("/api/devices/me/deployment/inventory", "{\"targets\":[],\"localSkills\":[null]}"),
			("/api/devices/me/deployment/observations", "{\"observations\":[null],\"sequence\":1}"),
		}) {
			using var request = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, path,
				new StringContent(body, Encoding.UTF8, "application/json"));
			using var response = await fixture.DeviceClient.SendAsync(request);
			Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		}
	}

	[Fact]
	public async Task LocalContentIsRelayedWithoutPersistenceAndRevocationStopsAccess() {
		await using var fixture = await Fixture.CreateAsync();
		var first = await fixture.EnrollAsync("Fixture local owner");
		var second = await fixture.EnrollAsync("Fixture unrelated device");
		await fixture.PollAsync(first.Credential);

		var command = new LocalSkillCommandRequest(Guid.NewGuid(), "read", Guid.NewGuid());
		var path = $"/api/devices/{first.DeviceId:D}/deployment/local-commands";
		using var ownerRequest = fixture.OwnerRequest(path, command);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
		var ownerTask = fixture.Client.SendAsync(ownerRequest, timeout.Token);
		LocalSkillCommand? delivered = null;
		for (var attempt = 0; attempt < 200 && delivered is null; attempt++) {
			delivered = (await fixture.PollAsync(first.Credential)).Commands.SingleOrDefault();
			if (delivered is null) await Task.Delay(10);
		}
		Assert.NotNull(delivered);

		var responsePath = $"/api/devices/me/deployment/local-commands/{delivered.RequestId:D}";
		var privateText = "synthetic-local-private-material-4c56a920";
		var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(privateText));
		var result = new LocalSkillCommandResponse("ok", command.SkillId, Guid.NewGuid(),
			"Synthetic local skill", [new LibraryFileInput("SKILL.md", encoded)]);
		using (var wrong = Fixture.DeviceRequest(second.Credential, HttpMethod.Post,
			responsePath, JsonContent.Create(result)))
		using (var rejected = await fixture.DeviceClient.SendAsync(wrong))
			Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
		using (var correct = Fixture.DeviceRequest(first.Credential, HttpMethod.Post,
			responsePath, JsonContent.Create(result)))
		using (var accepted = await fixture.DeviceClient.SendAsync(correct))
			Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
		using (var ownerResponse = await ownerTask) {
			Assert.Equal(HttpStatusCode.OK, ownerResponse.StatusCode);
			var received = await ownerResponse.Content.ReadFromJsonAsync<LocalSkillCommandResponse>();
			Assert.Equal(encoded, received!.Files!.Single().ContentBase64);
		}

		foreach (var file in Directory.EnumerateFiles(fixture.Root, "*", SearchOption.AllDirectories)) {
			await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read,
				FileShare.ReadWrite | FileShare.Delete);
			using var buffer = new MemoryStream();
			await stream.CopyToAsync(buffer);
			var bytes = Encoding.UTF8.GetString(buffer.ToArray());
			Assert.DoesNotContain(privateText, bytes, StringComparison.Ordinal);
			Assert.DoesNotContain(encoded, bytes, StringComparison.Ordinal);
		}

		await fixture.RevokeAsync(first.DeviceId);
		using (var revokedPoll = Fixture.DeviceRequest(first.Credential, HttpMethod.Get,
			"/api/devices/me/deployment/local-commands"))
		using (var denied = await fixture.DeviceClient.SendAsync(revokedPoll))
			Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
		using (var rejected = await fixture.OwnerPostAsync(path,
			command with { OperationId = Guid.NewGuid() }))
			Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
	}

	private sealed class Fixture(string root, ServerTestFactory factory, HttpClient client, HttpClient deviceClient, string csrfToken) : IAsyncDisposable {
		private long reportSequence;
		public string Root { get; } = root;
		public HttpClient Client { get; } = client;
		public HttpClient DeviceClient { get; } = deviceClient;

		public static async Task<Fixture> CreateAsync() {
			var root = Path.Combine(Path.GetTempPath(), "skillhold-deployment-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(root);
			var factory = new ServerTestFactory(root, new Dictionary<string, string?> { ["Authority:BootstrapSecret"] = BootstrapSecret });
			var client = factory.CreateClient();
			var deviceClient = factory.CreateClient(new WebApplicationFactoryClientOptions {
				HandleCookies = false,
			});
			var session = await ServerEnrollment.SetupOwnerAsync(client, BootstrapSecret, OwnerPassword);
			return new(root, factory, client, deviceClient, session.CsrfToken!);
		}

		public Task<ClaimPairingResponse> EnrollAsync(string name) =>
			ServerEnrollment.EnrollAsync(Client, DeviceClient, csrfToken, name);

		public async Task<DeploymentStateResponse> OwnerStateAsync(Guid deviceId) =>
			(await Client.GetFromJsonAsync<DeploymentStateResponse>(
				$"/api/devices/{deviceId:D}/deployment/"))!;

		public async Task<DeploymentSelection> ActionAsync(string path, DeviceSkillActionRequest request) {
			using var response = await OwnerPostAsync(path, request);
			response.EnsureSuccessStatusCode();
			return (await response.Content.ReadFromJsonAsync<DeploymentSelection>())!;
		}

		public async Task<LibraryMutationResponse> CreateSharedAsync() {
			using var response = await OwnerPostAsync("/api/library/skills", new CreateSkillRequest(Guid.NewGuid(), "synthetic-shared", [new("SKILL.md", Convert.ToBase64String("base"u8.ToArray()))]));
			response.EnsureSuccessStatusCode();
			return (await response.Content.ReadFromJsonAsync<LibraryMutationResponse>())!;
		}

		public async Task ReportAsync(string credential, DeploymentInventoryRequest inventory) {
			using var request = DeviceRequest(credential, HttpMethod.Post, "/api/devices/me/deployment/inventory", JsonContent.Create(inventory));
			using var response = await DeviceClient.SendAsync(request);
			Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		}

		public HttpRequestMessage OwnerRequest<T>(string path, T body) {
			var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
			request.Headers.Add("X-CSRF-Token", csrfToken);
			return request;
		}

		public async Task<HttpResponseMessage> OwnerPostAsync<T>(string path, T body) {
			using var request = OwnerRequest(path, body);
			return await Client.SendAsync(request);
		}

		public async Task ObserveAsync(string credential, DeploymentObservation observation, long? sequence = null) {
			reportSequence = Math.Max(reportSequence, sequence ?? reportSequence + 1);
			using var request = DeviceRequest(credential, HttpMethod.Post,
				"/api/devices/me/deployment/observations",
				JsonContent.Create(new DeploymentObservationsRequest([observation], sequence ?? reportSequence)));
			using var response = await DeviceClient.SendAsync(request);
			Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		}

		public async Task<LocalSkillCommandListResponse> PollAsync(string credential) {
			using var request = DeviceRequest(credential, HttpMethod.Get,
				"/api/devices/me/deployment/local-commands");
			using var response = await DeviceClient.SendAsync(request);
			response.EnsureSuccessStatusCode();
			return (await response.Content.ReadFromJsonAsync<LocalSkillCommandListResponse>())!;
		}

		public async Task RevokeAsync(Guid deviceId) {
			using var request = new HttpRequestMessage(HttpMethod.Post,
				$"/api/devices/{deviceId:D}/revoke");
			request.Headers.Add("X-CSRF-Token", csrfToken);
			using var response = await Client.SendAsync(request);
			response.EnsureSuccessStatusCode();
		}

		public static HttpRequestMessage DeviceRequest(string credential, HttpMethod method,
			string path, HttpContent? content = null) {
			var request = new HttpRequestMessage(method, path) { Content = content };
			request.Headers.Authorization = new("Bearer", credential);
			request.Headers.Add("X-Skillhold-Protocol", "1");
			return request;
		}

		public async ValueTask DisposeAsync() {
			Client.Dispose();
			DeviceClient.Dispose();
			await factory.DisposeAsync();
			Directory.Delete(Root, recursive: true);
		}
	}

}