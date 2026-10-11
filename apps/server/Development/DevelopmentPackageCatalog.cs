using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;

namespace Skillhold.Server.Development;

public sealed class DevelopmentPackageSettings {
	public string Root { get; init; } = ".dev/packages";
	public string PublicKeyPath { get; init; } = ".dev/trust/release-public-key.pem";
	public string CurrentBuildPath { get; init; } = ".dev/current-build.json";
}

public sealed partial class DevelopmentPackageCatalog(DevelopmentPackageSettings settings, IHostEnvironment environment) : IDisposable {
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
	private readonly SemaphoreSlim validationGate = new(1, 1);
	private PackageCatalog? verifiedCatalog;
	private string? verifiedStamp;
	private const string WindowsPrerequisite = "Windows x64 packages require a Windows build host with .NET 10 and the Windows App SDK. Run pnpm dev:packages there, then supply matching Windows-built packages. Installation currently requires PowerShell 7.4 or later.";
	private string Resolve(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(environment.ContentRootPath, path));

	public async Task<DevelopmentPackagesResponse> GetStatusAsync(CancellationToken cancellationToken) {
		var current = await ReadCurrentAsync(cancellationToken);
		try {
			var catalog = await ReadValidatedAsync(cancellationToken);
			return new(catalog.Version, catalog.SourceCommit, catalog.Dirty, catalog.InputFingerprint,
				catalog.BuiltAt, current is null || current.InputFingerprint != catalog.InputFingerprint ||
					current.Version != catalog.Version || current.SourceCommit != catalog.SourceCommit || current.Dirty != catalog.Dirty,
				catalog.Platforms, WindowsPrerequisite);
		} catch (Exception exception) when (IsUnavailable(exception)) {
			return new(current?.Version ?? ProductVersion.Value, current?.SourceCommit ?? "unknown",
				current?.Dirty ?? false, current?.InputFingerprint ?? "", null, true, [], WindowsPrerequisite);
		}
	}

