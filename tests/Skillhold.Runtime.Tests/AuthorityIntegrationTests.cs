using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Skillhold.Agent;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Auth;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class AuthorityIntegrationTests {
	private const string BootstrapSecret = "fixture-bootstrap-secret-value-32-bytes";
	private const string OwnerPassword = "fixture-owner-password";

	[Fact]
	public async Task ReadingSessionInAnotherTabDoesNotInvalidateExistingCsrf() {
		await using var fixture = await AuthorityFixture.CreateAsync();
		var sessions = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
			fixture.OwnerClient.GetFromJsonAsync<SessionResponse>("/api/auth/session")));
		Assert.All(sessions, session => {
			Assert.True(session!.IsAuthenticated);
			Assert.Equal(fixture.CsrfToken, session.CsrfToken);
		});
		using var logout = CreatePost("/api/auth/logout", sessions[0]!.CsrfToken!);
		using var loggedOut = await fixture.OwnerClient.SendAsync(logout);
		Assert.Equal(HttpStatusCode.NoContent, loggedOut.StatusCode);
		var ended = await fixture.OwnerClient.GetFromJsonAsync<SessionResponse>("/api/auth/session");
		Assert.False(ended!.IsAuthenticated);
	}

	[Fact]
	public async Task OwnerDashboardRequiresOwnerSessionAndReceivesMetadataPrompts() {
		await using var fixture = await AuthorityFixture.CreateAsync();
		using var anonymous = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
		using var denied = await anonymous.PostAsync("/hubs/dashboard/negotiate?negotiateVersion=1", null);
		Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
		var device = await EnrollDeviceAsync(fixture, "Synthetic dashboard device");
		using var bearer = new HttpRequestMessage(HttpMethod.Post, "/hubs/dashboard/negotiate?negotiateVersion=1");
		bearer.Headers.Add("Authorization", $"Bearer {device.Credential}");
		using var deviceDenied = await anonymous.SendAsync(bearer);
		Assert.Equal(HttpStatusCode.Unauthorized, deviceDenied.StatusCode);

		using var login = await fixture.OwnerClient.PostAsJsonAsync("/api/auth/login", new LoginRequest(OwnerPassword));
		var session = (await login.Content.ReadFromJsonAsync<SessionResponse>())!;
		var cookie = string.Join("; ", login.Headers.GetValues("Set-Cookie").Select(value => value.Split(';')[0]));
		var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		await using var connection = new HubConnectionBuilder().WithUrl(
			new Uri(fixture.OwnerClient.BaseAddress!, "/hubs/dashboard"), options => {
				options.Transports = HttpTransportType.LongPolling;
				options.HttpMessageHandlerFactory = _ => fixture.Factory.Server.CreateHandler();
				options.Headers.Add("Cookie", cookie);
			}).Build();
		connection.On<Skillhold.Contracts.Events.DeploymentSyncPrompt>("DeploymentChanged", _ => received.TrySetResult());
		await connection.StartAsync();
		await connection.InvokeAsync("Ping");
		using var pairing = await anonymous.PostAsJsonAsync("/api/pairings", new BeginPairingRequest(
			"Synthetic prompt", "linux-x64", "0.1.0", new ProtocolRange(1, 1, 1), []));
		pairing.EnsureSuccessStatusCode();
		await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
		using var logout = CreatePost("/api/auth/logout", session.CsrfToken!);
		using var loggedOut = await fixture.OwnerClient.SendAsync(logout);
		Assert.Equal(HttpStatusCode.NoContent, loggedOut.StatusCode);
		await Assert.ThrowsAnyAsync<Exception>(() => connection.InvokeAsync("Ping"));
	}

	[Fact]
	public async Task SetupPreventsTakeoverAndPersistsAcrossServerRestart() {
		var root = CreateTemporaryRoot();
		try {
			var databasePath = Path.Combine(root, "authority.sqlite3");
			await using (var factory = new AuthorityWebApplicationFactory(databasePath)) {
				using var client = factory.CreateClient();
				var initial = await client.GetFromJsonAsync<SetupStatusResponse>("/api/setup/status");
				Assert.False(initial!.IsConfigured);

				using var rejected = await SetupAsync(client, "wrong-bootstrap-secret", OwnerPassword);
				Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

				using var accepted = await SetupAsync(client, BootstrapSecret, OwnerPassword);
				Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
				Assert.True(accepted.Headers.CacheControl?.NoStore);

				using var replay = await SetupAsync(client, BootstrapSecret, "different-owner-password");
				Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
			}

			await using (var restarted = new AuthorityWebApplicationFactory(databasePath)) {
				using var client = restarted.CreateClient();
				var persisted = await client.GetFromJsonAsync<SetupStatusResponse>("/api/setup/status");
				Assert.True(persisted!.IsConfigured);

				using var login = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(OwnerPassword));
				Assert.Equal(HttpStatusCode.OK, login.StatusCode);
			}
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task MissingBootstrapSecretDisablesFirstAccountSetup() {
		var root = CreateTemporaryRoot();
		try {
			await using var factory = new AuthorityWebApplicationFactory(
				Path.Combine(root, "authority.sqlite3"),
				new Dictionary<string, string?> { ["Authority:BootstrapSecret"] = string.Empty });
			using var client = factory.CreateClient();
			using var response = await client.PostAsJsonAsync(
				"/api/setup",
				new SetupRequest(string.Empty, OwnerPassword));
			Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ApprovedRecoveryCannotReplaceAnActiveOrRevokedEnrollment(bool revoke) {
		var clock = new AuthorityClock();
		await using var fixture = await AuthorityFixture.CreateAsync(clock: clock);
		var enrolled = await EnrollDeviceAsync(fixture, "Protected fixture computer");
		if (revoke) clock.Advance(TimeSpan.FromMinutes(15));
		var pending = await BeginPairingAsync(fixture.OwnerClient, "Recovery fixture", enrolled.DeviceId);
		using var approve = CreatePost($"/api/pairings/{pending.PairingId:D}/approve", fixture.CsrfToken);
		using var approved = await fixture.OwnerClient.SendAsync(approve);
		Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
		if (revoke) {
			using var request = CreatePost($"/api/devices/{enrolled.DeviceId:D}/revoke", fixture.CsrfToken);
			using var revoked = await fixture.OwnerClient.SendAsync(request);
			Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
		}

		using var claim = CreatePendingRequest(HttpMethod.Post, $"/api/pairings/{pending.PairingId:D}/claim", pending.PendingSecret);
		claim.Headers.Add(PairingHeaders.RecoveryCredential, new string('A', 43));
		using var response = await fixture.OwnerClient.SendAsync(claim);
		Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
	}

	[Theory]
	[InlineData("short")]
	[InlineData("fixture-password-over-the-configured-maximum")]
	public async Task SetupExplainsConfiguredPasswordLimitsAndAllowsCorrection(string password) {
		var root = CreateTemporaryRoot();
		try {
			await using var factory = new AuthorityWebApplicationFactory(Path.Combine(root, "authority.sqlite3"));
			var options = factory.Services.GetRequiredService<AuthOptions>();
			options.MinimumPasswordLength = 20;
			options.MaximumPasswordLength = 30;
			using var client = factory.CreateClient();
			using var rejected = await SetupAsync(client, BootstrapSecret, password);
			Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
			var error = await rejected.Content.ReadFromJsonAsync<Dictionary<string, string>>();
			Assert.Equal("invalid_password", error!["error"]);
			Assert.Equal("Use a password between 20 and 30 characters.", error["detail"]);
			var status = await client.GetFromJsonAsync<SetupStatusResponse>("/api/setup/status");
			Assert.False(status!.IsConfigured);
			using var accepted = await SetupAsync(client, BootstrapSecret, OwnerPassword);
			Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task ProductionRejectsDirectHttpRequests() {
		var root = CreateTemporaryRoot();
		try {
			await using var factory = new AuthorityWebApplicationFactory(
				Path.Combine(root, "authority.sqlite3"),
				new Dictionary<string, string?> { ["Authority:AllowInsecureCookies"] = "false" },
				"Production");
			using var client = factory.CreateClient();
			using var response = await client.GetAsync("/api/setup/status");
			Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
			Assert.Contains("https_required", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	[Fact]
	public async Task LoginThrottlingCsrfLogoutAndUnauthorizedRoutesAreEnforced() {
		await using var fixture = await AuthorityFixture.CreateAsync();

		using var anonymous = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions {
			HandleCookies = false,
		});
		using var unauthorized = await anonymous.GetAsync("/api/devices");
		Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

		using var missingCsrf = await fixture.OwnerClient.PostAsync("/api/auth/logout", null);
		Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

		using var logout = CreatePost("/api/auth/logout", fixture.CsrfToken);
		using var logoutResponse = await fixture.OwnerClient.SendAsync(logout);
		Assert.Equal(HttpStatusCode.NoContent, logoutResponse.StatusCode);

		var session = await fixture.OwnerClient.GetFromJsonAsync<SessionResponse>("/api/auth/session");
		Assert.False(session!.IsAuthenticated);

		using (var oversized = await fixture.OwnerClient.PostAsJsonAsync(
			"/api/auth/login",
			new LoginRequest(new string('x', 1_025)))) {
			Assert.Equal(HttpStatusCode.Unauthorized, oversized.StatusCode);
		}

		for (var attempt = 0; attempt < 4; attempt++) {
			using var wrong = await fixture.OwnerClient.PostAsJsonAsync(
				"/api/auth/login",
				new LoginRequest("fixture-wrong-password"));
			Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
		}

		using var throttled = await fixture.OwnerClient.PostAsJsonAsync(
			"/api/auth/login",
			new LoginRequest(OwnerPassword));
		Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
		Assert.True(throttled.Headers.RetryAfter?.Delta > TimeSpan.Zero);
	}

	[Fact]
	public async Task ExpiredBrowserSessionCannotReachOwnerRoutes() {
		await using var fixture = await AuthorityFixture.CreateAsync(new Dictionary<string, string?> {
			["Authority:SessionHours"] = "0.0001",
		});

		await Task.Delay(TimeSpan.FromSeconds(1));

		using var response = await fixture.OwnerClient.GetAsync("/api/devices");
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
	}

	[Fact]
	public async Task PairingDenialExpiryReplayAndDuplicateApprovalCannotEnroll() {
		await using var fixture = await AuthorityFixture.CreateAsync();

		using (var incompatible = await fixture.OwnerClient.PostAsJsonAsync(
			"/api/pairings",
			new BeginPairingRequest(
				"Incompatible device",
				"fixture-linux",
				"9.0.0-test",
				new ProtocolRange(2, 3, 2),
				[]))) {
			Assert.Equal(HttpStatusCode.UpgradeRequired, incompatible.StatusCode);
		}

		var rejectedPairing = await BeginPairingAsync(fixture.OwnerClient, "Rejected device");
		Assert.DoesNotContain(
			fixture.Factory.LogMessages,
			message => message.Contains(rejectedPairing.PendingSecret, StringComparison.Ordinal));
		using (var reject = CreatePost(
			$"/api/pairings/{rejectedPairing.PairingId:D}/reject",
			fixture.CsrfToken))
		using (var rejected = await fixture.OwnerClient.SendAsync(reject)) {
			Assert.Equal(HttpStatusCode.NoContent, rejected.StatusCode);
		}

		using (var rejectedClaim = CreatePendingRequest(
			HttpMethod.Post,
			$"/api/pairings/{rejectedPairing.PairingId:D}/claim",
			rejectedPairing.PendingSecret))
		using (var denied = await fixture.OwnerClient.SendAsync(rejectedClaim)) {
			Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
		}

		var approvedPairing = await BeginPairingAsync(fixture.OwnerClient, "Approved device");
		using (var approve = CreatePost(
			$"/api/pairings/{approvedPairing.PairingId:D}/approve",
			fixture.CsrfToken))
		using (var approved = await fixture.OwnerClient.SendAsync(approve)) {
			Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
		}

		using (var duplicate = CreatePost(
			$"/api/pairings/{approvedPairing.PairingId:D}/approve",
			fixture.CsrfToken))
		using (var duplicateResponse = await fixture.OwnerClient.SendAsync(duplicate)) {
			Assert.Equal(HttpStatusCode.Conflict, duplicateResponse.StatusCode);
		}

		var claim = await ClaimPairingAsync(fixture.OwnerClient, approvedPairing);
		Assert.NotEqual(Guid.Empty, claim.DeviceId);

		using (var replay = CreatePendingRequest(
			HttpMethod.Post,
			$"/api/pairings/{approvedPairing.PairingId:D}/claim",
			approvedPairing.PendingSecret))
		using (var replayResponse = await fixture.OwnerClient.SendAsync(replay)) {
			Assert.Equal(HttpStatusCode.Unauthorized, replayResponse.StatusCode);
		}

		await using var expiringFixture = await AuthorityFixture.CreateAsync(new Dictionary<string, string?> {
			["Authority:PairingMinutes"] = "0.001",
		});
		var expiring = await BeginPairingAsync(expiringFixture.OwnerClient, "Expiring device");
		await Task.Delay(TimeSpan.FromMilliseconds(150));
		using var expiredStatus = CreatePendingRequest(
			HttpMethod.Get,
			$"/api/pairings/{expiring.PairingId:D}/status",
			expiring.PendingSecret);
		using var expiredResponse = await expiringFixture.OwnerClient.SendAsync(expiredStatus);
		Assert.Equal(HttpStatusCode.Unauthorized, expiredResponse.StatusCode);
	}

	[Fact]
	public async Task DeviceCredentialIsScopedRotatableAndRevocable() {
		await using var fixture = await AuthorityFixture.CreateAsync();
		var first = await EnrollDeviceAsync(fixture, "First device");
		var second = await EnrollDeviceAsync(fixture, "Second device");
		Assert.DoesNotContain(
			fixture.Factory.LogMessages,
			message => message.Contains(first.Credential, StringComparison.Ordinal) ||
				message.Contains(second.Credential, StringComparison.Ordinal));
		using var deviceClient = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions {
			HandleCookies = false,
		});

		using (var heartbeat = CreateDeviceRequest(
			HttpMethod.Post,
			"/api/devices/me/heartbeat",
			first.Credential,
			JsonContent.Create(new HeartbeatRequest(
				"0.1.0-test",
				new ProtocolRange(1, 1, 1),
				["heartbeat"],
				"online"))))
		using (var heartbeatResponse = await deviceClient.SendAsync(heartbeat)) {
			Assert.Equal(HttpStatusCode.OK, heartbeatResponse.StatusCode);
			var body = await heartbeatResponse.Content.ReadFromJsonAsync<HeartbeatResponse>();
			Assert.Equal(first.DeviceId, body!.DeviceId);
		}

		using (var wrongProtocol = CreateDeviceRequest(HttpMethod.Get, "/api/devices/me", first.Credential)) {
			wrongProtocol.Headers.Remove("X-Skillhold-Protocol");
			wrongProtocol.Headers.Add("X-Skillhold-Protocol", "2");
			using var wrongProtocolResponse = await deviceClient.SendAsync(wrongProtocol);
			Assert.Equal(HttpStatusCode.UpgradeRequired, wrongProtocolResponse.StatusCode);
		}

		using (var impersonation = CreateDeviceRequest(
			HttpMethod.Get,
			$"/api/devices/{second.DeviceId:D}",
			first.Credential))
		using (var impersonationResponse = await deviceClient.SendAsync(impersonation)) {
			Assert.Equal(HttpStatusCode.Unauthorized, impersonationResponse.StatusCode);
		}

		using (var updateAttempt = CreateDeviceRequest(HttpMethod.Post, "/api/updates", first.Credential))
		using (var updateResponse = await deviceClient.SendAsync(updateAttempt)) {
			Assert.Equal(HttpStatusCode.NotFound, updateResponse.StatusCode);
		}

		RotateCredentialResponse rotated;
		using (var rotate = CreateDeviceRequest(
			HttpMethod.Post,
			"/api/devices/me/credential/rotate",
			first.Credential))
		using (var rotateResponse = await deviceClient.SendAsync(rotate)) {
			Assert.Equal(HttpStatusCode.OK, rotateResponse.StatusCode);
			rotated = (await rotateResponse.Content.ReadFromJsonAsync<RotateCredentialResponse>())!;
		}

		using (var oldCredential = CreateDeviceRequest(HttpMethod.Get, "/api/devices/me", first.Credential))
		using (var oldCredentialResponse = await deviceClient.SendAsync(oldCredential)) {
			Assert.Equal(HttpStatusCode.Unauthorized, oldCredentialResponse.StatusCode);
		}

		using (var replacement = CreateDeviceRequest(HttpMethod.Get, "/api/devices/me", rotated.Credential))
		using (var replacementResponse = await deviceClient.SendAsync(replacement)) {
			Assert.Equal(HttpStatusCode.OK, replacementResponse.StatusCode);
		}

		using (var revoke = CreatePost($"/api/devices/{first.DeviceId:D}/revoke", fixture.CsrfToken))
		using (var revokeResponse = await fixture.OwnerClient.SendAsync(revoke)) {
			Assert.Equal(HttpStatusCode.NoContent, revokeResponse.StatusCode);
		}

		using var revoked = CreateDeviceRequest(HttpMethod.Get, "/api/devices/me", rotated.Credential);
		using var revokedResponse = await deviceClient.SendAsync(revoked);
		Assert.Equal(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
	}

	[Fact]
	public async Task ExpiredEnrollmentRecoversWithOwnerApprovalAndPublishesTheSameQueuedOperation() {
		var clock = new AuthorityClock();
		await using var fixture = await AuthorityFixture.CreateAsync(clock: clock, useKestrel: true);
		var enrolled = await EnrollDeviceAsync(fixture, "Expired fixture computer");
		var (paths, options, home) = ImportDeploymentTestSupport.IsolatedAgent(fixture.Root);
		var original = new BackgroundServiceConfig(fixture.OwnerClient.BaseAddress!, enrolled.DeviceId, "Expired fixture computer",
			enrolled.Credential, enrolled.CredentialExpiresAt, enrolled.NegotiatedProtocol, AllowInsecureHttp: true);
		await BackgroundServiceConfigStore.SaveAsync(paths, original, CancellationToken.None);
		await File.WriteAllTextAsync(Path.Combine(paths.ConfigRoot, "targets.json"), JsonSerializer.Serialize(options));
		var args = new[] { "--config-root", paths.ConfigRoot, "--data-root", paths.DataRoot };

		clock.Advance(TimeSpan.FromMinutes(15));
		await ImportDeploymentTestSupport.QueueCreateAsync(paths, "queued-fixture", "# Synthetic pending edit\n");
		Assert.Equal(4, await Skillhold.Agent.Program.Main(["run", "--once", .. args]));

		await using var database = new LocalSyncDatabase(paths.StateDatabasePath);
		var pending = Assert.Single(await database.ListOutstandingOutboxAsync(CancellationToken.None));
		var recovery = Skillhold.Agent.Program.Main(["pair", "--recover", .. args]);
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
		PendingPairingSummaryResponse? pairing;
		do {
			Assert.False(recovery.IsCompleted, "Recovery ended before it requested approval.");
			var list = (await fixture.OwnerClient.GetFromJsonAsync<DeviceListResponse>("/api/devices", timeout.Token))!;
			Assert.Equal(enrolled.CredentialExpiresAt, Assert.Single(list.Devices).CredentialExpiresAt);
			pairing = list.Pairings.SingleOrDefault();
			if (pairing is null) await Task.Delay(25, timeout.Token);
		} while (pairing is null);

		Assert.Equal(enrolled.DeviceId, pairing.RecoverDeviceId);
		using var approve = CreatePost($"/api/pairings/{pairing.PairingId:D}/approve", fixture.CsrfToken);
		using var response = await fixture.OwnerClient.SendAsync(approve, timeout.Token);
		Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
		Assert.Equal(0, await recovery.WaitAsync(timeout.Token));
		var recovered = (await BackgroundServiceConfigStore.LoadAsync(paths, timeout.Token))!;
		Assert.Equal(original.DeviceId, recovered.DeviceId);
		Assert.NotEqual(original.Credential, recovered.Credential);
		Assert.True(recovered.CredentialExpiresAt > original.CredentialExpiresAt);
		Assert.Equal(pending.OperationId, Assert.Single(await database.ListOutstandingOutboxAsync(timeout.Token)).OperationId);

		Assert.Equal(0, await Skillhold.Agent.Program.Main(["run", "--once", .. args]));
		Assert.Empty(await database.ListOutstandingOutboxAsync(timeout.Token));
		Assert.Equal("# Synthetic pending edit\n",
			await File.ReadAllTextAsync(Path.Combine(home, ".agents", "skills", "queued-fixture", "SKILL.md"), timeout.Token));
		var devices = (await fixture.OwnerClient.GetFromJsonAsync<DeviceListResponse>("/api/devices", timeout.Token))!;
		Assert.Equal(original.DeviceId, Assert.Single(devices.Devices).DeviceId);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RestartCompletesAnInterruptedCredentialRenewal(bool serverCommitted) {
		var clock = new AuthorityClock();
		await using var fixture = await AuthorityFixture.CreateAsync(clock: clock);
		var enrolled = await EnrollDeviceAsync(fixture, "Renewal fixture computer");
		var paths = BackgroundServicePaths.Resolve(Path.Combine(fixture.Root, "config"), Path.Combine(fixture.Root, "data"));
		var original = new BackgroundServiceConfig(fixture.OwnerClient.BaseAddress!, enrolled.DeviceId, "Renewal fixture computer",
			enrolled.Credential, enrolled.CredentialExpiresAt, enrolled.NegotiatedProtocol, AllowInsecureHttp: true);
		await BackgroundServiceConfigStore.SaveAsync(paths, original, CancellationToken.None);
		clock.Advance(TimeSpan.FromMinutes(11));

		using (var handler = new InterruptedRenewalHandler(fixture.Factory.Server.CreateHandler(), serverCommitted))
		using (var api = new BackgroundServiceApiClient(original.ServerUri, original.Credential, handler))
		await using (var runner = new BackgroundServiceRunner(paths, original, api)) {
			await Assert.ThrowsAsync<HttpRequestException>(() => runner.SendHeartbeatIfDueAsync(CancellationToken.None));
		}

		var staged = (await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None))!;
		Assert.NotNull(staged.PendingCredential);
		if (serverCommitted) {
			// The original credential reaches expiry before restart.
			clock.Advance(TimeSpan.FromMinutes(4));
		}

		using var resumedHandler = fixture.Factory.Server.CreateHandler();
		using var resumedApi = new BackgroundServiceApiClient(staged.ServerUri, staged.Credential, resumedHandler);
		var home = Path.Combine(fixture.Root, "target-home");
		Directory.CreateDirectory(Path.Combine(home, ".agents", "skills"));
		await File.WriteAllTextAsync(Path.Combine(paths.ConfigRoot, "targets.json"),
			JsonSerializer.Serialize(new Skillhold.AgentAdapters.TargetDiscoveryOptions(home)));
		await using var resumed = new BackgroundServiceRunner(paths, staged, resumedApi);
		// A whole cycle completes the renewal before any other authenticated request.
		Assert.Equal(0, await resumed.RunAsync(once: true, CancellationToken.None));

		var saved = (await BackgroundServiceConfigStore.LoadAsync(paths, CancellationToken.None))!;
		Assert.Null(saved.PendingCredential);
		Assert.Equal(staged.PendingCredential, saved.Credential);
		Assert.Equal(enrolled.DeviceId, saved.DeviceId);
		Assert.True(saved.CredentialExpiresAt > enrolled.CredentialExpiresAt);
		Assert.Equal(saved.CredentialExpiresAt, (await resumedApi.GetCurrentDeviceAsync(CancellationToken.None)).CredentialExpiresAt);
		var expired = await Assert.ThrowsAsync<BackgroundServiceApiException>(() =>
			resumedApi.GetCurrentDeviceAsync(CancellationToken.None, original.Credential));
		Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
		var audit = (await fixture.OwnerClient.GetFromJsonAsync<AuditEventListResponse>("/api/audit"))!;
		Assert.Single(audit.Events, entry => entry.EventType == "credential-rotated");
	}

	[Fact]
	public async Task RevocationInvalidatesAnActiveSignalRConnection() {
		await using var fixture = await AuthorityFixture.CreateAsync();
		var device = await EnrollDeviceAsync(fixture, "Connected device");
		var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

		await using var connection = new HubConnectionBuilder()
			.WithUrl(
				new Uri(fixture.OwnerClient.BaseAddress!, "/hubs/device-events"),
				options => {
					options.Transports = HttpTransportType.LongPolling;
					options.HttpMessageHandlerFactory = _ => fixture.Factory.Server.CreateHandler();
					options.Headers.Add("Authorization", $"Bearer {device.Credential}");
					options.Headers.Add("X-Skillhold-Protocol", "1");
				})
			.Build();
		connection.Closed += _ => {
			closed.TrySetResult();
			return Task.CompletedTask;
		};

		await connection.StartAsync();
		await connection.InvokeAsync("Ping");

		using var revoke = CreatePost($"/api/devices/{device.DeviceId:D}/revoke", fixture.CsrfToken);
		using var revokeResponse = await fixture.OwnerClient.SendAsync(revoke);
		Assert.Equal(HttpStatusCode.NoContent, revokeResponse.StatusCode);

		await Assert.ThrowsAnyAsync<Exception>(() => connection.InvokeAsync("Ping"));
		await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
		Assert.Equal(HubConnectionState.Disconnected, connection.State);
	}

	[Fact]
	public async Task ErrorResponsesDoNotEchoSubmittedSecrets() {
		var root = CreateTemporaryRoot();
		try {
			await using var factory = new AuthorityWebApplicationFactory(Path.Combine(root, "authority.sqlite3"));
			using var client = factory.CreateClient();
			const string submittedSecret = "fixture-secret-that-must-not-echo";
			using var response = await SetupAsync(client, submittedSecret, "short");
			var body = await response.Content.ReadAsStringAsync();
			Assert.DoesNotContain(submittedSecret, body, StringComparison.Ordinal);
			Assert.DoesNotContain("short", body, StringComparison.Ordinal);
			Assert.DoesNotContain(
				factory.LogMessages,
				message => message.Contains(submittedSecret, StringComparison.Ordinal) ||
					message.Contains("short", StringComparison.Ordinal));
		} finally {
			DeleteTemporaryRoot(root);
		}
	}

	private static async Task<BeginPairingResponse> BeginPairingAsync(HttpClient client, string name, Guid? recoverDeviceId = null) {
		using var response = await client.PostAsJsonAsync(
			"/api/pairings",
			new BeginPairingRequest(
				name,
				"fixture-linux",
				"0.1.0-test",
				new ProtocolRange(1, 1, 1),
				["heartbeat"],
				recoverDeviceId));
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<BeginPairingResponse>())!;
	}

	private static async Task<ClaimPairingResponse> ClaimPairingAsync(
		HttpClient client,
		BeginPairingResponse pairing) {
		using var request = CreatePendingRequest(
			HttpMethod.Post,
			$"/api/pairings/{pairing.PairingId:D}/claim",
			pairing.PendingSecret);
		using var response = await client.SendAsync(request);
		response.EnsureSuccessStatusCode();
		return (await response.Content.ReadFromJsonAsync<ClaimPairingResponse>())!;
	}

	private static async Task<ClaimPairingResponse> EnrollDeviceAsync(
		AuthorityFixture fixture,
		string name) {
		var pairing = await BeginPairingAsync(fixture.OwnerClient, name);
		using var approve = CreatePost(
			$"/api/pairings/{pairing.PairingId:D}/approve",
			fixture.CsrfToken);
		using var response = await fixture.OwnerClient.SendAsync(approve);
		response.EnsureSuccessStatusCode();
		return await ClaimPairingAsync(fixture.OwnerClient, pairing);
	}

	private static HttpRequestMessage CreatePendingRequest(
		HttpMethod method,
		string path,
		string pendingSecret) {
		var request = new HttpRequestMessage(method, path);
		request.Headers.Authorization = new("Bearer", pendingSecret);
		request.Headers.Add("X-Skillhold-Protocol", "1");
		return request;
	}

	private static HttpRequestMessage CreateDeviceRequest(
		HttpMethod method,
		string path,
		string credential,
		HttpContent? content = null) {
		var request = new HttpRequestMessage(method, path) { Content = content };
		request.Headers.Authorization = new("Bearer", credential);
		request.Headers.Add("X-Skillhold-Protocol", "1");
		return request;
	}

	private static HttpRequestMessage CreatePost(string path, string csrfToken) {
		var request = new HttpRequestMessage(HttpMethod.Post, path);
		request.Headers.Add("X-CSRF-Token", csrfToken);
		return request;
	}

	private static Task<HttpResponseMessage> SetupAsync(
		HttpClient client,
		string bootstrapSecret,
		string password) {
		var request = new HttpRequestMessage(HttpMethod.Post, "/api/setup") {
			Content = JsonContent.Create(new SetupRequest(bootstrapSecret, password)),
		};
		request.Headers.Add("X-Skillhold-Bootstrap", bootstrapSecret);
		return client.SendAsync(request);
	}

	private static string CreateTemporaryRoot() {
		var path = Path.Combine(Path.GetTempPath(), $"skillhold-authority-{Guid.NewGuid():N}");
		Directory.CreateDirectory(path);
		return path;
	}

	private static void DeleteTemporaryRoot(string path) {
		if (Directory.Exists(path)) {
			Directory.Delete(path, recursive: true);
		}
	}

	private sealed class AuthorityClock : TimeProvider {
		private long ticks = DateTimeOffset.UtcNow.Ticks;
		public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
		public void Advance(TimeSpan elapsed) => Interlocked.Add(ref ticks, elapsed.Ticks);
	}

	private sealed class InterruptedRenewalHandler(HttpMessageHandler inner, bool serverCommitted) : DelegatingHandler(inner) {
		protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			if (request.RequestUri!.AbsolutePath != "/api/devices/me/heartbeat" ||
				(await request.Content!.ReadFromJsonAsync<HeartbeatRequest>(cancellationToken))!.ReplacementCredentialHash is null) {
				return await base.SendAsync(request, cancellationToken);
			}

			if (serverCommitted) {
				using var response = await base.SendAsync(request, cancellationToken);
				response.EnsureSuccessStatusCode();
			}

			throw new HttpRequestException("Synthetic interruption during renewal.");
		}
	}

	private sealed class AuthorityWebApplicationFactory : ServerTestFactory {
		private readonly RecordingLoggerProvider loggerProvider = new();
		public AuthorityClock? Clock { get; init; }

		public AuthorityWebApplicationFactory(
			string databasePath,
			IReadOnlyDictionary<string, string?>? overrides = null,
			string environmentName = "Development")
			: base(Path.GetDirectoryName(Path.GetFullPath(databasePath)), environmentName: environmentName) {
			var values = new Dictionary<string, string?> {
				["Authority:DatabasePath"] = databasePath,
				["Authority:BootstrapSecret"] = BootstrapSecret,
				["Authority:AuditEventLimit"] = "100",
			};
			if (overrides is not null) {
				foreach (var (key, value) in overrides) {
					values[key] = value;
				}
			}

			SetConfiguration(values);

		}

		public IReadOnlyCollection<string> LogMessages => loggerProvider.Messages;

		protected override void ConfigureWebHost(IWebHostBuilder builder) {
			base.ConfigureWebHost(builder);
			builder.ConfigureLogging(logging => logging.AddProvider(loggerProvider));
			if (Clock is not null) builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(Clock));
		}

	}

	private sealed class RecordingLoggerProvider : ILoggerProvider {
		private readonly ConcurrentQueue<string> messages = new();

		public IReadOnlyCollection<string> Messages => messages.ToArray();

		public ILogger CreateLogger(string categoryName) => new RecordingLogger(messages);

		public void Dispose() {
		}

		private sealed class RecordingLogger(ConcurrentQueue<string> messages) : ILogger {
			public IDisposable? BeginScope<TState>(TState state)
				where TState : notnull => null;

			public bool IsEnabled(LogLevel logLevel) => true;

			public void Log<TState>(
				LogLevel logLevel,
				EventId eventId,
				TState state,
				Exception? exception,
				Func<TState, Exception?, string> formatter) {
				messages.Enqueue(formatter(state, exception));
			}
		}
	}

	private sealed class AuthorityFixture : IAsyncDisposable {
		private AuthorityFixture(
			string root,
			AuthorityWebApplicationFactory factory,
			HttpClient ownerClient,
			string csrfToken) {
			Root = root;
			Factory = factory;
			OwnerClient = ownerClient;
			CsrfToken = csrfToken;
		}

		public string Root { get; }

		public AuthorityWebApplicationFactory Factory { get; }

		public HttpClient OwnerClient { get; }

		public string CsrfToken { get; }

		public static async Task<AuthorityFixture> CreateAsync(
			IReadOnlyDictionary<string, string?>? overrides = null,
			AuthorityClock? clock = null,
			bool useKestrel = false) {
			var root = CreateTemporaryRoot();
			var factory = new AuthorityWebApplicationFactory(Path.Combine(root, "authority.sqlite3"),
				clock is null ? overrides : new Dictionary<string, string?> { ["Authority:DeviceCredentialDays"] = "0.01" }) { Clock = clock };
			if (useKestrel) factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
			var client = factory.CreateClient();
			using var response = await SetupAsync(client, BootstrapSecret, OwnerPassword);
			response.EnsureSuccessStatusCode();
			var session = await response.Content.ReadFromJsonAsync<SessionResponse>();
			return new AuthorityFixture(root, factory, client, session!.CsrfToken!);
		}

		public async ValueTask DisposeAsync() {
			OwnerClient.Dispose();
			await Factory.DisposeAsync();
			DeleteTemporaryRoot(Root);
		}
	}
}