using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Skillhold.Contracts.Events;
using Skillhold.Contracts.Transport;
using Skillhold.Server;
using Skillhold.Server.Auth;
using Skillhold.Server.Realtime;

namespace Skillhold.Runtime.Tests;

public sealed class OwnerSessionRealtimeTests
{
    private const string Password = "synthetic-owner-password";

    [Fact]
    public async Task LogoutClosesPassiveSocketsForOnlyThatSessionBeforeFurtherProtectedDelivery()
    {
        await using var fixture = new Fixture();
        var first = await fixture.LoginAsync(setup: true);
        var second = await fixture.LoginAsync();
        await using var firstSocket = fixture.Connect(first.Cookie);
        await using var secondSocket = fixture.Connect(second.Cookie);
        await using var siblingSocket = fixture.Connect(first.Cookie);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var siblingClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var siblingReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstEvents = 0;
        var firstLibrary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDeployment = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondLibrary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDeployment = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        siblingSocket.Closed += _ => { siblingClosed.TrySetResult(); return Task.CompletedTask; };
        siblingSocket.On<LibrarySyncPrompt>("LibraryChanged", _ => siblingReceived.TrySetResult());
        firstSocket.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        firstSocket.On<LibrarySyncPrompt>("LibraryChanged", _ => { Interlocked.Increment(ref firstEvents); firstLibrary.TrySetResult(); });
        firstSocket.On<DeploymentSyncPrompt>("DeploymentChanged", _ => { Interlocked.Increment(ref firstEvents); firstDeployment.TrySetResult(); });
        secondSocket.On<LibrarySyncPrompt>("LibraryChanged", _ => secondLibrary.TrySetResult());
        secondSocket.On<DeploymentSyncPrompt>("DeploymentChanged", _ => secondDeployment.TrySetResult());
        await firstSocket.StartAsync();
        await secondSocket.StartAsync();
        await siblingSocket.StartAsync();
        await fixture.WaitForRegistrationAsync(first.Cookie, 2);
        await fixture.WaitForRegistrationAsync(second.Cookie, 1);
        await fixture.BroadcastAsync();
        await Task.WhenAll(firstLibrary.Task, firstDeployment.Task, secondLibrary.Task, secondDeployment.Task, siblingReceived.Task)
            .WaitAsync(TimeSpan.FromSeconds(5));
        firstEvents = 0;
        secondLibrary = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        secondDeployment = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logout.Headers.Add("Cookie", first.Cookie);
        logout.Headers.Add("X-CSRF-Token", first.Csrf);
        using var response = await fixture.Client.SendAsync(logout);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await Task.WhenAll(closed.Task, siblingClosed.Task).WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.BroadcastAsync();
        await Task.WhenAll(secondLibrary.Task, secondDeployment.Task).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, firstEvents);
    }

    [Fact]
    public async Task ExpiryIsCheckedBeforeUnsolicitedLibraryAndDeploymentDelivery()
    {
        await using var fixture = new Fixture();
        var session = await fixture.LoginAsync(setup: true);
        await using var socket = fixture.Connect(session.Cookie);
        var events = 0;
        var initialDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        socket.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        socket.On<LibrarySyncPrompt>("LibraryChanged", _ => Interlocked.Increment(ref events));
        socket.On<DeploymentSyncPrompt>("DeploymentChanged", _ => { Interlocked.Increment(ref events); initialDelivery.TrySetResult(); });
        await socket.StartAsync();
        await fixture.WaitForRegistrationAsync(session.Cookie, 1);
        await fixture.BroadcastAsync();
        await initialDelivery.Task.WaitAsync(TimeSpan.FromSeconds(5));
        events = 0;
        fixture.Clock.Advance(TimeSpan.FromDays(2));
        // No client invocation or 30-second monitor tick triggers validation.
        await fixture.BroadcastAsync();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, events);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RegistrationAndLogoutShareAuthorityGate(bool logoutFirst)
    {
        await using var fixture = new Fixture();
        var ticket = await fixture.LoginAsync(setup: true);
        var auth = fixture.Services.GetRequiredService<AuthService>();
        var owners = fixture.Services.GetRequiredService<OwnerConnectionRegistry>();
        var session = (await auth.AuthenticateSessionAsync(ticket.Cookie.Split('=', 2)[1]))!;
        var aborts = 0;
        var deliveries = 0;
        var lease = await owners.AcquireAsync(CancellationToken.None);
        Task<bool> registration;
        Task<AuthOperationStatus> logout;
        if (logoutFirst)
        {
            logout = auth.LogoutAsync(session, ticket.Csrf);
            registration = owners.RegisterAsync("synthetic-racing-connection", session,
                () => Interlocked.Increment(ref aborts), auth);
        }
        else
        {
            registration = owners.RegisterAsync("synthetic-racing-connection", session,
                () => Interlocked.Increment(ref aborts), auth);
            logout = auth.LogoutAsync(session, ticket.Csrf);
        }
        lease.Dispose();
        Assert.Equal(AuthOperationStatus.Success, await logout);
        Assert.Equal(!logoutFirst, await registration);
        await owners.DeliverAsync(auth, _ => { deliveries++; return Task.CompletedTask; }, CancellationToken.None);
        Assert.Equal(0, deliveries);
        Assert.Equal(logoutFirst ? 0 : 1, aborts);
    }

    [Fact]
    public async Task SlowProtectedDeliveryDoesNotDelayLogoutAndSocketAbort()
    {
        await using var fixture = new Fixture();
        var ticket = await fixture.LoginAsync(setup: true);
        var auth = fixture.Services.GetRequiredService<AuthService>();
        var owners = fixture.Services.GetRequiredService<OwnerConnectionRegistry>();
        var session = (await auth.AuthenticateSessionAsync(ticket.Cookie.Split('=', 2)[1]))!;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(await owners.RegisterAsync("synthetic-slow-connection", session, () => aborted.TrySetResult(), auth));
        var delivery = owners.DeliverAsync(auth, _ => { started.TrySetResult(); return finish.Task; }, CancellationToken.None);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AuthOperationStatus.Success, await auth.LogoutAsync(session, ticket.Csrf).WaitAsync(TimeSpan.FromSeconds(5)));
            await aborted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(delivery.IsCompleted);
        }
        finally
        {
            finish.TrySetResult();
            await delivery;
        }
    }

    private sealed class Fixture : WebApplicationFactory<Program>
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), $"skillhold-owner-realtime-{Guid.NewGuid():N}");
        private readonly Dictionary<string, string?> previous = [];
        public ManualClock Clock { get; } = new();
        public HttpClient Client { get; }

        public Fixture()
        {
            Directory.CreateDirectory(root);
            foreach (var pair in new Dictionary<string, string>
            {
                ["Authority__DatabasePath"] = Path.Combine(root, "authority.sqlite3"),
                ["Authority__BootstrapSecret"] = "synthetic-bootstrap-secret-value-32-bytes",
                ["Authority__AllowInsecureCookies"] = "true",
                ["Authority__SessionHours"] = "24",
                ["Library__StoreRoot"] = Path.Combine(root, "revisions"),
                ["Library__CanonicalRoot"] = Path.Combine(root, "canonical"),
                ["Library__ReconcileSeconds"] = "3600",
            })
            {
                previous[pair.Key] = Environment.GetEnvironmentVariable(pair.Key);
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
            Client = CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(Clock));
        }

        public async Task<(string Cookie, string Csrf)> LoginAsync(bool setup = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, setup ? "/api/setup" : "/api/auth/login")
            {
                Content = JsonContent.Create(setup ? (object)new SetupRequest("synthetic-bootstrap-secret-value-32-bytes", Password) : new LoginRequest(Password)),
            };
            if (setup) request.Headers.Add("X-Skillhold-Bootstrap", "synthetic-bootstrap-secret-value-32-bytes");
            using var response = await Client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var session = (await response.Content.ReadFromJsonAsync<SessionResponse>())!;
            return (string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(value => value.Split(';')[0])), session.CsrfToken!);
        }

        public HubConnection Connect(string cookie) => new HubConnectionBuilder().WithUrl(
            new Uri(Client.BaseAddress!, "/hubs/dashboard"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => Server.CreateHandler();
                options.Headers.Add("Cookie", cookie);
            }).Build();

        public async Task WaitForRegistrationAsync(string cookie, int count)
        {
            var auth = Services.GetRequiredService<AuthService>();
            var session = (await auth.AuthenticateSessionAsync(cookie.Split('=', 2)[1]))!;
            var owners = Services.GetRequiredService<OwnerConnectionRegistry>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (owners.Count(session.SessionId) != count)
            {
                await Task.Delay(10, timeout.Token);
            }
        }

        public async Task BroadcastAsync()
        {
            var hub = Services.GetRequiredService<IHubContext<DeviceAuthorityHub, IDeviceAuthorityClient>>();
            await hub.Clients.All.LibraryChanged(new LibrarySyncPrompt(
                Guid.NewGuid(), 1, "skill-updated", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Clock.GetUtcNow()));
            await hub.Clients.Group("dashboard-owner").DeploymentChanged(new DeploymentSyncPrompt(
                Guid.NewGuid(), 1, Guid.NewGuid(), Clock.GetUtcNow()));
        }

        public override async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await base.DisposeAsync();
            foreach (var pair in previous) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan elapsed) => now += elapsed;
    }
}
