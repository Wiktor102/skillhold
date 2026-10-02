using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;
using Skillhold.Server.Devices;
using Skillhold.Server.Library;

namespace Skillhold.Runtime.Tests;

public sealed class DeploymentApiIntegrationTests
{
    private const string BootstrapSecret = "fixture-deployment-bootstrap-secret";
    private const string OwnerPassword = "fixture-deployment-owner-password";

    [Fact]
    public async Task OnlyOwnerCanSelectAndStaleReplaysCannotReplaceNewerState()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.EnrollAsync("Fixture device one");
        var second = await fixture.EnrollAsync("Fixture device two");
        var localSkillId = Guid.NewGuid();
        var inventory = new DeploymentInventoryRequest(
            [new TargetInventoryItem("codex", "available", "/fixture/home/.agents/skills",
                ["/fixture/home/.agents/skills"], ["cursor", "opencode"], "Shared discovery path")],
            [new LocalSkillInventoryItem(localSkillId, "Synthetic local skill", Guid.NewGuid(), "managed", "available")]);
        using (var report = Fixture.DeviceRequest(first.Credential, HttpMethod.Post,
            "/api/devices/me/deployment/inventory", JsonContent.Create(inventory)))
        using (var reported = await fixture.DeviceClient.SendAsync(report))
            Assert.Equal(HttpStatusCode.NoContent, reported.StatusCode);

        var firstState = await fixture.OwnerStateAsync(first.DeviceId);
        var secondState = await fixture.OwnerStateAsync(second.DeviceId);
        Assert.Single(firstState.LocalSkills);
        Assert.Empty(secondState.LocalSkills);
        Assert.Equal(["cursor", "opencode"], firstState.Targets.Single().CoupledTargetIds);

