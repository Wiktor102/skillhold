using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text;
using Skillhold.Agent;
using Skillhold.Contracts.Transport;
using Skillhold.SyncCore;

namespace Skillhold.Runtime.Tests;

public sealed class DevelopmentTransportTests {
	[Theory]
	[InlineData("pair", 200)]
	[InlineData("pair", 302)]
	[InlineData("status", 200)]
	[InlineData("diagnostics", 200)]
	public async Task HttpProductionOrRedirectedBootstrapRejectsBeforeCredentialRequests(string command, int statusCode) {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-transport-{Guid.NewGuid():N}");
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		var port = ((IPEndPoint)listener.LocalEndpoint).Port;
		var serverUri = new Uri($"http://127.0.0.1:{port}");
		var paths = BackgroundServicePaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data"));
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		var received = RespondToBootstrapAsync(listener, statusCode, serverUri, timeout.Token);
		try {
			if (command != "pair") {
				await BackgroundServiceConfigStore.SaveAsync(paths,
					new(serverUri, Guid.NewGuid(), "Synthetic transport fixture", "synthetic-device-credential", DateTimeOffset.UtcNow.AddDays(1), 1, true), timeout.Token);
			}
			var args = new List<string> { command, "--config-root", paths.ConfigRoot, "--data-root", paths.DataRoot };
			if (command == "pair") {
				args.AddRange(["--server", serverUri.AbsoluteUri, "--allow-http"]);
			}
			Assert.Equal(command == "status" ? 0 : 3, await Skillhold.Agent.Program.Main(args.ToArray()));
			var request = await received;
			Assert.StartsWith("GET /api/bootstrap HTTP/1.1", request, StringComparison.Ordinal);
			Assert.DoesNotContain("Authorization:", request, StringComparison.OrdinalIgnoreCase);
			Assert.False(listener.Pending());
		} finally {
			listener.Stop();
			if (Directory.Exists(root)) {
				Directory.Delete(root, recursive: true);
			}
		}
	}

