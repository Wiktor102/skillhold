using System.Security.Cryptography;
using Skillhold.Contracts;

namespace Skillhold.ReleaseTrust;

public static class ReleaseTrustPolicy {
	public const string GitHubReleaseOrigin = "https://github.com/Wiktor102/skillhold/releases/download/";

	public static Uri EnsureOrigin(string origin) {
		if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
			uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
			origin.Any(char.IsWhiteSpace) || origin.Contains('\\') ||
			origin.Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or "..") ||
			uri.AbsolutePath.Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or ".." ||
				Uri.UnescapeDataString(segment).Contains('/') || Uri.UnescapeDataString(segment).Contains('\\')))
			throw new InvalidDataException("Release origin must be an HTTPS directory without credentials, query or fragment.");
		if (uri.Host == "github.com" && uri.AbsoluteUri.TrimEnd('/') + "/" != GitHubReleaseOrigin)
			throw new InvalidDataException("Only the Skillhold release repository is trusted on GitHub.");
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