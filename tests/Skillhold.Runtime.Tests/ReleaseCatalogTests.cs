using System.Security.Cryptography;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.ReleaseTrust;

namespace Skillhold.Runtime.Tests;

public sealed class ReleaseCatalogTests
{
    [Theory]
    [InlineData("1.9.0", "1.10.0", true)]
    [InlineData("1.0.0-rc.2", "1.0.0-rc.10", true)]
    [InlineData("1.0.0-rc.10", "1.0.0", true)]
    [InlineData("1.0.0", "1.0.0-rc.1", false)]
    [InlineData("2.0.0", "1.9.0", false)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("1.0.0--1", "1.0.0-1", false)]
    [InlineData("1.0.0-1", "1.0.0--1", true)]
    [InlineData("1.0.0--1", "1.0.0--2", true)]
    [InlineData("1.0.0--2", "1.0.0--1", false)]
    [InlineData("1.0.0-rc-2", "1.0.0-rc-10", false)]
    [InlineData("1.0.0-rc-10", "1.0.0-rc-2", true)]
    [InlineData("1.0.0-999999999999999999999999999999", "1.0.0-1000000000000000000000000000000", true)]
    [InlineData("1.0.0-1000000000000000000000000000000", "1.0.0-999999999999999999999999999999", false)]
    [InlineData("1.0.0-1000000000000000000000000000000", "1.0.0--1", true)]
    [InlineData("1.0.0--1", "1.0.0-1000000000000000000000000000000", false)]
    public void UpgradePolicyUsesSemanticOrdering(string current, string target, bool expected) =>
        Assert.Equal(expected, ReleaseVersion.IsUpgrade(current, target));

    [Theory]
    [InlineData("http://releases.example.invalid")]
    [InlineData("https://user:secret@releases.example.invalid")]
    [InlineData("https://releases.example.invalid/?key=secret")]
    [InlineData("https://releases.example.invalid/#fragment")]
    [InlineData("https://releases.example.invalid/catalog/../other")]
    [InlineData("https://releases.example.invalid/catalog/%2e%2e/other")]
    [InlineData("https://releases.example.invalid/catalog/%2fother")]
    public void OriginRejectsUnsafeLocations(string origin) =>
        Assert.Throws<InvalidDataException>(() => ReleaseTrustPolicy.EnsureOrigin(origin));

    [Fact]
    public void CatalogRejectsUnsignedChangedAndWrongDirectoryReleases()
    {
        var root = Path.Combine(Path.GetTempPath(), "skillhold-catalog-" + Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "0.7.0");
        Directory.CreateDirectory(directory);
        using var signer = RSA.Create(3072);
        var key = signer.ExportSubjectPublicKeyInfoPem();
        var manifest = new ReleaseManifest(1, "0.7.0", DateTimeOffset.UtcNow, new(1, 1),
            [new("client", "linux", "x64", "client.tar.gz", new string('a', 64), 10)], "production");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ReleaseVerifier.JsonOptions);
        var signature = Convert.ToBase64String(signer.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "release.json"), bytes);
            Assert.Throws<FileNotFoundException>(() => TrustedReleaseCatalog.Load(root, key, "https://releases.example.invalid"));
            File.WriteAllText(Path.Combine(directory, "release.sig"), signature);
            var release = Assert.Single(TrustedReleaseCatalog.Load(root, key, "https://releases.example.invalid"));
            Assert.Equal(ReleaseVerifier.KeyId(key), release.TrustKeyId);
            Assert.Equal("https://releases.example.invalid/", release.ReleaseOrigin);
            File.AppendAllText(Path.Combine(directory, "release.json"), " ");
            Assert.Throws<InvalidDataException>(() => TrustedReleaseCatalog.Load(root, key, release.ReleaseOrigin));
            File.WriteAllBytes(Path.Combine(directory, "release.json"), bytes);
            Directory.Move(directory, Path.Combine(root, "0.8.0"));
            Assert.Throws<InvalidDataException>(() => TrustedReleaseCatalog.Load(root, key, release.ReleaseOrigin));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void CatalogRejectsEscapingLinkedVersionDirectory()
    {
        if (OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "skillhold-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        using var key = RSA.Create(3072);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(root, "0.7.0"), Path.GetTempPath());
            Assert.Throws<InvalidDataException>(() => TrustedReleaseCatalog.Load(root,
                key.ExportSubjectPublicKeyInfoPem(), "https://releases.example.invalid"));
        }
        finally { Directory.Delete(root, true); }
    }
}
