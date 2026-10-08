using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Skillhold.Contracts.Transport;

namespace Skillhold.Runtime.Tests;

public sealed class UpdateApiTests
{
    private const string BootstrapSecret = "fixture-updates-bootstrap-secret";
    private const string OwnerPassword = "fixture-updates-owner-password";
    [Fact]
    public async Task DurableJobsEnforceOwnerDeviceReplayCancellationAndHealthyEvidence()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.EnrollAsync("Synthetic first");
        var second = await fixture.EnrollAsync("Synthetic second");
        var catalog = (await fixture.Client.GetFromJsonAsync<ReleaseCatalogResponse>("/api/releases"))!;
        var request = new CreateUpdateJobsRequest(Guid.NewGuid(), Assert.Single(catalog.Releases).ReleaseId, [first.DeviceId]);
        using (var noCsrf = await fixture.Client.PostAsJsonAsync("/api/updates", request)) Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
        using (var attempt = Fixture.DeviceRequest(first.Credential, HttpMethod.Post, "/api/updates", JsonContent.Create(request)))
        using (var denied = await fixture.DeviceClient.SendAsync(attempt)) Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using var created = await fixture.OwnerPostAsync("/api/updates", request); created.EnsureSuccessStatusCode();
        var job = Assert.Single((await created.Content.ReadFromJsonAsync<UpdateJobListResponse>())!.Jobs);
        using (var replay = await fixture.OwnerPostAsync("/api/updates", request)) Assert.Equal(job, Assert.Single((await replay.Content.ReadFromJsonAsync<UpdateJobListResponse>())!.Jobs));
        using (var changed = await fixture.OwnerPostAsync("/api/updates", request with { DeviceIds = [second.DeviceId] })) Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using (var busy = await fixture.OwnerPostAsync("/api/updates", request with { OperationId = Guid.NewGuid() })) Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        async Task<HttpResponseMessage> DevicePost(string credential, string suffix, object? body = null)
        {
            using var message = Fixture.DeviceRequest(credential, HttpMethod.Post, $"/api/devices/me/updates/{job.JobId}/{suffix}", body is null ? null : JsonContent.Create(body));
            return await fixture.DeviceClient.SendAsync(message);
        }
        using (var wrong = await DevicePost(second.Credential, "claim")) Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        using (var claim = await DevicePost(first.Credential, "claim")) { claim.EnsureSuccessStatusCode(); Assert.Equal("downloading", (await claim.Content.ReadFromJsonAsync<UpdateCommandResponse>())!.Job.State); }
        using (var claim = await DevicePost(first.Credential, "claim")) claim.EnsureSuccessStatusCode();
        using (var cancellation = await fixture.OwnerPostAsync($"/api/updates/{job.JobId}/cancel", new { })) Assert.Equal(HttpStatusCode.Conflict, cancellation.StatusCode);
        using (var earlyHealth = await DevicePost(first.Credential, "checkpoint", new ReportUpdateCheckpointRequest(1, "healthy", null, "0.7.0", true))) Assert.Equal(HttpStatusCode.Conflict, earlyHealth.StatusCode);
        long sequence = 0;
        foreach (var state in new[] { "verifying", "staged", "quiescing", "switching", "restarting" })
        {
            var checkpoint = new ReportUpdateCheckpointRequest(++sequence, state, null, null, false);
            using var result = await DevicePost(first.Credential, "checkpoint", checkpoint); result.EnsureSuccessStatusCode();
            using var replay = await DevicePost(first.Credential, "checkpoint", checkpoint); replay.EnsureSuccessStatusCode();
            using var altered = await DevicePost(first.Credential, "checkpoint", checkpoint with { ErrorCode = "changed" }); Assert.Equal(HttpStatusCode.Conflict, altered.StatusCode);
        }
        using (var falseHealth = await DevicePost(first.Credential, "checkpoint", new ReportUpdateCheckpointRequest(6, "healthy", null, "0.6.0", true))) Assert.Equal(HttpStatusCode.Conflict, falseHealth.StatusCode);
        using (var health = await DevicePost(first.Credential, "checkpoint", new ReportUpdateCheckpointRequest(6, "healthy", null, "0.7.0", true))) health.EnsureSuccessStatusCode();
        using var queued = await fixture.OwnerPostAsync("/api/updates", request with { OperationId = Guid.NewGuid(), DeviceIds = [second.DeviceId] }); queued.EnsureSuccessStatusCode();
        var cancelledJob = Assert.Single((await queued.Content.ReadFromJsonAsync<UpdateJobListResponse>())!.Jobs);
        using (var cancel = await fixture.OwnerPostAsync($"/api/updates/{cancelledJob.JobId}/cancel", new { })) cancel.EnsureSuccessStatusCode();
        using (var attempt = Fixture.DeviceRequest(second.Credential, HttpMethod.Post, $"/api/devices/me/updates/{cancelledJob.JobId}/claim"))
        using (var cancelled = await fixture.DeviceClient.SendAsync(attempt)) Assert.Equal(HttpStatusCode.Conflict, cancelled.StatusCode);
        await fixture.RevokeAsync(first.DeviceId);
        using (var revoked = await DevicePost(first.Credential, "claim")) Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
    }
    [Fact]
    public async Task CapturedEnvelopeSurvivesCatalogRemovalAndFailsAfterKeyRotation()
    {
        await using var fixture = await Fixture.CreateAsync();
        var first = await fixture.EnrollAsync("Synthetic offline device");
        var catalog = (await fixture.Client.GetFromJsonAsync<ReleaseCatalogResponse>("/api/releases"))!;
        var request = new CreateUpdateJobsRequest(Guid.NewGuid(), catalog.Releases.Single().ReleaseId, [first.DeviceId]);
        using var created = await fixture.OwnerPostAsync("/api/updates", request); created.EnsureSuccessStatusCode();
        var job = (await created.Content.ReadFromJsonAsync<UpdateJobListResponse>())!.Jobs.Single();
        Directory.Delete(Path.Combine(fixture.Root, "releases"), true);
        using (var message = Fixture.DeviceRequest(first.Credential, HttpMethod.Get, "/api/devices/me/updates"))
        using (var listed = await fixture.DeviceClient.SendAsync(message)) Assert.Equal("queued", (await listed.Content.ReadFromJsonAsync<UpdateJobListResponse>())!.Jobs.Single().State);
        using (var message = Fixture.DeviceRequest(first.Credential, HttpMethod.Post, $"/api/devices/me/updates/{job.JobId}/claim"))
        using (var claimed = await fixture.DeviceClient.SendAsync(message)) claimed.EnsureSuccessStatusCode();
        using var replacementKey = System.Security.Cryptography.RSA.Create(3072);
        File.WriteAllText(Path.Combine(fixture.Root, "key.pem"), replacementKey.ExportSubjectPublicKeyInfoPem());
        using (var message = Fixture.DeviceRequest(first.Credential, HttpMethod.Post, $"/api/devices/me/updates/{job.JobId}/claim"))
        using (var denied = await fixture.DeviceClient.SendAsync(message)) Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
    }

    [Fact]
    public async Task InvalidTrustAndUnsupportedArchitectureCannotQueueUpdates()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Synthetic incompatible", "linux-arm64");
        var catalog = (await fixture.Client.GetFromJsonAsync<ReleaseCatalogResponse>("/api/releases"))!;
        var request = new CreateUpdateJobsRequest(Guid.NewGuid(), catalog.Releases.Single().ReleaseId, [device.DeviceId]);
        using (var incompatible = await fixture.OwnerPostAsync("/api/updates", request)) Assert.Equal(HttpStatusCode.Conflict, incompatible.StatusCode);
        File.WriteAllText(Path.Combine(fixture.Root, "releases", "0.7.0", "release.sig"), "unsigned");
        var unavailable = (await fixture.Client.GetFromJsonAsync<ReleaseCatalogResponse>("/api/releases"))!;
        Assert.Empty(unavailable.Releases); Assert.NotNull(unavailable.UnavailableReason);
        using var invalid = await fixture.OwnerPostAsync("/api/updates", request); Assert.Equal(HttpStatusCode.ServiceUnavailable, invalid.StatusCode);
    }

    [Fact]
    public async Task RollbackCompletionRequiresObservedOriginalHealthyVersion()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Synthetic rollback device");
        var catalog = (await fixture.Client.GetFromJsonAsync<ReleaseCatalogResponse>("/api/releases"))!;
        using var created = await fixture.OwnerPostAsync("/api/updates", new CreateUpdateJobsRequest(Guid.NewGuid(), catalog.Releases.Single().ReleaseId, [device.DeviceId]));
        created.EnsureSuccessStatusCode(); var job = (await created.Content.ReadFromJsonAsync<UpdateJobListResponse>())!.Jobs.Single();
        async Task<HttpResponseMessage> Send(string suffix, object? body = null)
        {
            using var message = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, $"/api/devices/me/updates/{job.JobId}/{suffix}", body is null ? null : JsonContent.Create(body));
            return await fixture.DeviceClient.SendAsync(message);
        }
        using (var claim = await Send("claim")) claim.EnsureSuccessStatusCode();
        long checkpoint = 0;
        foreach (var state in new[] { "verifying", "staged", "quiescing", "rolling-back" })
        {
            using var result = await Send("checkpoint", new ReportUpdateCheckpointRequest(++checkpoint, state, null, null, false)); result.EnsureSuccessStatusCode();
        }
        using (var wrongVersion = await Send("checkpoint", new ReportUpdateCheckpointRequest(5, "rolled-back", "start_failed", "0.7.0", true))) Assert.Equal(HttpStatusCode.Conflict, wrongVersion.StatusCode);
        using (var unHealthy = await Send("checkpoint", new ReportUpdateCheckpointRequest(5, "rolled-back", "start_failed", "0.6.0", false))) Assert.Equal(HttpStatusCode.Conflict, unHealthy.StatusCode);
        using var healthy = await Send("checkpoint", new ReportUpdateCheckpointRequest(5, "rolled-back", "start_failed", "0.6.0", true)); healthy.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task FirstClaimCapturesInstalledRollbackVersionAndRetriesRetainIt()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Synthetic changed installation");
        var catalog = (await fixture.Client.GetFromJsonAsync<ReleaseCatalogResponse>("/api/releases"))!;
        var request = new CreateUpdateJobsRequest(Guid.NewGuid(), catalog.Releases.Single().ReleaseId, [device.DeviceId]);
        using var created = await fixture.OwnerPostAsync("/api/updates", request);
        created.EnsureSuccessStatusCode();
        var job = Assert.Single((await created.Content.ReadFromJsonAsync<UpdateJobListResponse>())!.Jobs);
        async Task<HttpResponseMessage> Send(string suffix, object? body = null)
        {
            using var message = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, $"/api/devices/me/updates/{job.JobId}/{suffix}", body is null ? null : JsonContent.Create(body));
            return await fixture.DeviceClient.SendAsync(message);
        }
        async Task Heartbeat(string version)
        {
            using var message = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, "/api/devices/me/heartbeat",
                JsonContent.Create(new HeartbeatRequest(version, new ProtocolRange(1, 1, 1), ["remote-updates-v1"], "online")));
            using var response = await fixture.DeviceClient.SendAsync(message);
            response.EnsureSuccessStatusCode();
        }

        await Heartbeat("0.6.1");
        using (var claim = await Send("claim")) claim.EnsureSuccessStatusCode();
        await Heartbeat("0.6.2");
        using (var retry = await Send("claim"))
        {
            retry.EnsureSuccessStatusCode();
            Assert.Equal("downloading", (await retry.Content.ReadFromJsonAsync<UpdateCommandResponse>())!.Job.State);
        }
        long checkpoint = 0;
        foreach (var state in new[] { "verifying", "staged", "quiescing", "restarting" })
        {
            using var result = await Send("checkpoint", new ReportUpdateCheckpointRequest(++checkpoint, state, null, null, false));
            result.EnsureSuccessStatusCode();
        }
        await Heartbeat("0.7.0");
        using (var retry = await Send("claim"))
        {
            retry.EnsureSuccessStatusCode();
            Assert.Equal("restarting", (await retry.Content.ReadFromJsonAsync<UpdateCommandResponse>())!.Job.State);
        }
        using (var rollback = await Send("checkpoint", new ReportUpdateCheckpointRequest(++checkpoint, "rolling-back", "start_failed", null, false))) rollback.EnsureSuccessStatusCode();
        foreach (var version in new[] { "0.6.0", "0.6.2", "0.7.0" })
        {
            using var wrongVersion = await Send("checkpoint", new ReportUpdateCheckpointRequest(checkpoint + 1, "rolled-back", "start_failed", version, true));
            Assert.Equal(HttpStatusCode.Conflict, wrongVersion.StatusCode);
        }
        using (var rollback = await Send("checkpoint", new ReportUpdateCheckpointRequest(++checkpoint, "rolled-back", "start_failed", "0.6.1", true)))
        {
            rollback.EnsureSuccessStatusCode();
            Assert.Equal("rolled-back", (await rollback.Content.ReadFromJsonAsync<UpdateJobResponse>())!.State);
        }
        await Heartbeat("0.6.1");
        using var next = await fixture.OwnerPostAsync("/api/updates", request with { OperationId = Guid.NewGuid() });
        next.EnsureSuccessStatusCode();
        var nextJob = Assert.Single((await next.Content.ReadFromJsonAsync<UpdateJobListResponse>())!.Jobs);
        Assert.NotEqual(job.JobId, nextJob.JobId);
        Assert.Equal("queued", nextJob.State);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly Factory factory;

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
            var root = Path.Combine(Path.GetTempPath(), "skillhold-updates-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            using var key = System.Security.Cryptography.RSA.Create(3072);
            Directory.CreateDirectory(Path.Combine(root, "releases", "0.7.0"));
            File.WriteAllText(Path.Combine(root, "key.pem"), key.ExportSubjectPublicKeyInfoPem());
            var manifest = new Skillhold.Contracts.ReleaseManifest(1, "0.7.0", DateTimeOffset.UtcNow, new(1, 1), [new("client", "linux", "x64", "fixture.tar.gz", new string('a', 64), 12)], "production");
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(manifest, Skillhold.ReleaseTrust.ReleaseVerifier.JsonOptions);
            File.WriteAllBytes(Path.Combine(root, "releases", "0.7.0", "release.json"), bytes);
            File.WriteAllText(Path.Combine(root, "releases", "0.7.0", "release.sig"), Convert.ToBase64String(key.SignData(bytes, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pss)));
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

        public async Task<ClaimPairingResponse> EnrollAsync(string name, string platform = "linux-x64")
        {
            using var begin = await Client.PostAsJsonAsync("/api/pairings",
                new BeginPairingRequest(name, platform, "0.6.0",
                    new ProtocolRange(1, 1, 1), ["remote-updates-v1"]));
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
                ["Skillhold__Updates__CatalogRoot"] = Path.Combine(root, "releases"),
                ["Skillhold__Updates__PublicKeyPath"] = Path.Combine(root, "key.pem"),
                ["Skillhold__Updates__ReleaseOrigin"] = "https://releases.example.invalid/skillhold",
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
