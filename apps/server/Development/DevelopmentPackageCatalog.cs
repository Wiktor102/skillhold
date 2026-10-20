using System.Security.Cryptography;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;

namespace Skillhold.Server.Development;

public sealed class DevelopmentPackageSettings {
	public string Root { get; init; } = ".dev/packages";
	public string PublicKeyPath { get; init; } = ".dev/trust/release-public-key.pem";
	public string CurrentBuildPath { get; init; } = ".dev/current-build.json";
}

public sealed class DevelopmentPackageCatalog(DevelopmentPackageSettings settings, IHostEnvironment environment) : IDisposable {
	private readonly SemaphoreSlim validationGate = new(1, 1);
	private VerifiedDevelopmentPackage? verifiedPackage;
	private string? verifiedStamp;
	private const string WindowsPrerequisite = "Windows x64 MSIX packages require a Windows build host, Windows SDK and an external Development signing certificate. Configure its publisher, certificate thumbprint and increasing development sequence before pnpm dev:packages. Trust the public certificate only on disposable development accounts. PowerShell 7 is not required to install.";
	private string Resolve(string path) => Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(environment.ContentRootPath, path));

	public async Task<DevelopmentPackagesResponse> GetStatusAsync(CancellationToken cancellationToken) {
		var current = ReadCurrent();
		try {
			var package = await ReadValidatedAsync(cancellationToken);
			var build = package.Build;
			var manifest = package.Manifest;
			return new(manifest.Version, build.SourceCommit, build.Dirty, build.InputFingerprint,
				manifest.PublishedAt, current is null || current.InputFingerprint != build.InputFingerprint ||
					current.Version != manifest.Version || current.SourceCommit != build.SourceCommit || current.Dirty != build.Dirty,
				manifest.Artifacts.Select(artifact => new DevelopmentPlatformDownload(artifact.Platform, artifact.Architecture,
					artifact.Platform == "linux" ? "install.sh" : artifact.FileName.EndsWith(".msix", StringComparison.Ordinal) ? artifact.FileName : "install.ps1", artifact.FileName)).ToArray(), WindowsPrerequisite);
		} catch (Exception exception) when (IsUnavailable(exception)) {
			return new(current?.Version ?? ProductVersion.Value, current?.SourceCommit ?? "unknown",
				current?.Dirty ?? false, current?.InputFingerprint ?? "", null, true, [], WindowsPrerequisite);
		}
	}

	public async Task<Stream?> OpenDownloadAsync(string fileName, CancellationToken cancellationToken) {
		if (!ReleaseVerifier.IsSafeFileName(fileName)) return null;
		FileStream? stream = null;
		try {
			var package = await ReadValidatedAsync(cancellationToken);
			var asset = package.Assets.SingleOrDefault(asset => asset.FileName == fileName);
			if (asset is null) return null;
			var path = Path.Combine(Resolve(settings.Root), "assets", fileName);
			TrustedReleaseCatalog.EnsureRegularPath(path);
			stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
			await ReleaseVerifier.VerifyArtifactAsync(stream, asset.Sha256, asset.SizeBytes, cancellationToken);
			stream.Position = 0;
			return stream;
		} catch (Exception exception) when (IsUnavailable(exception)) {
			if (stream is not null) await stream.DisposeAsync();
			return null;
		}
	}

	private CurrentBuild? ReadCurrent() {
		try {
			var current = JsonSerializer.Deserialize<CurrentBuild>(TrustedReleaseCatalog.ReadBounded(Resolve(settings.CurrentBuildPath), 64 * 1024), ReleaseVerifier.JsonOptions);
			return current is not null && ReleaseVerifier.IsSha256(current.InputFingerprint) &&
				!string.IsNullOrWhiteSpace(current.Version) && !string.IsNullOrWhiteSpace(current.SourceCommit) ? current : null;
		} catch (Exception exception) when (IsUnavailable(exception)) { return null; }
	}

	private async Task<VerifiedDevelopmentPackage> ReadValidatedAsync(CancellationToken cancellationToken) {
		await validationGate.WaitAsync(cancellationToken);
		try {
			while (true) {
				var stamp = ValidationStamp();
				if (verifiedPackage is not null && stamp == verifiedStamp) return verifiedPackage;
				var package = await DevelopmentPackageVerifier.VerifyAsync(Resolve(settings.Root), Resolve(settings.PublicKeyPath), cancellationToken);
				if (ValidationStamp() != stamp) continue;
				verifiedStamp = stamp;
				return verifiedPackage = package;
			}
		} finally { validationGate.Release(); }
	}

	private string ValidationStamp() => string.Join(';', Directory.EnumerateFiles(Path.Combine(Resolve(settings.Root), "assets"))
		.Append(Path.Combine(Resolve(settings.Root), "catalog.json")).Append(Resolve(settings.PublicKeyPath))
		.Order(StringComparer.Ordinal).Select(path => {
			TrustedReleaseCatalog.EnsureRegularPath(path);
			var file = new FileInfo(path);
			return $"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}|{file.CreationTimeUtc.Ticks}";
		}));

	public void Dispose() => validationGate.Dispose();
	private static bool IsUnavailable(Exception exception) => exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or CryptographicException or ArgumentException or InvalidOperationException;
	private sealed record CurrentBuild(string Version, string SourceCommit, bool Dirty, string InputFingerprint);
}