using System.Net;
using System.Security.Cryptography;
using Skillhold.Contracts;

namespace Skillhold.ReleaseTrust;

public static class ReleaseTrustPolicy {
	public const string GitHubReleaseOrigin = "https://github.com/Wiktor102/skillhold/releases/download/";

	public static Uri ArtifactAddress(string origin, string version, string fileName) {
		_ = ReleaseVersion.Compare(version, version);
		if (!ReleaseVerifier.IsSafeFileName(fileName)) throw new InvalidDataException("Invalid release asset name.");
		var directory = EnsureOrigin(origin);
		return new Uri(directory, (directory.AbsoluteUri == GitHubReleaseOrigin ? "v" : "") + version + "/" + fileName);
	}

	public static bool AllowsRedirect(Uri source, Uri target) =>
		target.Scheme == Uri.UriSchemeHttps && target.UserInfo.Length == 0 && target.Fragment.Length == 0 &&
		(source.Host == "github.com" || IsGitHubAssetHost(source)
			? IsGitHubAssetHost(target) && target.IsDefaultPort
			: target.GetLeftPart(UriPartial.Authority) == source.GetLeftPart(UriPartial.Authority));

	// GitHub has renamed its asset host before. Pinning one name would strand installed clients.
	private static bool IsGitHubAssetHost(Uri uri) => uri.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);

	/// <summary>Uses a client with automatic redirects disabled. The caller owns the returned response.</summary>
	public static async Task<HttpResponseMessage> GetResponseAsync(HttpClient http, Uri address, CancellationToken token) {
		for (var redirects = 0; ; redirects++) {
			var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
			if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
			var location = response.Headers.Location;
			response.Dispose();
			if (redirects == 5 || location is null || !Uri.TryCreate(address, location, out var target) ||
				!AllowsRedirect(address, target))
				throw new HttpRequestException("Release redirect is not trusted.", null, HttpStatusCode.BadRequest);
			address = target;
		}
	}

	public static Uri EnsureOrigin(string origin) {
		if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
			uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
			origin.Any(char.IsWhiteSpace) || origin.Contains('\\') ||
			origin.Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or "..") ||
			uri.AbsolutePath.Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or ".." ||
				Uri.UnescapeDataString(segment).Contains('/') || Uri.UnescapeDataString(segment).Contains('\\')))
			throw new InvalidDataException("Release origin must be an HTTPS directory without credentials, query or fragment.");
		if (uri.Host == "github.com" && uri.AbsoluteUri.TrimEnd('/') + "/" != GitHubReleaseOrigin)
			throw new InvalidDataException("Only the configured Skillhold GitHub release repository is trusted.");
		return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
	}
}

public sealed record TrustedRelease(
	string ReleaseId,
	ReleaseManifest Manifest,
	string ManifestBase64,
	string SignatureBase64,
	string TrustKeyId,
	string ReleaseOrigin);

public static class TrustedReleaseCatalog {
	public const int MaximumReleases = 50;

	// Import is an explicit operator action. The server never downloads a new trust key.
	public static async Task ImportGitHubAsync(HttpClient http, string version, string publicKeyPem,
		string directory, CancellationToken token) {
		_ = WindowsPackageVersion.ToNumeric(version);
		var root = Directory.CreateDirectory(Path.GetFullPath(directory));
		EnsureRegularPath(root);
		var destination = Path.Combine(root.FullName, version);
		if (Directory.Exists(destination) || root.EnumerateDirectories().Take(MaximumReleases).Count() >= MaximumReleases)
			throw new InvalidDataException("Release is already installed or catalog is full.");

		async Task<byte[]> DownloadAsync(string name, int maximum) {
			var address = ReleaseTrustPolicy.ArtifactAddress(ReleaseTrustPolicy.GitHubReleaseOrigin, version, name);
			using var response = await ReleaseTrustPolicy.GetResponseAsync(http, address, token);
			response.EnsureSuccessStatusCode();
			await response.Content.LoadIntoBufferAsync(maximum, token);
			return await response.Content.ReadAsByteArrayAsync(token);
		}

		var bytes = await DownloadAsync("release.json", ReleaseVerifier.MaximumManifestBytes);
		var signature = await DownloadAsync("release.sig", 4096);
		var manifest = ReleaseVerifier.Verify(bytes, System.Text.Encoding.ASCII.GetString(signature), publicKeyPem);
		if (manifest.Version != version || manifest.Protocol.Minimum > 1 || manifest.Protocol.Maximum < 1)
			throw new InvalidDataException("The signed release does not match the requested version and protocol.");

		// Stage beside the catalog so a concurrent reader never sees a partial entry.
		var temporary = Path.Combine(root.Parent?.FullName ?? throw new InvalidDataException("Use a catalog subdirectory."), $".skillhold-release-{Guid.NewGuid():N}");
		Directory.CreateDirectory(temporary);
		try {
			await File.WriteAllBytesAsync(Path.Combine(temporary, "release.json"), bytes, token);
			await File.WriteAllBytesAsync(Path.Combine(temporary, "release.sig"), signature, token);
			Directory.Move(temporary, destination);
		} finally {
			if (Directory.Exists(temporary)) Directory.Delete(temporary, true);
		}
	}

