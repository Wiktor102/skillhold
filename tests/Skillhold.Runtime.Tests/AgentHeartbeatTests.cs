using System.Net;
using System.Net.Http.Json;
using Skillhold.Agent;
using Skillhold.Contracts.Transport;

namespace Skillhold.Runtime.Tests;

public sealed class AgentHeartbeatTests {
	[Fact]
	public async Task HeartbeatRenewsOnlineStatusWithoutFloodingFastReconciliation() {
		using var fixture = new Fixture();
		await using var runner = fixture.CreateRunner();
		await runner.SendHeartbeatIfDueAsync(CancellationToken.None);
		for (var second = 1; second <= 90; second++) {
			fixture.Clock.Advance(TimeSpan.FromSeconds(1));
			await runner.SendHeartbeatIfDueAsync(CancellationToken.None);
		}

		Assert.Equal(4, fixture.Handler.Requests.Count);
		Assert.All(fixture.Handler.Requests, request => {
			Assert.Equal("online", request.Status);
			Assert.Equal(AgentVersion.Value, request.AgentVersion);
			Assert.True(request.Protocol.Supports(BackgroundServiceApiClient.ProtocolVersion));
			Assert.Contains("shared-library-sync-v1", request.Capabilities);
		});
	}

	[Fact]
	public async Task FailedHeartbeatRemainsDueForRetry() {
		using var fixture = new Fixture();
		await using var runner = fixture.CreateRunner();
		await runner.SendHeartbeatIfDueAsync(CancellationToken.None);
		fixture.Clock.Advance(TimeSpan.FromSeconds(30));
		fixture.Handler.Status = HttpStatusCode.ServiceUnavailable;
		await Assert.ThrowsAsync<BackgroundServiceApiException>(() =>
			runner.SendHeartbeatIfDueAsync(CancellationToken.None));
		fixture.Handler.Status = HttpStatusCode.OK;
		await runner.SendHeartbeatIfDueAsync(CancellationToken.None);
		await runner.SendHeartbeatIfDueAsync(CancellationToken.None);
		Assert.Equal(3, fixture.Handler.Requests.Count);
	}

	[Fact]
	public async Task RevokedHeartbeatStopsRunnerBeforeSynchronization() {
		using var fixture = new Fixture();
		fixture.Handler.Status = HttpStatusCode.Unauthorized;
		await using var runner = fixture.CreateRunner();
		var error = await Assert.ThrowsAsync<BackgroundServiceApiException>(() =>
			runner.RunAsync(once: true, CancellationToken.None));
		Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
		// Local capture reads the sharing policy first; its rejection stops the runner before any upload.
		Assert.Equal(["/api/devices/me/deployment/"], fixture.Handler.Rejected);
		Assert.Empty(fixture.Handler.Requests);
	}

	private sealed class Fixture : IDisposable {
		private readonly string root = Path.Combine(Path.GetTempPath(), $"skillhold-heartbeat-{Guid.NewGuid():N}");
		private readonly BackgroundServiceApiClient api;
		public ManualClock Clock { get; } = new();
		public HeartbeatHandler Handler { get; } = new();

		public Fixture() {
			api = new BackgroundServiceApiClient(new Uri("http://localhost/"), "synthetic-credential", Handler);
		}

		public BackgroundServiceRunner CreateRunner() => new(
			BackgroundServicePaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data")),
			new BackgroundServiceConfig(new Uri("http://localhost/"), Guid.NewGuid(), "Synthetic device",
				"synthetic-credential", DateTimeOffset.UtcNow.AddDays(1), 1, true), api, Clock);

		public void Dispose() {
			api.Dispose();
			Handler.Dispose();
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	private sealed class ManualClock : TimeProvider {
		private long timestamp;
		public override long TimestampFrequency => TimeSpan.TicksPerSecond;
		public override long GetTimestamp() => timestamp;
		public void Advance(TimeSpan duration) => timestamp += duration.Ticks;
	}

	private sealed class HeartbeatHandler : HttpMessageHandler {
		public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
		public List<HeartbeatRequest> Requests { get; } = [];
		public List<string> Rejected { get; } = [];

		protected override async Task<HttpResponseMessage> SendAsync(
			HttpRequestMessage request, CancellationToken cancellationToken) {
			if (request.RequestUri!.AbsolutePath == "/api/bootstrap") {
				Assert.Null(request.Headers.Authorization);
				return new HttpResponseMessage(HttpStatusCode.OK) {
					Content = JsonContent.Create(new BootstrapResponse("0.7.0", new(1, 1, 1), [], true)),
				};
			}
			if (Status != HttpStatusCode.OK && request.RequestUri.AbsolutePath != "/api/devices/me/heartbeat") {
				Rejected.Add(request.RequestUri.AbsolutePath);
				return new HttpResponseMessage(Status) { Content = JsonContent.Create(new { code = "device_revoked", message = "Synthetic failure" }) };
			}
			Assert.Equal("/api/devices/me/heartbeat", request.RequestUri.AbsolutePath);
			Assert.Equal(HttpMethod.Post, request.Method);
			Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
			Requests.Add((await request.Content!.ReadFromJsonAsync<HeartbeatRequest>(cancellationToken))!);
			return new HttpResponseMessage(Status) {
				Content = Status == HttpStatusCode.OK
					? JsonContent.Create(new HeartbeatResponse(Guid.NewGuid(), 1, DateTimeOffset.UtcNow))
					: JsonContent.Create(new { code = "heartbeat_unavailable", message = "Synthetic failure" }),
			};
		}
	}
}