	[Fact]
	public async Task HttpPairWithoutExplicitFlagFailsBeforeNetworkOrEnrollment() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-transport-{Guid.NewGuid():N}");
		Assert.Equal(2, await Skillhold.Agent.Program.Main(["pair", "--server", "http://127.0.0.1:1", "--config-root", root]));
		Assert.False(Directory.Exists(root));
	}

	[Fact]
	public async Task EveryAuthenticatedHttpRequestChecksCurrentEnvironmentAnonymously() {
		using var handler = new TransportHandler();
		using var api = new BackgroundServiceApiClient(new Uri("http://fixture.invalid"), "synthetic-credential", handler);
		await api.GetDeploymentsAsync(CancellationToken.None);
		handler.IsDevelopment = false;
		await Assert.ThrowsAsync<InvalidDataException>(() => api.GetDeploymentsAsync(CancellationToken.None));
		Assert.Equal(2, handler.Bootstraps);
		Assert.Equal(1, handler.AuthenticatedRequests);
		handler.IsDevelopment = true;
		await api.GetDeploymentsAsync(CancellationToken.None);
		Assert.Equal(3, handler.Bootstraps);
		Assert.Equal(2, handler.AuthenticatedRequests);
	}

	[Fact]
	public async Task OfflineRestartCapturesPendingEditsAndRetriesAfterReconnect() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-offline-{Guid.NewGuid():N}");
		var paths = BackgroundServicePaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data"));
		using var stopped = new CancellationTokenSource();
		using var handler = new TransportHandler { Offline = true, OnBootstrap = () => stopped.Cancel() };
		using var api = new BackgroundServiceApiClient(new Uri("http://fixture.invalid"), "synthetic-credential", handler);
		var config = new BackgroundServiceConfig(new Uri("http://fixture.invalid"), Guid.NewGuid(), "Synthetic offline fixture", "synthetic-credential", DateTimeOffset.UtcNow.AddDays(1), 1, true);
		try {
			Directory.CreateDirectory(paths.ConfigRoot);
			await File.WriteAllTextAsync(Path.Combine(paths.ConfigRoot, "targets.json"), System.Text.Json.JsonSerializer.Serialize(new { homeDirectory = Path.Combine(root, "home") }));
			Directory.CreateDirectory(Path.Combine(paths.SharedRoot, "synthetic"));
			await File.WriteAllTextAsync(Path.Combine(paths.SharedRoot, "synthetic", "SKILL.md"), "# Synthetic offline skill\nPending local edit.");
			await using (var runner = new BackgroundServiceRunner(paths, config, api)) {
				await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(false, stopped.Token));
			}
			Assert.True(File.Exists(paths.StateDatabasePath));
			await using (var database = new LocalSyncDatabase(paths.StateDatabasePath)) {
				Assert.Single(await database.ListOutstandingOutboxAsync(CancellationToken.None));
			}
			Assert.Equal(0, handler.AuthenticatedRequests);
			handler.Offline = false;
			handler.OnBootstrap = null;
			await using (var resumed = new BackgroundServiceRunner(paths, config, api)) {
				var rejected = await Assert.ThrowsAsync<BackgroundServiceApiException>(() => resumed.RunAsync(true, CancellationToken.None));
				Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
			}
			Assert.Equal(1, handler.AuthenticatedRequests);
		} finally {
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	[Fact]
	public async Task StatusWhileHttpServerIsOfflineStillReportsPendingQueue() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-status-{Guid.NewGuid():N}");
		var paths = BackgroundServicePaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data"));
		var priorOutput = Console.Out;
		using var output = new StringWriter();
		try {
			await BackgroundServiceConfigStore.SaveAsync(paths, new(new Uri("http://127.0.0.1:1"), Guid.NewGuid(), "Synthetic status fixture", "synthetic-credential", DateTimeOffset.UtcNow.AddDays(1), 1, true), CancellationToken.None);
			await using (var database = new LocalSyncDatabase(paths.StateDatabasePath)) {
				await database.InitializeAsync(CancellationToken.None);
			}
			Console.SetOut(TextWriter.Synchronized(output));
			Assert.Equal(0, await Skillhold.Agent.Program.Main(["status", "--config-root", paths.ConfigRoot, "--data-root", paths.DataRoot]));
			Assert.Contains("State: offline", output.ToString(), StringComparison.Ordinal);
			Assert.Contains("Pending operations: 0", output.ToString(), StringComparison.Ordinal);
		} finally {
			Console.SetOut(priorOutput);
			if (Directory.Exists(root)) Directory.Delete(root, true);
		}
	}

	private sealed class TransportHandler : HttpMessageHandler {
		public bool IsDevelopment { get; set; } = true;
		public bool Offline { get; set; }
		public Action? OnBootstrap { get; set; }
		public int Bootstraps { get; private set; }
		public int AuthenticatedRequests { get; private set; }
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			if (request.RequestUri!.AbsolutePath == "/api/bootstrap") {
				Assert.Null(request.Headers.Authorization);
				Bootstraps++;
				OnBootstrap?.Invoke();
				if (Offline) throw new HttpRequestException("Synthetic offline server");
				return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new BootstrapResponse("0.7.0", new(1, 1, 1), [], IsDevelopment)) });
			}
			Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
			AuthenticatedRequests++;
			return Task.FromResult(request.RequestUri.AbsolutePath == "/api/devices/me/heartbeat"
				? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { code = "synthetic_stop" }) }
				: new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new DeploymentStateResponse([], [], [], [], null)) });
		}
	}

	private static async Task<string> RespondToBootstrapAsync(TcpListener listener, int statusCode, Uri serverUri, CancellationToken token) {
		using var connection = await listener.AcceptTcpClientAsync(token);
		await using var stream = connection.GetStream();
		using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
		var request = new StringBuilder();
		while (await reader.ReadLineAsync(token) is { Length: > 0 } line) {
			request.AppendLine(line);
		}
		const string body = "{\"serverVersion\":\"0.7.0\",\"protocol\":{\"minimum\":1,\"maximum\":1,\"preferred\":1},\"capabilities\":[],\"isDevelopment\":false}";
		var redirect = statusCode == 302 ? $"Location: {serverUri}redirected\r\n" : "";
		var response = Encoding.ASCII.GetBytes($"HTTP/1.1 {statusCode} Fixture\r\n{redirect}Content-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}");
		await stream.WriteAsync(response, token);
		return request.ToString();
	}
}