	// Only operator-installed catalogs are read. HTTP requests cannot add paths or trust keys.
	public static IReadOnlyList<TrustedRelease> Load(string directory, string publicKeyPem,
		string origin, bool allowDevelopment = false) {
		var releaseOrigin = ReleaseTrustPolicy.EnsureOrigin(origin).AbsoluteUri;
		var keyId = ReleaseVerifier.KeyId(publicKeyPem);
		var root = new DirectoryInfo(Path.GetFullPath(directory));
		if (!root.Exists) throw new InvalidDataException("The configured release catalog does not exist.");
		EnsureRegularPath(root);
		var versions = root.EnumerateDirectories().Take(MaximumReleases + 1).ToArray();
		if (versions.Length > MaximumReleases)
			throw new InvalidDataException("Release catalog exceeds its retention limit.");
		var results = new List<TrustedRelease>();
		foreach (var version in versions.OrderBy(d => d.Name, StringComparer.Ordinal)) {
			EnsureRegularPath(version);
			var bytes = ReadBounded(Path.Combine(version.FullName, "release.json"), ReleaseVerifier.MaximumManifestBytes);
			var signature = System.Text.Encoding.ASCII.GetString(ReadBounded(
				Path.Combine(version.FullName, "release.sig"), 4096)).Trim();
			var manifest = ReleaseVerifier.Verify(bytes, signature, publicKeyPem, allowDevelopment);
			if (manifest.Version != version.Name)
				throw new InvalidDataException("Release catalog directory and signed version differ.");
			_ = ReleaseVersion.Compare(manifest.Version, manifest.Version);
			if (manifest.Protocol.Minimum > 1 || manifest.Protocol.Maximum < 1)
				throw new InvalidDataException("Catalog release is incompatible with the server protocol.");
			results.Add(new(Convert.ToHexStringLower(SHA256.HashData(bytes)), manifest,
				Convert.ToBase64String(bytes), signature, keyId, releaseOrigin));
		}
		return results.OrderByDescending(r => r.Manifest.Version, Comparer<string>.Create(ReleaseVersion.Compare)).ToArray();
	}

	public static byte[] ReadBounded(string path, int maximumBytes) {
		var info = new FileInfo(path);
		EnsureRegularPath(info);
		using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		if (file.Length is <= 0 || file.Length > maximumBytes)
			throw new InvalidDataException("Release catalog file exceeds its size limit.");
		var bytes = new byte[checked((int)file.Length)];
		file.ReadExactly(bytes);
		return bytes;
	}

	public static void EnsureRegularPath(string path) => EnsureRegularPath(new FileInfo(Path.GetFullPath(path)));
	private static void EnsureRegularPath(FileSystemInfo info) {
		for (FileSystemInfo? current = info; current is not null;
			current = current is DirectoryInfo directory ? directory.Parent : ((FileInfo)current).Directory)
			if (current.LinkTarget is not null || current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
				throw new InvalidDataException("Release catalog paths cannot contain links or reparse points.");
	}
}