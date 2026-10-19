using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Skillhold.ReleaseTrust;

namespace Skillhold.Updater;

public static class NativePackageInstallation {
	public static void Register(string binaryRoot, string configRoot, string dataRoot, string version) {
		var metadataPath = Path.Combine(binaryRoot, "native-package.json");
		if (!OperatingSystem.IsWindows() || !File.Exists(metadataPath)) return;
		var metadata = JsonSerializer.Deserialize<NativePackageMetadata>(File.ReadAllText(metadataPath), ReleaseVerifier.JsonOptions)
			?? throw new InvalidDataException("Native package metadata is missing.");
		if (metadata.SchemaVersion != 1 || metadata.PackageName != (metadata.Development ? "Skillhold.Development" : "Skillhold"))
			throw new InvalidDataException("Native package identity is unsupported.");
		var existing = UpdateInstallation.Load(configRoot);
		if (existing is not null && existing.Lifecycle != "msix")
			throw new InvalidDataException("Remove the previous script installation's startup tasks before migrating to MSIX. Keep its configuration and data.");
		// A development package without an HTTPS release origin can still pair and sync.
		if (metadata.ReleaseOrigin is null || metadata.Development) return;
		_ = ReleaseTrustPolicy.EnsureOrigin(metadata.ReleaseOrigin);
		var source = Path.Combine(binaryRoot, "updater");
		var files = Directory.GetFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
		using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		foreach (var file in files) {
			TrustedReleaseCatalog.EnsureRegularPath(file);
			fingerprint.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(source, file)));
			fingerprint.AppendData([0]);
			fingerprint.AppendData(File.ReadAllBytes(file));
		}
		var destination = Path.Combine(dataRoot, "native-updater", Convert.ToHexStringLower(fingerprint.GetHashAndReset()));
		foreach (var file in files) {
			var target = Path.Combine(destination, Path.GetRelativePath(source, file));
			EnsureNoLinks(target);
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			if (!File.Exists(target)) {
				try { using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None); using var input = File.OpenRead(file); input.CopyTo(output); output.Flush(true); } catch (IOException) when (File.Exists(target)) { }
			}
			using var actual = File.OpenRead(target);
			using var expected = File.OpenRead(file);
			if (!SHA256.HashData(actual).SequenceEqual(SHA256.HashData(expected)))
				throw new InvalidDataException("The external update helper differs from the installed package. Repair is required.");
		}
		var key = Path.Combine(destination, "release-public-key.pem");
		EnsureNoLinks(key);
		var publicKey = File.ReadAllText(Path.Combine(binaryRoot, "release-public-key.pem"));
		if (existing is not null && (existing.PackageName != metadata.PackageName || existing.PackagePublisher != metadata.Publisher ||
			existing.ReleaseOrigin.TrimEnd('/') != metadata.ReleaseOrigin.TrimEnd('/') ||
			ReleaseVerifier.KeyId(File.ReadAllText(existing.PublicKeyPath)) != ReleaseVerifier.KeyId(publicKey)))
			throw new InvalidDataException("Native package changes pinned update trust. Explicit repair is required.");
		if (File.Exists(key) && File.ReadAllText(key) != publicKey) throw new InvalidDataException("External release trust differs.");
		if (!File.Exists(key)) File.WriteAllText(key, publicKey);
		var installation = new UpdateInstallation(binaryRoot, configRoot, dataRoot, Path.Combine(dataRoot, "state"),
			metadata.ReleaseOrigin, key, Path.Combine(destination, "Skillhold.Updater.exe"), version, "msix",
			PackageName: metadata.PackageName, PackagePublisher: metadata.Publisher, DevelopmentPackage: metadata.Development);
		installation.Validate();
		EnsureNoLinks(Path.Combine(configRoot, "update-config.json"));
		UpdateFiles.Write(Path.Combine(configRoot, "update-config.json"), installation);
	}

	internal static void EnsureNoLinks(string path) {
		for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
			if ((File.Exists(current) || Directory.Exists(current)) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
				throw new InvalidDataException("Native installation state cannot contain links.");
	}

	private sealed record NativePackageMetadata(int SchemaVersion, string PackageName, string Publisher, string? ReleaseOrigin, bool Development);
}