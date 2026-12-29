using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Skillhold.Contracts;

namespace Skillhold.ReleaseTrust;

public sealed record DevelopmentPackageAsset(string FileName, string Sha256, long SizeBytes);
public sealed record DevelopmentPackageBuild(int SchemaVersion, string SourceCommit, [property: JsonRequired] bool Dirty,
	string InputFingerprint, IReadOnlyList<DevelopmentPackageAsset> Installers);
public sealed record VerifiedDevelopmentPackage(DevelopmentPackageBuild Build, ReleaseManifest Manifest,
	IReadOnlyList<DevelopmentPackageAsset> Assets);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
	GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ReleaseManifest))]
[JsonSerializable(typeof(DevelopmentPackageBuild))]
internal sealed partial class ReleaseJson : JsonSerializerContext;

public static class DevelopmentPackageVerifier {
	public static async Task<VerifiedDevelopmentPackage> VerifyAsync(string directory, string pinnedPublicKeyPath,
		CancellationToken cancellationToken = default) {
		var buildBytes = TrustedReleaseCatalog.ReadBounded(Path.Combine(directory, "catalog.json"), 64 * 1024);
		ReleaseVerifier.RejectDuplicateProperties(buildBytes);
		var build = JsonSerializer.Deserialize(buildBytes, ReleaseJson.Default.DevelopmentPackageBuild)
			?? throw new InvalidDataException("Development build metadata is missing.");
		if (build.SchemaVersion != 2 || build.SourceCommit is null || build.SourceCommit.Length != 40 ||
			build.SourceCommit.Any(character => !char.IsAsciiHexDigitLower(character)) ||
			!ReleaseVerifier.IsSha256(build.InputFingerprint) || build.Installers is null || build.Installers.Count > 2)
			throw new InvalidDataException("Development build metadata is invalid.");
		var assets = new List<DevelopmentPackageAsset>();
		byte[] ReadAsset(string name, int maximum) {
			var bytes = TrustedReleaseCatalog.ReadBounded(Path.Combine(directory, "assets", name), maximum);
			assets.Add(new(name, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length));
			return bytes;
		}
		var manifestBytes = ReadAsset("release.json", ReleaseVerifier.MaximumManifestBytes);
		var signature = Encoding.UTF8.GetString(ReadAsset("release.sig", 16 * 1024));
		var pinnedKey = Encoding.UTF8.GetString(TrustedReleaseCatalog.ReadBounded(pinnedPublicKeyPath, 16 * 1024));
		var manifest = ReleaseVerifier.Verify(manifestBytes, signature, pinnedKey, allowDevelopment: true);
		if (manifest.Trust != "development" || manifest.Artifacts.Any(artifact => artifact.Component != "client") ||
			manifest.Protocol.Minimum > 1 || manifest.Protocol.Maximum < 1)
			throw new InvalidDataException("A compatible development client manifest is required.");
		var servedKey = Encoding.UTF8.GetString(ReadAsset("release-public-key.pem", 16 * 1024));
		if (ReleaseVerifier.KeyId(servedKey) != ReleaseVerifier.KeyId(pinnedKey))
			throw new InvalidDataException("Development public key differs from local trust.");
		var expectedInstallers = manifest.Artifacts.Where(artifact => artifact.Platform == "linux")
			.Select(_ => "install.sh").ToHashSet(StringComparer.Ordinal);
		foreach (var installer in build.Installers) {
			if (installer is null || !expectedInstallers.Remove(installer.FileName) || !ReleaseVerifier.IsSha256(installer.Sha256) ||
				installer.SizeBytes is <= 0 or > ReleaseVerifier.MaximumArtifactBytes)
				throw new InvalidDataException("Development installer inventory is invalid.");
		}
		if (expectedInstallers.Count != 0) throw new InvalidDataException("Development installers are incomplete.");
		foreach (var asset in build.Installers.Concat(manifest.Artifacts.Select(artifact => new DevelopmentPackageAsset(artifact.FileName, artifact.Sha256, artifact.SizeBytes)))) {
			var path = Path.Combine(directory, "assets", asset.FileName);
			TrustedReleaseCatalog.EnsureRegularPath(path);
			await using var stream = File.OpenRead(path);
			await ReleaseVerifier.VerifyArtifactAsync(stream, asset.Sha256, asset.SizeBytes, cancellationToken);
			assets.Add(asset);
		}
		return new(build, manifest, assets);
	}
}