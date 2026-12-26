using System.Net;
using Skillhold.Contracts;
using Skillhold.ReleaseTrust;

namespace Skillhold.Updater;

public sealed class ReleaseDownloadException(Exception cause) : IOException("The release could not be downloaded.", cause);

public static class ReleaseDownload {
	private static readonly TimeSpan[] RetryPauses = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
	private static readonly TimeSpan StalledAfter = TimeSpan.FromMinutes(1);

	/// <summary>Follows redirects because GitHub Releases answers every download with one. .NET never follows HTTPS to plain HTTP.</summary>
	public static HttpClientHandler CreateHandler() => new() { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };

	/// <summary>GitHub has renamed its asset host before. Accepting only one name would strand installed clients.</summary>
	public static bool IsExpectedHost(Uri release, Uri source) => source.Host == release.Host ||
		release.Host == "github.com" && source.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);

	/// <summary>Downloads the signed artifact, retrying interruptions. The caller still verifies its hash.</summary>
	public static async Task FetchAsync(UpdateInstallation installation, string version, ReleaseArtifact artifact, string path,
		CancellationToken token, HttpMessageHandler? handler = null, IReadOnlyList<TimeSpan>? retryPauses = null) {
		var pauses = retryPauses ?? RetryPauses;
		using var http = new HttpClient(handler ?? CreateHandler()) { Timeout = StalledAfter };
		var origin = installation.ReleaseOrigin.TrimEnd('/') + "/";
		var tag = origin == ReleaseTrustPolicy.GitHubReleaseOrigin ? "v" + version : version;
		var address = new Uri(origin + tag + "/" + artifact.FileName);
		for (var attempt = 0; ; attempt++) {
			try {
				await FetchOnceAsync(http, address, artifact, path, token);
				return;
			} catch (Exception exception) when (IsInterruption(exception) && !token.IsCancellationRequested) {
				if (attempt == pauses.Count || !IsWorthRetrying(exception)) throw new ReleaseDownloadException(exception);
				await Task.Delay(pauses[attempt], token);
			}
		}
	}

	private static bool IsInterruption(Exception exception) => exception is HttpRequestException or OperationCanceledException;

	private static bool IsWorthRetrying(Exception exception) => exception is not HttpRequestException { StatusCode: { } status } ||
		(int)status >= 500 || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests;

	private static async Task FetchOnceAsync(HttpClient http, Uri address, ReleaseArtifact artifact, string path, CancellationToken token) {
		using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
		response.EnsureSuccessStatusCode();
		if (response.RequestMessage?.RequestUri is { } source && !IsExpectedHost(address, source))
			throw new HttpRequestException("The release was redirected to an unexpected host.", null, HttpStatusCode.BadRequest);
		await using var input = await response.Content.ReadAsStreamAsync(token);
		await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
		using var stalled = CancellationTokenSource.CreateLinkedTokenSource(token);
		var buffer = new byte[65536];
		long total = 0;
		while (true) {
			// HttpClient's timeout ends at the headers, so a connection that goes quiet needs its own limit.
			stalled.CancelAfter(StalledAfter);
			int count;
			// A full disk is an IOException too, but downloading again does not help against it.
			try { count = await input.ReadAsync(buffer, stalled.Token); } catch (IOException exception) { throw new HttpRequestException("The connection was lost.", exception); }
			if (count == 0) break;
			total += count;
			if (total > artifact.SizeBytes) throw new InvalidDataException("The download is larger than its signed size.");
			await output.WriteAsync(buffer.AsMemory(0, count), token);
		}
		if (total < artifact.SizeBytes) throw new HttpRequestException("The download ended early.");
		output.Flush(true);
	}
}