	public async Task<Stream?> OpenDownloadAsync(string fileName, CancellationToken cancellationToken) {
		if (!FileNamePattern().IsMatch(fileName) || fileName.Contains("..", StringComparison.Ordinal)) return null;
		FileStream? stream = null;
		try {
			var advertised = JsonSerializer.Deserialize<PackageCatalog>(await ReadBoundedAsync(
				Path.Combine(Resolve(settings.Root), "catalog.json"), 64 * 1024, cancellationToken), JsonOptions);
			if (advertised?.Assets is null || !advertised.Assets.Any(asset => asset is not null && asset.FileName == fileName)) return null;
			var catalog = await ReadValidatedAsync(cancellationToken);
			var asset = catalog.Assets.SingleOrDefault(asset => asset.FileName == fileName);
			if (asset is null) return null;
			var path = AssetPath(fileName);
			EnsureRegularPath(path);
			stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
			if (stream.Length != asset.SizeBytes ||
				Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken)) != asset.Sha256) {
				await stream.DisposeAsync();
				return null;
			}
			stream.Position = 0;
			return stream;
		} catch (Exception exception) when (IsUnavailable(exception)) {
			if (stream is not null) await stream.DisposeAsync();
			return null;
		}
	}

	private async Task<CurrentBuild?> ReadCurrentAsync(CancellationToken cancellationToken) {
		try {
			var current = JsonSerializer.Deserialize<CurrentBuild>(await ReadBoundedAsync(Resolve(settings.CurrentBuildPath), 64 * 1024, cancellationToken), JsonOptions);
			return current is not null && HashPattern().IsMatch(current.InputFingerprint ?? "") &&
				!string.IsNullOrWhiteSpace(current.Version) && !string.IsNullOrWhiteSpace(current.SourceCommit) ? current : null;
		} catch (Exception exception) when (IsUnavailable(exception)) { return null; }
	}

	private async Task<PackageCatalog> ReadValidatedAsync(CancellationToken cancellationToken) {
		await validationGate.WaitAsync(cancellationToken);
		try { return await ValidateCatalogAsync(cancellationToken); } finally { validationGate.Release(); }
	}

	private async Task<PackageCatalog> ValidateCatalogAsync(CancellationToken cancellationToken) {
		var root = Resolve(settings.Root);
		var catalog = JsonSerializer.Deserialize<PackageCatalog>(
			await ReadBoundedAsync(Path.Combine(root, "catalog.json"), 64 * 1024, cancellationToken), JsonOptions)
			?? throw new InvalidDataException("Development catalog is missing.");
		if (catalog.SchemaVersion != 1 || catalog.Assets is null || catalog.Assets.Count is < 4 or > 8 ||
			catalog.Platforms is null || catalog.Platforms.Count is < 1 or > 2 || catalog.BuiltAt == default ||
			!HashPattern().IsMatch(catalog.InputFingerprint ?? "")) throw new InvalidDataException("Development catalog is invalid.");
		if (catalog.Assets.Any(asset => asset is null)) throw new InvalidDataException("Development asset is missing.");
		var stamp = ValidationStamp(root, catalog);
		if (verifiedCatalog is not null && stamp == verifiedStamp) return verifiedCatalog;
		var manifestBytes = await ReadBoundedAsync(AssetPath("release.json"), ReleaseVerifier.MaximumManifestBytes, cancellationToken);
		var signatureBytes = await ReadBoundedAsync(AssetPath("release.sig"), 16 * 1024, cancellationToken);
		var publicKeyBytes = await ReadBoundedAsync(Resolve(settings.PublicKeyPath), 16 * 1024, cancellationToken);
		var manifest = ReleaseVerifier.Verify(manifestBytes,
			System.Text.Encoding.UTF8.GetString(signatureBytes), System.Text.Encoding.UTF8.GetString(publicKeyBytes), true);
		if (manifest.Trust != "development" || manifest.Version != catalog.Version ||
			manifest.Artifacts.Any(artifact => artifact.Component != "client")) throw new InvalidDataException("Development client manifest required.");
		var expected = new HashSet<string>(StringComparer.Ordinal) { "release.json", "release.sig", "release-public-key.pem" };
		var platforms = new HashSet<string>(StringComparer.Ordinal);
		foreach (var platform in catalog.Platforms) {
			if (platform is null) throw new InvalidDataException("Development platform is missing.");
			var artifact = ReleaseVerifier.SelectArtifact(manifest, "client", platform.Platform, platform.Architecture, 1, true);
			var installer = platform.Platform == "linux" ? "install.sh" : "install.ps1";
			if (!platforms.Add(platform.Platform) || platform.ArtifactFileName != artifact.FileName || platform.InstallerFileName != installer)
				throw new InvalidDataException("Development platform entry is invalid.");
			expected.Add(installer);
			expected.Add(artifact.FileName);
		}
		if (platforms.Count != manifest.Artifacts.Count) throw new InvalidDataException("Development platform inventory differs from signed manifest.");
		foreach (var asset in catalog.Assets) {
			if (asset is null || !expected.Remove(asset.FileName) || !FileNamePattern().IsMatch(asset.FileName) ||
				!HashPattern().IsMatch(asset.Sha256) || asset.SizeBytes is <= 0 or > ReleaseVerifier.MaximumArtifactBytes)
				throw new InvalidDataException("Unsafe development asset.");
			var artifact = manifest.Artifacts.SingleOrDefault(artifact => artifact.FileName == asset.FileName);
			if (artifact is not null && (asset.Sha256 != artifact.Sha256 || asset.SizeBytes != artifact.SizeBytes))
				throw new InvalidDataException("Development asset differs from signed manifest.");
			var path = AssetPath(asset.FileName);
			EnsureRegularPath(path);
			await using var stream = File.OpenRead(path);
			if (stream.Length != asset.SizeBytes || Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken)) != asset.Sha256)
				throw new InvalidDataException("Development asset is incomplete or corrupt.");
		}
		if (expected.Count != 0) throw new InvalidDataException("Development assets are incomplete.");
		var servedKey = System.Text.Encoding.UTF8.GetString(await ReadBoundedAsync(AssetPath("release-public-key.pem"), 16 * 1024, cancellationToken));
		var pinnedKey = System.Text.Encoding.UTF8.GetString(await ReadBoundedAsync(Resolve(settings.PublicKeyPath), 16 * 1024, cancellationToken));
		if (ReleaseVerifier.KeyId(servedKey) != ReleaseVerifier.KeyId(pinnedKey)) throw new InvalidDataException("Development public key differs from local trust.");
		verifiedCatalog = catalog;
		verifiedStamp = stamp;
		return catalog;
	}

	private string ValidationStamp(string root, PackageCatalog catalog) {
		var stamp = new System.Text.StringBuilder();
		foreach (var path in new[] { Path.Combine(root, "catalog.json"), Resolve(settings.PublicKeyPath) }
			.Concat(catalog.Assets.Select(asset => AssetPath(asset.FileName)))) {
			EnsureRegularPath(path);
			var file = new FileInfo(path);
			stamp.Append(path).Append('|').Append(file.Length).Append('|')
				.Append(file.LastWriteTimeUtc.Ticks).Append('|').Append(file.CreationTimeUtc.Ticks).Append(';');
		}
		return stamp.ToString();
	}

	private string AssetPath(string fileName) {
		if (!FileNamePattern().IsMatch(fileName) || fileName.Contains("..", StringComparison.Ordinal)) throw new InvalidDataException("Invalid asset name.");
		return Path.Combine(Resolve(settings.Root), "assets", fileName);
	}

	private static async Task<byte[]> ReadBoundedAsync(string path, int maximumBytes, CancellationToken cancellationToken) {
		EnsureRegularPath(path);
		await using var stream = File.OpenRead(path);
		if (stream.Length is <= 0 || stream.Length > maximumBytes) throw new InvalidDataException("Development metadata exceeds its size limit.");
		var bytes = new byte[checked((int)stream.Length)];
		await stream.ReadExactlyAsync(bytes, cancellationToken);
		return bytes;
	}

	private static void EnsureRegularPath(string path) {
		for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current)) {
			if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Development assets cannot contain links.");
		}
	}

	public void Dispose() => validationGate.Dispose();

	private static bool IsUnavailable(Exception exception) => exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or CryptographicException or ArgumentException or InvalidOperationException;
	private sealed record CurrentBuild(string Version, string SourceCommit, bool Dirty, string InputFingerprint);
	private sealed record CatalogAsset(string FileName, string Sha256, long SizeBytes);
	private sealed record PackageCatalog(int SchemaVersion, string Version, string SourceCommit, bool Dirty,
		string InputFingerprint, DateTimeOffset BuiltAt, IReadOnlyList<DevelopmentPlatformDownload> Platforms, IReadOnlyList<CatalogAsset> Assets);
	[GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,180}$", RegexOptions.CultureInvariant)]
	private static partial Regex FileNamePattern();
	[GeneratedRegex(@"^[a-f0-9]{64}$", RegexOptions.CultureInvariant)]
	private static partial Regex HashPattern();
}