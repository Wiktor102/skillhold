using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Skillhold.ReleaseTrust;

namespace Skillhold.Updater;

public static class NativePackageInstallation {
	public static void Register(string binaryRoot, string configRoot, string dataRoot, string version) {
		if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(binaryRoot, "native-package.json"))) return;
		RegisterCore(binaryRoot, configRoot, dataRoot, version);
	}

	internal static void RegisterCore(string binaryRoot, string configRoot, string dataRoot, string version) {
		var metadataPath = Path.Combine(binaryRoot, "native-package.json");
		var metadata = JsonSerializer.Deserialize<NativePackageMetadata>(File.ReadAllText(metadataPath), ReleaseVerifier.JsonOptions)
			?? throw new InvalidDataException("Native package metadata is missing.");
		if (metadata.SchemaVersion != 1 || metadata.PackageName != (metadata.Development ? "Skillhold.Development" : "Skillhold"))
			throw new InvalidDataException("Native package identity is unsupported.");
		var existing = UpdateInstallation.LoadForNativeRegistration(configRoot);
		if (existing is not null && existing.Lifecycle != "msix")
			throw new InvalidDataException("Remove the previous script installation's startup tasks before migrating to MSIX. Keep its configuration and data.");
		// A development package without an HTTPS release origin can still pair and sync.
		if (metadata.ReleaseOrigin is null || metadata.Development) {
			if (existing is not null)
				throw new InvalidDataException("This package disables dashboard updates but retained update trust exists. Use separate configuration/data roots or explicit repair before starting.");
			return;
		}
		_ = ReleaseTrustPolicy.EnsureOrigin(metadata.ReleaseOrigin);
		var installedKey = Path.Combine(binaryRoot, "release-public-key.pem");
		TrustedReleaseCatalog.EnsureRegularPath(installedKey);
		var publicKey = File.ReadAllText(installedKey);
		if (existing is not null) {
			EnsureNoLinks(existing.PublicKeyPath);
			if (existing.PackageName != metadata.PackageName || existing.PackagePublisher != metadata.Publisher ||
				existing.DevelopmentPackage != metadata.Development ||
				existing.ReleaseOrigin.TrimEnd('/') != metadata.ReleaseOrigin.TrimEnd('/') ||
				ReleaseVerifier.KeyId(File.ReadAllText(existing.PublicKeyPath)) != ReleaseVerifier.KeyId(publicKey))
				throw new InvalidDataException("Native package changes pinned update trust. Explicit repair is required.");
		}
		var destination = PrepareHelperCache(binaryRoot, dataRoot);
		var key = Path.Combine(destination, "release-public-key.pem");
		var installation = new UpdateInstallation(binaryRoot, configRoot, dataRoot, Path.Combine(dataRoot, "state"),
			metadata.ReleaseOrigin, key, Path.Combine(destination, "Skillhold.Updater.exe"), version, "msix",
			PackageName: metadata.PackageName, PackagePublisher: metadata.Publisher, DevelopmentPackage: metadata.Development);
		installation.Validate();
		EnsureNoLinks(Path.Combine(configRoot, "update-config.json"));
		UpdateFiles.Write(Path.Combine(configRoot, "update-config.json"), installation);
	}

	public static bool MatchesActivePackage(string binaryRoot, UpdateInstallation installation) {
		var path = Path.Combine(binaryRoot, "native-package.json");
		if (!File.Exists(path)) return installation.Lifecycle != "msix";
		var metadata = JsonSerializer.Deserialize<NativePackageMetadata>(File.ReadAllText(path), ReleaseVerifier.JsonOptions)
			?? throw new InvalidDataException("Native package metadata is missing.");
		return metadata.SchemaVersion == 1 && !metadata.Development && metadata.PackageName == "Skillhold" &&
			metadata.ReleaseOrigin is not null && installation.Lifecycle == "msix" && !installation.DevelopmentPackage &&
			metadata.PackageName == installation.PackageName && metadata.Publisher == installation.PackagePublisher &&
			metadata.ReleaseOrigin.TrimEnd('/') == installation.ReleaseOrigin.TrimEnd('/') &&
			ReleaseVerifier.KeyId(File.ReadAllText(Path.Combine(binaryRoot, "release-public-key.pem"))) ==
			ReleaseVerifier.KeyId(File.ReadAllText(installation.PublicKeyPath));
	}

	internal static string PrepareHelperCache(string binaryRoot, string dataRoot) {
		var source = Path.Combine(binaryRoot, "updater");
		EnsureNoLinks(source);
		var files = Directory.GetFiles(source, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
		using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		foreach (var file in files) {
			TrustedReleaseCatalog.EnsureRegularPath(file);
			fingerprint.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(source, file)));
			fingerprint.AppendData([0]);
			fingerprint.AppendData(File.ReadAllBytes(file));
		}
		var destination = Path.Combine(dataRoot, "native-updater", Convert.ToHexStringLower(fingerprint.GetHashAndReset()));
		foreach (var file in files)
			PrepareCachedFile(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
		PrepareCachedFile(Path.Combine(binaryRoot, "release-public-key.pem"), Path.Combine(destination, "release-public-key.pem"));
		return destination;
	}

	private static void PrepareCachedFile(string source, string target) {
		TrustedReleaseCatalog.EnsureRegularPath(source);
		EnsureNoLinks(target);
		using var input = File.OpenRead(source);
		var expected = SHA256.HashData(input);
		if (File.Exists(target)) {
			using var cached = File.OpenRead(target);
			if (SHA256.HashData(cached).SequenceEqual(expected)) return;
		}
		Directory.CreateDirectory(Path.GetDirectoryName(target)!);
		var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try {
			using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
				input.Position = 0;
				input.CopyTo(output);
				output.Flush(true);
			}
			using (var complete = File.OpenRead(temporary))
				if (!SHA256.HashData(complete).SequenceEqual(expected))
					throw new InvalidDataException("The external update helper copy failed verification.");
			EnsureNoLinks(target);
			File.Move(temporary, target, overwrite: true);
		} finally {
			File.Delete(temporary);
		}
	}

	internal static void EnsureNoLinks(string path) {
		for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current)) {
			try {
				if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
					throw new InvalidDataException("Native installation state cannot contain links.");
			} catch (FileNotFoundException) { } catch (DirectoryNotFoundException) { }
		}
	}

	private sealed record NativePackageMetadata(int SchemaVersion, string PackageName, string Publisher, string? ReleaseOrigin, bool Development);
}