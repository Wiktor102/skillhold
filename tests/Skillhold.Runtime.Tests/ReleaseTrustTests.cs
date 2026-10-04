using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.ReleaseTrust;

namespace Skillhold.Runtime.Tests;

public sealed class ReleaseTrustTests
{
    [Fact]
    public void SignatureBindsEveryManifestByteAndTrustedKey()
    {
        using var signer = RSA.Create(3072);
        using var stranger = RSA.Create(3072);
        var bytes = Serialize(Manifest());
        var signature = Sign(signer, bytes);
        var result = ReleaseVerifier.Verify(bytes, signature, signer.ExportSubjectPublicKeyInfoPem());
        Assert.Equal(ProductVersion.Value, result.Version);
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Verify(bytes, signature, stranger.ExportSubjectPublicKeyInfoPem()));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Verify([.. bytes, (byte)' '], signature, signer.ExportSubjectPublicKeyInfoPem()));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Verify(bytes, signature, ""));
        var missingTrust = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(
            ",\"trust\":\"production\"", "", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Verify(missingTrust, Sign(signer, missingTrust), signer.ExportSubjectPublicKeyInfoPem()));
    }

    [Fact]
    public void DevelopmentTrustRequiresExplicitOptInEvenWithCorrectSignature()
    {
        using var signer = RSA.Create(3072);
        var bytes = Serialize(Manifest() with { Trust = "development" });
        var signature = Sign(signer, bytes);
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Verify(bytes, signature, signer.ExportSubjectPublicKeyInfoPem()));
        Assert.Equal("development", ReleaseVerifier.Verify(bytes, signature, signer.ExportSubjectPublicKeyInfoPem(), true).Trust);
        var development = Manifest() with { Trust = "development" };
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.SelectArtifact(development, "client", "linux", "x64", 1));
        Assert.Equal(Artifact(), ReleaseVerifier.SelectArtifact(development, "client", "linux", "x64", 1, allowDevelopment: true));
    }

    [Fact]
    public void AmbiguousSignedJsonAndUnsafeArtifactNamesAreRejected()
    {
        using var signer = RSA.Create(3072);
        var bytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Serialize(Manifest())).Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Verify(bytes, Sign(signer, bytes), signer.ExportSubjectPublicKeyInfoPem()));
        foreach (var path in new[] { "../client.tar.gz", "https://fixture.invalid/client.tar.gz", "client%2f.tar.gz", "client.zip", "client..tar.gz" })
            Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Validate(Manifest() with { Artifacts = [Artifact() with { FileName = path }] }));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Validate(Manifest() with { Artifacts = [Artifact(), Artifact()] }));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.SelectArtifact(Manifest(), "client", "linux", "arm64", 1));
        Assert.Throws<InvalidDataException>(() => ReleaseVerifier.SelectArtifact(Manifest(), "client", "linux", "x64", 2));
    }

    [Fact]
    public async Task ArtifactVerificationRejectsTruncationAndSameLengthTampering()
    {
        var path = Path.Combine(Path.GetTempPath(), $"skillhold-release-test-{Guid.NewGuid():N}");
        try
        {
            byte[] content = [1, 2, 3];
            var artifact = Artifact() with { SizeBytes = content.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)) };
            await File.WriteAllBytesAsync(path, content);
            await ReleaseVerifier.VerifyArtifactAsync(path, artifact);
            await File.WriteAllBytesAsync(path, [1, 2]);
            await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseVerifier.VerifyArtifactAsync(path, artifact));
            await File.WriteAllBytesAsync(path, [1, 2, 4]);
            await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseVerifier.VerifyArtifactAsync(path, artifact));
        }
        finally { File.Delete(path); }
    }

    private static ReleaseArtifact Artifact() => new("client", "linux", "x64", "skillhold-client-linux-x64.tar.gz", new string('a', 64), 100);
    private static ReleaseManifest Manifest() => new(1, ProductVersion.Value, DateTimeOffset.Parse("2026-10-04T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture), new(1, 1), [Artifact()], "production");
    private static byte[] Serialize(ReleaseManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, ReleaseVerifier.JsonOptions);
    private static string Sign(RSA rsa, byte[] bytes) => Convert.ToBase64String(rsa.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
}
