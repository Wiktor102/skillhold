using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Skillhold.Contracts;
using Skillhold.ReleaseTrust;
using Skillhold.Updater;

namespace Skillhold.Runtime.Tests;

public sealed class ReleaseDownloadTests : IDisposable {
	private static readonly byte[] Release = "synthetic release"u8.ToArray();
	private readonly string path = Path.Combine(Path.GetTempPath(), "skillhold-download-" + Guid.NewGuid().ToString("N"));

	[Fact]
	public async Task RetriesDroppedConnectionsAndShortDownloads() {
		var server = new Server(
			() => throw new HttpRequestException("Synthetic dropped connection."),
			() => new(HttpStatusCode.ServiceUnavailable),
			() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Release[..5]) },
			() => new(HttpStatusCode.OK) { Content = new StreamContent(new BrokenStream()) },
			() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Release) });
		await FetchAsync(server);
		Assert.Equal(Release, await File.ReadAllBytesAsync(path));
		Assert.Equal(5, server.Requests);
	}

	[Fact]
	public async Task DoesNotCallALocalFileProblemADownloadProblem() {
		var server = new Server(() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Release) });
		await Assert.ThrowsAsync<DirectoryNotFoundException>(() => FetchAsync(server, Path.Combine(path, "missing", "file")));
		Assert.Equal(1, server.Requests);
	}

	[Fact]
	public async Task GivesUpAfterTheLastRetry() {
		var server = new Server(() => throw new HttpRequestException("Synthetic dropped connection."));
		await Assert.ThrowsAsync<ReleaseDownloadException>(() => FetchAsync(server));
		Assert.Equal(4, server.Requests);
	}

	[Fact]
	public async Task DoesNotRetryAMissingOrOversizedRelease() {
		var missing = new Server(() => new(HttpStatusCode.NotFound));
		await Assert.ThrowsAsync<ReleaseDownloadException>(() => FetchAsync(missing));
		Assert.Equal(1, missing.Requests);

		var oversized = new Server(() => new(HttpStatusCode.OK) { Content = new ByteArrayContent([.. Release, 0]) });
		await Assert.ThrowsAsync<InvalidDataException>(() => FetchAsync(oversized));
		Assert.Equal(1, oversized.Requests);
	}

	[Fact]
	public async Task GitHubDownloadsUseTheReleaseTag() {
		var server = new Server(() => new(HttpStatusCode.OK) { Content = new ByteArrayContent(Release) }) {
			Address = "https://github.com/Wiktor102/skillhold/releases/download/v1.1.0/client.tar.gz"
		};
		await FetchAsync(ReleaseTrustPolicy.GitHubReleaseOrigin, server, 0, path);
		Assert.Equal(Release, await File.ReadAllBytesAsync(path));
	}

	[Theory]
	[InlineData("https://github.com/release", "https://release-assets.githubusercontent.com/asset", true)]
	[InlineData("https://github.com/release", "https://renamed-assets.githubusercontent.com/asset", true)]
	[InlineData("https://github.com/release", "https://attackergithubusercontent.com/asset", false)]
	[InlineData("https://github.com/release", "https://attacker.example.invalid/.githubusercontent.com/asset", false)]
	[InlineData("https://releases.example.invalid/release", "https://release-assets.githubusercontent.com/asset", false)]
	public void OnlyGitHubReleasesMayComeFromGitHubAssetHosts(string release, string source, bool expected) =>
		Assert.Equal(expected, ReleaseDownload.IsExpectedHost(new Uri(release), new Uri(source)));

	[Fact]
	public async Task RefusesAReleaseServedByAnotherHost() {
		await using var host = await RedirectingHost.StartAsync((context, host) => context.Request.Path == "/1.1.0/client.tar.gz"
			? Redirect(context, host.HttpsOrigin.Replace("127.0.0.1", "localhost") + "/elsewhere")
			: context.Response.Body.WriteAsync(Release).AsTask());
		await Assert.ThrowsAsync<ReleaseDownloadException>(() => FetchAsync(host));
		Assert.Equal(["https /1.1.0/client.tar.gz", "https /elsewhere"], host.Requests);
		Assert.False(File.Exists(path));
	}

	[Fact]
	public async Task FollowsRedirectsToTheRelease() {
		await using var host = await RedirectingHost.StartAsync((context, _) => context.Request.Path.Value switch {
			"/1.1.0/client.tar.gz" => Redirect(context, "/renamed/client.tar.gz"),
			"/renamed/client.tar.gz" => Redirect(context, "/signed/client.tar.gz?signature=synthetic"),
			_ => context.Response.Body.WriteAsync(Release).AsTask()
		});
		await FetchAsync(host);
		Assert.Equal(Release, await File.ReadAllBytesAsync(path));
	}

	[Fact]
	public async Task RefusesARedirectToPlainHttp() {
		await using var host = await RedirectingHost.StartAsync((context, host) => context.Request.IsHttps
			? Redirect(context, host.HttpOrigin + "/client.tar.gz?signature=synthetic")
			: context.Response.Body.WriteAsync(Release).AsTask());
		var exception = await Assert.ThrowsAsync<ReleaseDownloadException>(() => FetchAsync(host));
		Assert.DoesNotContain("signature", exception.ToString());
		Assert.Equal(["https /1.1.0/client.tar.gz"], host.Requests);
		Assert.False(File.Exists(path));
	}

	[Fact]
	public async Task StopsAfterFiveRedirects() {
		await using var host = await RedirectingHost.StartAsync((context, _) => Redirect(context, "/again"));
		await Assert.ThrowsAsync<ReleaseDownloadException>(() => FetchAsync(host));
		Assert.Equal(6, host.Requests.Count);
	}

	[Fact]
	public async Task RetriesAFailedRedirectFromTheReleaseAddress() {
		await using var host = await RedirectingHost.StartAsync((context, host) => {
			if (context.Request.Path == "/1.1.0/client.tar.gz") return Redirect(context, "/signed/" + host.Requests.Count);
			if (context.Request.Path != "/signed/1") return context.Response.Body.WriteAsync(Release).AsTask();
			context.Response.StatusCode = 503;
			return Task.CompletedTask;
		});
		await FetchAsync(host);
		Assert.Equal(Release, await File.ReadAllBytesAsync(path));
		Assert.Equal(["https /1.1.0/client.tar.gz", "https /signed/1", "https /1.1.0/client.tar.gz", "https /signed/3"], host.Requests);
	}

	private Task FetchAsync(Server server, string? destination = null) =>
		FetchAsync("https://releases.example.invalid/skillhold/", server, server.Retries, destination ?? path);

	/// <summary>
	/// Uses the updater's own handler. It accepts any certificate from the local test host,
	/// because antivirus software such as Avast can replace the host's certificate with its own.
	/// </summary>
	private async Task FetchAsync(RedirectingHost host) {
		using var handler = ReleaseDownload.CreateHandler();
		handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
		await FetchAsync(host.HttpsOrigin, handler, 3, path);
	}

	private static Task FetchAsync(string origin, HttpMessageHandler handler, int retries, string destination) => ReleaseDownload.FetchAsync(
		new("/app", "/config", "/data", "/state", origin, "/key", "/helper", "1.0.0", "process"),
		"1.1.0", new("client", "linux", "x64", "client.tar.gz", new string('0', 64), Release.Length),
		destination, CancellationToken.None, handler, Enumerable.Repeat(TimeSpan.Zero, retries).ToArray());

	private static Task Redirect(HttpContext context, string location) {
		context.Response.Redirect(location);
		return Task.CompletedTask;
	}

	public void Dispose() => File.Delete(path);

	/// <summary>A response whose connection drops while its content arrives.</summary>
	private sealed class BrokenStream : MemoryStream {
		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
			throw new IOException("Synthetic connection reset.");
	}

	/// <summary>Answers requests in order and repeats the last answer.</summary>
	private sealed class Server(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler {
		public string Address { get; init; } = "https://releases.example.invalid/skillhold/1.1.0/client.tar.gz";
		public int Requests { get; private set; }
		public int Retries => Math.Max(3, answers.Length - 1);
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			Assert.Equal(Address, request.RequestUri!.AbsoluteUri);
			return Task.FromResult(answers[Math.Min(Requests++, answers.Length - 1)]());
		}
	}

	/// <summary>A local host that serves HTTPS and plain HTTP and records what it was asked for.</summary>
	private sealed class RedirectingHost(WebApplication app, X509Certificate2 certificate) : IAsyncDisposable {
		public ConcurrentQueue<string> Requests { get; } = new();
		public string HttpsOrigin => Address("https:");
		public string HttpOrigin => Address("http:");

		public static async Task<RedirectingHost> StartAsync(Func<HttpContext, RedirectingHost, Task> answer) {
			using var key = RSA.Create(2048);
			var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
			using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
			// Windows cannot serve TLS with the in-memory key of a freshly created certificate.
			var certificate = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
			var builder = WebApplication.CreateSlimBuilder();
			builder.WebHost.UseKestrelHttpsConfiguration().ConfigureKestrel(options => {
				options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate));
				options.Listen(IPAddress.Loopback, 0);
			});
			var host = new RedirectingHost(builder.Build(), certificate);
			host.App.Run(context => {
				host.Requests.Enqueue(context.Request.Scheme + " " + context.Request.Path);
				return answer(context, host);
			});
			await host.App.StartAsync();
			return host;
		}

		private WebApplication App => app;
		private string Address(string scheme) => app.Services.GetRequiredService<IServer>().Features
			.Get<IServerAddressesFeature>()!.Addresses.Single(address => address.StartsWith(scheme, StringComparison.Ordinal));

		public async ValueTask DisposeAsync() {
			await app.DisposeAsync();
			certificate.Dispose();
		}
	}
}