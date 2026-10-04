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

public sealed class LocalActivityIntegrationTests
{
    private const string BootstrapSecret = "fixture-local-activity-bootstrap-secret";
    private const string OwnerPassword = "fixture-local-activity-owner-password";

    [Fact]
    public async Task SuccessfulEditsPersistOnlyMetadataAndDeduplicateAfterServerRestart()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Fixture local owner");
        var database = new LibraryDatabase($"Data Source={Path.Combine(fixture.Root, "authority.sqlite3")}");
        var store = new LocalActivityStore(database, TimeProvider.System);
        var skillId = Guid.NewGuid();
        const string privateText = "synthetic-local-edit-private-body-197c";
        var encoded = Convert.ToBase64String(Encoding.UTF8.GetBytes(privateText));
        var request = new LocalSkillCommandRequest(Guid.NewGuid(), "edit", skillId, Guid.NewGuid(),
            "Synthetic local", [new LibraryFileInput("SKILL.md", encoded)]);
        var response = new LocalSkillCommandResponse("ok", skillId, Guid.NewGuid(), "Synthetic local");
        var otherDevice = await fixture.EnrollAsync("Fixture other local owner");
        for (var restart = 0; restart < 2; restart++)
        {
            if (restart != 0) await fixture.RestartAsync();
            using var ownerRequest = new HttpRequestMessage(HttpMethod.Post,
                $"/api/devices/{device.DeviceId:D}/deployment/local-commands")
            { Content = JsonContent.Create(request) };
            ownerRequest.Headers.Add("X-CSRF-Token", fixture.CsrfToken);
            await fixture.PollAsync(device.Credential);
            var owner = fixture.Client.SendAsync(ownerRequest);
            LocalSkillCommand? command = null;
            for (var attempt = 0; attempt < 100 && command is null; attempt++)
            {
                command = (await fixture.PollAsync(device.Credential)).Commands.SingleOrDefault();
                if (command is null) await Task.Delay(10);
            }
            Assert.NotNull(command);
            var path = $"/api/devices/me/deployment/local-commands/{command.RequestId:D}";
            using (var wrongRequest = Fixture.DeviceRequest(otherDevice.Credential, HttpMethod.Post, path, JsonContent.Create(response)))
            using (var denied = await fixture.DeviceClient.SendAsync(wrongRequest))
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
            using (var completeRequest = Fixture.DeviceRequest(device.Credential, HttpMethod.Post, path, JsonContent.Create(response)))
            using (var completed = await fixture.DeviceClient.SendAsync(completeRequest))
                Assert.Equal(HttpStatusCode.NoContent, completed.StatusCode);
            Assert.Single((await fixture.Client.GetFromJsonAsync<LocalActivityListResponse>("/api/activity/local"))!.Activities);
            using var ownerResponse = await owner;
            ownerResponse.EnsureSuccessStatusCode();
            Assert.Equal(response, await ownerResponse.Content.ReadFromJsonAsync<LocalSkillCommandResponse>());
        }
        var activity = (await fixture.Client.GetFromJsonAsync<LocalActivityListResponse>("/api/activity/local"))!.Activities.Single();
        Assert.Equal(device.DeviceId, activity.SourceDeviceId);
        Assert.Equal(request.OperationId, activity.OperationId);
        Assert.Equal(response.RevisionId, activity.RevisionId);
        using (var deniedRequest = Fixture.DeviceRequest(device.Credential, HttpMethod.Get, "/api/activity/local"))
        using (var denied = await fixture.DeviceClient.SendAsync(deniedRequest))
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        using (var denied = await fixture.DeviceClient.GetAsync("/api/activity/local"))
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        var changes = await fixture.Client.GetFromJsonAsync<LibraryChangeListResponse>("/api/library/changes");
        Assert.Empty(changes!.Changes);
        Assert.Empty((await fixture.Client.GetFromJsonAsync<LibraryListResponse>("/api/library/skills"))!.Skills);
        await Assert.ThrowsAsync<LibraryException>(() => store.RecordAsync(device.DeviceId, request, Guid.NewGuid()));
        await Assert.ThrowsAsync<LibraryException>(() => store.ValidateOperationAsync(Guid.NewGuid(), request));
        await Assert.ThrowsAsync<LibraryException>(() => store.ValidateOperationAsync(device.DeviceId,
            request with { ExpectedRevisionId = Guid.NewGuid() }));
        foreach (var file in Directory.EnumerateFiles(fixture.Root, "*", SearchOption.AllDirectories))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            var bytes = Encoding.UTF8.GetString(buffer.ToArray());
            Assert.DoesNotContain(privateText, bytes, StringComparison.Ordinal);
            Assert.DoesNotContain(encoded, bytes, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CanceledDeliveredEditRecordsLateCompletionAndRapidSavesReleaseSlots()
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Fixture delayed local owner");
        var store = new LocalActivityStore(new LibraryDatabase($"Data Source={Path.Combine(fixture.Root, "authority.sqlite3")}"), TimeProvider.System);
        var relay = new LocalSkillRelay(TimeProvider.System, store);
        relay.Poll(device.DeviceId);
        var request = new LocalSkillCommandRequest(Guid.NewGuid(), "edit", Guid.NewGuid(), Guid.NewGuid(),
            "Synthetic local", [new LibraryFileInput("SKILL.md", "Zml4dHVyZQ==")]);
        using var canceled = new CancellationTokenSource();
        var owner = relay.RequestAsync(device.DeviceId, request, canceled.Token);
        var command = await PollCommandAsync(relay, device.DeviceId);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner);
        Assert.Empty(relay.Poll(device.DeviceId).Commands);
        var response = new LocalSkillCommandResponse("ok", request.SkillId, Guid.NewGuid(), "Synthetic local");
        Assert.True(await relay.CompleteAsync(device.DeviceId, command.RequestId, response));
        Assert.Single((await store.ReadAsync(200, CancellationToken.None)).Activities);
        for (var i = 0; i < 20; i++)
        {
            relay.Poll(device.DeviceId);
            owner = relay.RequestAsync(device.DeviceId, request with { OperationId = Guid.NewGuid() }, CancellationToken.None);
            command = await PollCommandAsync(relay, device.DeviceId);
            Assert.True(await relay.CompleteAsync(device.DeviceId, command.RequestId, response));
            await owner;
        }
        Assert.Equal(21, (await store.ReadAsync(200, CancellationToken.None)).Activities.Count);
        Assert.Single((await store.ReadAsync(1, CancellationToken.None)).Activities);
    }

    [Theory]
    [InlineData("edit", "failed")]
    [InlineData("edit", "conflict")]
    [InlineData("read", "ok")]
    [InlineData("import", "ok")]
    public async Task OtherOutcomesDoNotCreateLocalActivity(string action, string status)
    {
        await using var fixture = await Fixture.CreateAsync();
        var device = await fixture.EnrollAsync("Fixture local outcome");
        var store = new LocalActivityStore(new LibraryDatabase($"Data Source={Path.Combine(fixture.Root, "authority.sqlite3")}"), TimeProvider.System);
        var relay = new LocalSkillRelay(TimeProvider.System, store);
        relay.Poll(device.DeviceId);
        var request = new LocalSkillCommandRequest(Guid.NewGuid(), action, Guid.NewGuid(), Guid.NewGuid(),
            "Synthetic local", action == "edit" ? [new LibraryFileInput("SKILL.md", "Zml4dHVyZQ==")] : null);
        var owner = relay.RequestAsync(device.DeviceId, request, CancellationToken.None);
        var command = await PollCommandAsync(relay, device.DeviceId);
        var response = new LocalSkillCommandResponse(status, request.SkillId, Guid.NewGuid(), "Synthetic local",
            action == "read" ? [new LibraryFileInput("SKILL.md", "Zml4dHVyZQ==")] : null);
        Assert.True(await relay.CompleteAsync(device.DeviceId, command.RequestId, response));
        if (action == "edit")
            Assert.False(await relay.CompleteAsync(device.DeviceId, command.RequestId, response with { Status = "ok" }));
        await owner;
        Assert.Empty((await store.ReadAsync(200, CancellationToken.None)).Activities);
    }

    private static async Task<LocalSkillCommand> PollCommandAsync(LocalSkillRelay relay, Guid deviceId)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var commands = relay.Poll(deviceId).Commands;
            if (commands.Count != 0) return Assert.Single(commands);
            await Task.Delay(10);
        }
        throw new TimeoutException("The synthetic local command was not queued.");
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private Factory factory;

        private Fixture(string root, Factory factory, HttpClient client, HttpClient deviceClient, string csrfToken)
        {
            Root = root;
            this.factory = factory;
            Client = client;
            DeviceClient = deviceClient;
            CsrfToken = csrfToken;
        }

        public string Root { get; }
        public HttpClient Client { get; private set; }
        public HttpClient DeviceClient { get; private set; }
        public string CsrfToken { get; private set; }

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

        public async Task<LocalSkillCommandListResponse> PollAsync(string credential)
        {
            using var request = DeviceRequest(credential, HttpMethod.Get, "/api/devices/me/deployment/local-commands");
            using var response = await DeviceClient.SendAsync(request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<LocalSkillCommandListResponse>())!;
        }

        public async Task RestartAsync()
        {
            Client.Dispose();
            DeviceClient.Dispose();
            await factory.DisposeAsync();
            factory = new Factory(Root);
            Client = factory.CreateClient();
            DeviceClient = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            using var login = await Client.PostAsJsonAsync("/api/auth/login", new LoginRequest(OwnerPassword));
            login.EnsureSuccessStatusCode();
            CsrfToken = (await login.Content.ReadFromJsonAsync<SessionResponse>())!.CsrfToken!;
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
