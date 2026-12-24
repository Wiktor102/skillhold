using System.Net;
using Skillhold.Contracts;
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

	private Task FetchAsync(Server server, string? destination = null) => ReleaseDownload.FetchAsync(
		new("/app", "/config", "/data", "/state", "https://releases.example.invalid/skillhold/", "/key", "/helper", "1.0.0", "process"),
		"1.1.0", new("client", "linux", "x64", "client.tar.gz", new string('0', 64), Release.Length),
		destination ?? path, CancellationToken.None, server, Enumerable.Repeat(TimeSpan.Zero, server.Retries).ToArray());

	public void Dispose() => File.Delete(path);

	/// <summary>A response whose connection drops while its content arrives.</summary>
	private sealed class BrokenStream : MemoryStream {
		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
			throw new IOException("Synthetic connection reset.");
	}

	/// <summary>Answers requests in order and repeats the last answer.</summary>
	private sealed class Server(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler {
		public int Requests { get; private set; }
		public int Retries => Math.Max(3, answers.Length - 1);
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
			Assert.Equal("https://releases.example.invalid/skillhold/1.1.0/client.tar.gz", request.RequestUri!.AbsoluteUri);
			return Task.FromResult(answers[Math.Min(Requests++, answers.Length - 1)]());
		}
	}
}