        var path = $"/api/devices/{first.DeviceId:D}/deployment/targets/codex/skills/{localSkillId:D}";
        var initial = new SetDeploymentRequest(Guid.NewGuid(), null, "local-only", true);
        using (var deviceAttempt = Fixture.DeviceRequest(first.Credential, HttpMethod.Post,
            path, JsonContent.Create(initial)))
        using (var denied = await fixture.DeviceClient.SendAsync(deviceAttempt))
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using (var noCsrf = await fixture.Client.PostAsJsonAsync(path, initial))
            Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);

        var enabled = await fixture.SelectAsync(path, initial);
        Assert.True(enabled.Enabled);
        var newer = new SetDeploymentRequest(Guid.NewGuid(), enabled.OperationId, "local-only", false);
        var disabled = await fixture.SelectAsync(path, newer);
        Assert.False(disabled.Enabled);

        using (var stale = await fixture.OwnerPostAsync(path,
            new SetDeploymentRequest(Guid.NewGuid(), null, "local-only", true)))
        {
            Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
            Assert.Contains("selection_changed", await stale.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        var replay = await fixture.SelectAsync(path, initial);
        Assert.Equal(enabled, replay);
        Assert.Equal(disabled, (await fixture.OwnerStateAsync(first.DeviceId)).Desired.Single());

        var staleObservation = new DeploymentObservation("codex", localSkillId,
            enabled.OperationId, null, null, "applied");
        await fixture.ObserveAsync(first.Credential, staleObservation);
        var pending = new DeploymentObservation("codex", localSkillId,
            disabled.OperationId, null, null, "pending");
        Assert.Equal(pending, (await fixture.OwnerStateAsync(first.DeviceId)).Observed.Single());

        var currentObservation = staleObservation with { OperationId = disabled.OperationId, Status = "disabled" };
        await fixture.ObserveAsync(second.Credential, currentObservation);
        Assert.Equal(pending, (await fixture.OwnerStateAsync(first.DeviceId)).Observed.Single());
        await fixture.ObserveAsync(first.Credential, currentObservation);
        await fixture.ObserveAsync(first.Credential, staleObservation);
        Assert.Equal(currentObservation, (await fixture.OwnerStateAsync(first.DeviceId)).Observed.Single());
        Assert.Empty((await fixture.OwnerStateAsync(second.DeviceId)).Observed);
    }

    [Fact]
    public async Task DelayedObservationForSameSelectionCannotRevertAppliedRevision()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Fixture delayed reporter");
        var skillId = Guid.NewGuid();
        var inventory = new DeploymentInventoryRequest([], [new LocalSkillInventoryItem(
            skillId, "Synthetic local skill", Guid.NewGuid(), "managed", "available")]);
        using (var report = Fixture.DeviceRequest(device.Credential, HttpMethod.Post,
            "/api/devices/me/deployment/inventory", JsonContent.Create(inventory)))
        using (var reported = await fixture.DeviceClient.SendAsync(report))
            Assert.Equal(HttpStatusCode.NoContent, reported.StatusCode);

        var path = $"/api/devices/{device.DeviceId:D}/deployment/targets/codex/skills/{skillId:D}";
        var selection = await fixture.SelectAsync(path,
            new SetDeploymentRequest(Guid.NewGuid(), null, "local-only", true));
        var newer = new DeploymentObservation("codex", skillId, selection.OperationId,
            Guid.NewGuid(), Guid.NewGuid(), "applied");
        var older = newer with { LocalRevisionId = Guid.NewGuid(), AppliedRevisionId = Guid.NewGuid() };

        await fixture.ObserveAsync(device.Credential, newer, sequence: 20);
        var state = await fixture.OwnerStateAsync(device.DeviceId);
        Assert.Equal(20L, state.ObservationSequence);
        Assert.Equal(newer, state.Observed.Single());

        await fixture.ObserveAsync(device.Credential, older, sequence: 19);
        await fixture.ObserveAsync(device.Credential, older, sequence: 20);
        state = await fixture.OwnerStateAsync(device.DeviceId);
        Assert.Equal(20L, state.ObservationSequence);
        Assert.Equal(newer, state.Observed.Single());
    }

    [Fact]
    public async Task LocalRelayRequiresOnlineOwnerAndBoundsResponsesToOwningDevice()
    {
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
        })
        {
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

        var import = new LocalSkillCommandRequest(Guid.NewGuid(), "import", Guid.NewGuid(), Guid.NewGuid());
        var importing = relay.RequestAsync(deviceId, import, CancellationToken.None);
        var importCommand = Assert.Single(relay.Poll(deviceId).Commands);
        var importResponse = new LocalSkillCommandResponse("ok", Guid.NewGuid(), Guid.NewGuid(),
            "Imported local skill");
        var unexpectedFiles = Assert.Throws<LibraryException>(() => relay.Complete(deviceId,
            importCommand.RequestId, importResponse with { Files = readResponse.Files }));
        Assert.Equal("invalid_local_response", unexpectedFiles.Code);
        Assert.False(importing.IsCompleted);
        Assert.True(relay.Complete(deviceId, importCommand.RequestId, importResponse));
        Assert.Equal(importResponse, await importing);
    }

    [Fact]
    public async Task NullInventoryAndObservationEntriesAreRejected()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Fixture malformed reporter");
        foreach (var (path, body) in new[]
        {
            ("/api/devices/me/deployment/inventory", "{\"targets\":[null],\"localSkills\":[]}"),
            ("/api/devices/me/deployment/inventory", "{\"targets\":[],\"localSkills\":[null]}"),
            ("/api/devices/me/deployment/observations", "{\"observations\":[null],\"sequence\":1}"),
        })
        {
            using var request = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, path,
                new StringContent(body, Encoding.UTF8, "application/json"));
            using var response = await fixture.DeviceClient.SendAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task LocalContentIsRelayedWithoutPersistenceAndRevocationStopsAccess()
    {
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
        for (var attempt = 0; attempt < 200 && delivered is null; attempt++)
        {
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
        using (var ownerResponse = await ownerTask)
        {
            Assert.Equal(HttpStatusCode.OK, ownerResponse.StatusCode);
            var received = await ownerResponse.Content.ReadFromJsonAsync<LocalSkillCommandResponse>();
            Assert.Equal(encoded, received!.Files!.Single().ContentBase64);
        }

        foreach (var file in Directory.EnumerateFiles(fixture.Root, "*", SearchOption.AllDirectories))
        {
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

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly Factory factory;
        private long reportSequence;

        private Fixture(string root, Factory factory, HttpClient client, HttpClient deviceClient, string csrfToken)
        {
            Root = root;
            this.factory = factory;
            Client = client;
            DeviceClient = deviceClient;
            CsrfToken = csrfToken;
        }

        public string Root { get; }
        public HttpClient Client { get; }
        public HttpClient DeviceClient { get; }
        public string CsrfToken { get; }

        public static async Task<Fixture> CreateAsync()
        {
            var root = Path.Combine(Path.GetTempPath(), "skillhold-deployment-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var factory = new Factory(root);
            var client = factory.CreateClient();
            var deviceClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                HandleCookies = false,
            });
            using var setup = new HttpRequestMessage(HttpMethod.Post, "/api/setup")
            {
                Content = JsonContent.Create(new SetupRequest(BootstrapSecret, OwnerPassword)),
            };
            setup.Headers.Add("X-Skillhold-Bootstrap", BootstrapSecret);
            using var response = await client.SendAsync(setup);
            response.EnsureSuccessStatusCode();
            var session = await response.Content.ReadFromJsonAsync<SessionResponse>();
            return new(root, factory, client, deviceClient, session!.CsrfToken!);
        }

        public async Task<ClaimPairingResponse> EnrollAsync(string name)
        {
            using var begin = await Client.PostAsJsonAsync("/api/pairings",
                new BeginPairingRequest(name, "fixture-linux", "0.4.0-test",
                    new ProtocolRange(1, 1, 1), ["shared-library-sync-v1"]));
            begin.EnsureSuccessStatusCode();
            var pairing = (await begin.Content.ReadFromJsonAsync<BeginPairingResponse>())!;
            using (var approve = new HttpRequestMessage(HttpMethod.Post,
                $"/api/pairings/{pairing.PairingId:D}/approve"))
            {
                approve.Headers.Add("X-CSRF-Token", CsrfToken);
                using var approved = await Client.SendAsync(approve);
                approved.EnsureSuccessStatusCode();
            }
            using var claim = DeviceRequest(pairing.PendingSecret, HttpMethod.Post,
                $"/api/pairings/{pairing.PairingId:D}/claim");
            using var claimed = await DeviceClient.SendAsync(claim);
            claimed.EnsureSuccessStatusCode();
            return (await claimed.Content.ReadFromJsonAsync<ClaimPairingResponse>())!;
        }

        public async Task<DeploymentStateResponse> OwnerStateAsync(Guid deviceId) =>
            (await Client.GetFromJsonAsync<DeploymentStateResponse>(
                $"/api/devices/{deviceId:D}/deployment/"))!;

        public async Task<DeploymentSelection> SelectAsync(string path, SetDeploymentRequest request)
        {
            using var response = await OwnerPostAsync(path, request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<DeploymentSelection>())!;
        }

        public HttpRequestMessage OwnerRequest<T>(string path, T body)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("X-CSRF-Token", CsrfToken);
            return request;
        }

        public async Task<HttpResponseMessage> OwnerPostAsync<T>(string path, T body)
        {
            using var request = OwnerRequest(path, body);
            return await Client.SendAsync(request);
        }

        public async Task ObserveAsync(string credential, DeploymentObservation observation, long? sequence = null)
        {
            reportSequence = Math.Max(reportSequence, sequence ?? reportSequence + 1);
            using var request = DeviceRequest(credential, HttpMethod.Post,
                "/api/devices/me/deployment/observations",
                JsonContent.Create(new DeploymentObservationsRequest([observation], sequence ?? reportSequence)));
            using var response = await DeviceClient.SendAsync(request);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        public async Task<LocalSkillCommandListResponse> PollAsync(string credential)
        {
            using var request = DeviceRequest(credential, HttpMethod.Get,
                "/api/devices/me/deployment/local-commands");
            using var response = await DeviceClient.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<LocalSkillCommandListResponse>())!;
        }

        public async Task RevokeAsync(Guid deviceId)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"/api/devices/{deviceId:D}/revoke");
            request.Headers.Add("X-CSRF-Token", CsrfToken);
            using var response = await Client.SendAsync(request);
            response.EnsureSuccessStatusCode();
        }

        public static HttpRequestMessage DeviceRequest(string credential, HttpMethod method,
            string path, HttpContent? content = null)
        {
            var request = new HttpRequestMessage(method, path) { Content = content };
            request.Headers.Authorization = new("Bearer", credential);
            request.Headers.Add("X-Skillhold-Protocol", "1");
            return request;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            DeviceClient.Dispose();
            await factory.DisposeAsync();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class Factory : WebApplicationFactory<Skillhold.Server.Program>
    {
        private readonly Dictionary<string, string?> previous = [];

        public Factory(string root)
        {
            var values = new Dictionary<string, string?>
            {
                ["Authority__DatabasePath"] = Path.Combine(root, "authority.sqlite3"),
                ["Authority__BootstrapSecret"] = BootstrapSecret,
                ["Authority__AllowInsecureCookies"] = "true",
                ["Library__StoreRoot"] = Path.Combine(root, "store"),
                ["Library__CanonicalRoot"] = Path.Combine(root, "canonical"),
                ["Library__ReconcileSeconds"] = "3600",
            };
            foreach (var (key, value) in values)
            {
                previous[key] = Environment.GetEnvironmentVariable(key);
                Environment.SetEnvironmentVariable(key, value);
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseEnvironment("Development");

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            foreach (var (key, value) in previous)
                Environment.SetEnvironmentVariable(key, value);
        }
    }
}
