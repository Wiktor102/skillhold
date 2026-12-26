using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Skillhold.Contracts;

namespace Skillhold.ReleaseTrust;

public static partial class ReleaseVerifier {
	public static string KeyId(string publicKeyPem) {
		using var rsa = RSA.Create();
		rsa.ImportFromPem(publicKeyPem);
		if (rsa.KeySize < 3072)
			throw new InvalidDataException("Release keys must be at least 3072 bits.");
		return Convert.ToHexStringLower(SHA256.HashData(rsa.ExportSubjectPublicKeyInfo()));
	}

	public const int MaximumManifestBytes = 64 * 1024;
	public const long MaximumArtifactBytes = 1024L * 1024 * 1024;
	public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web) {
		UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
	};

	public static ReleaseManifest Verify(
		ReadOnlySpan<byte> manifestBytes,
		string signatureBase64,
		string publicKeyPem,
		bool allowDevelopment = false) {
		if (manifestBytes.Length is 0 or > MaximumManifestBytes || string.IsNullOrWhiteSpace(publicKeyPem))
			throw new InvalidDataException("A bounded manifest and pinned release public key are required.");
		using var rsa = RSA.Create();
		try {
			rsa.ImportFromPem(publicKeyPem);
			if (rsa.KeySize < 3072 || !rsa.VerifyData(manifestBytes,
					Convert.FromBase64String(signatureBase64), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
				throw new InvalidDataException("Release signature verification failed.");
		} catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException) {
			throw new InvalidDataException("Release signature or pinned public key is invalid.", exception);
		}

		ReleaseManifest manifest;
		try {
			RejectDuplicateProperties(manifestBytes);
			manifest = JsonSerializer.Deserialize<ReleaseManifest>(manifestBytes, JsonOptions)
				?? throw new InvalidDataException("Release manifest is empty.");
		} catch (JsonException exception) {
			throw new InvalidDataException("Release manifest JSON is invalid.", exception);
		}
		Validate(manifest, allowDevelopment);
		return manifest;
	}

	public static void Validate(ReleaseManifest manifest, bool allowDevelopment = false) {
		ArgumentNullException.ThrowIfNull(manifest);
		if (manifest.SchemaVersion != 1 || manifest.Version is null || !VersionPattern().IsMatch(manifest.Version) ||
			manifest.PublishedAt == default || manifest.Protocol is null ||
			manifest.Protocol.Minimum < 1 || manifest.Protocol.Maximum < manifest.Protocol.Minimum ||
			manifest.Trust != "production" && !(allowDevelopment && manifest.Trust == "development") ||
			manifest.Trust == "production" && manifest.Version.Contains("-dev.", StringComparison.Ordinal))
			throw new InvalidDataException("Release metadata or trust mode is unsupported.");
		_ = ReleaseVersion.Compare(manifest.Version, manifest.Version);
		if (manifest.Trust == "production") _ = WindowsPackageVersion.ToNumeric(manifest.Version);
		if (manifest.Artifacts is null || manifest.Artifacts.Count is 0 or > 8)
			throw new InvalidDataException("Release artifact list is invalid.");
		var identities = new HashSet<string>(StringComparer.Ordinal);
		var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var artifact in manifest.Artifacts) {
			if (artifact is null || artifact.Component is not ("client" or "server") ||
				artifact.Platform is not ("linux" or "windows") || artifact.Architecture != "x64" ||
				artifact.Component == "server" && artifact.Platform != "linux" ||
				!IsSafeFileName(artifact.FileName) ||
				!artifact.FileName.EndsWith(artifact.Platform == "linux" ? ".tar.gz" : ".msix", StringComparison.Ordinal) ||
				!IsSha256(artifact.Sha256) ||
				artifact.SizeBytes is <= 0 or > MaximumArtifactBytes ||
				!identities.Add($"{artifact.Component}/{artifact.Platform}/{artifact.Architecture}") || !files.Add(artifact.FileName))
				throw new InvalidDataException("Release contains an unsafe, duplicate or unsupported artifact.");
		}
	}

	public static ReleaseArtifact SelectArtifact(ReleaseManifest manifest, string component, string platform,
		string architecture, int protocolVersion, bool allowDevelopment = false) {
		Validate(manifest, allowDevelopment);
		if (protocolVersion < manifest.Protocol.Minimum || protocolVersion > manifest.Protocol.Maximum)
			throw new InvalidDataException("Release protocol is incompatible with this installation.");
		return manifest.Artifacts.SingleOrDefault(a => a.Component == component && a.Platform == platform && a.Architecture == architecture)
			?? throw new InvalidDataException("No release artifact supports this component, OS and architecture.");
	}

	public static async Task VerifyArtifactAsync(string path, ReleaseArtifact artifact, CancellationToken cancellationToken = default) {
		await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
		await VerifyArtifactAsync(file, artifact.Sha256, artifact.SizeBytes, cancellationToken);
	}

	public static async Task VerifyArtifactAsync(Stream file, string sha256, long sizeBytes, CancellationToken cancellationToken = default) {
		if (file.Length != sizeBytes)
			throw new InvalidDataException("Release artifact size does not match the signed manifest.");
		var hash = await SHA256.HashDataAsync(file, cancellationToken);
		if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(sha256)))
			throw new InvalidDataException("Release artifact hash does not match the signed manifest.");
	}

	public static bool IsSafeFileName([NotNullWhen(true)] string? value) => value is not null && FilePattern().IsMatch(value) && !value.Contains("..", StringComparison.Ordinal);
	public static bool IsSha256(string? value) => value is not null && HashPattern().IsMatch(value);

	internal static void RejectDuplicateProperties(ReadOnlySpan<byte> bytes) {
		var reader = new Utf8JsonReader(bytes);
		var objects = new Stack<HashSet<string>>();
		while (reader.Read()) {
			if (reader.TokenType == JsonTokenType.StartObject) objects.Push(new(StringComparer.OrdinalIgnoreCase));
			else if (reader.TokenType == JsonTokenType.EndObject) objects.Pop();
			else if (reader.TokenType == JsonTokenType.PropertyName && !objects.Peek().Add(reader.GetString()!))
				throw new InvalidDataException("Release manifest contains duplicate properties.");
		}
	}

	[GeneratedRegex(@"^[0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9.-]+)?$", RegexOptions.CultureInvariant)]
	private static partial Regex VersionPattern();
	[GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9._-]{0,180}$", RegexOptions.CultureInvariant)]
	private static partial Regex FilePattern();
	[GeneratedRegex(@"^[a-f0-9]{64}$", RegexOptions.CultureInvariant)]
	private static partial Regex HashPattern();
}