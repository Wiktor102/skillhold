using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.ReleaseTrust;

namespace Skillhold.Runtime.Tests;

public sealed class ReleaseCatalogTests {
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

	[Theory]
	[InlineData("https://github.com/Wiktor102/skillhold/releases/download", "0.8.0", "https://github.com/Wiktor102/skillhold/releases/download/v0.8.0/client.tar.gz")]
	[InlineData("https://github.com/Wiktor102/skillhold/releases/download/", "0.8.0-rc.2", "https://github.com/Wiktor102/skillhold/releases/download/v0.8.0-rc.2/client.tar.gz")]
	[InlineData("https://releases.example.invalid/private/", "0.8.0", "https://releases.example.invalid/private/0.8.0/client.tar.gz")]
	public void ArtifactAddressesPinTheSignedVersion(string origin, string version, string expected) =>
		Assert.Equal(expected, ReleaseTrustPolicy.ArtifactAddress(origin, version, "client.tar.gz").AbsoluteUri);

	[Theory]
	[InlineData("https://github.com/Wiktor102/skillhold/releases/latest/download")]
	[InlineData("https://github.com/other/skillhold/releases/download")]
	[InlineData("https://github.com:8443/Wiktor102/skillhold/releases/download")]
	public void GitHubOriginRequiresTheVersionedSkillholdRepository(string origin) =>
		Assert.Throws<InvalidDataException>(() => ReleaseTrustPolicy.EnsureOrigin(origin));

	[Theory]
	[InlineData("1.0.0-beta.1")]
	[InlineData("1.0.0-dev.1234567")]
	[InlineData("1.0.0-rc.0")]
	[InlineData("1.0.0-rc.01")]
	[InlineData("1.0.0-rc.50000")]
	[InlineData("01.0.0")]
	public void ProductionManifestsRejectUnsupportedProductVersions(string version) =>
		Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Validate(new ReleaseManifest(1, version,
			DateTimeOffset.UtcNow, new(1, 1), [new("client", "linux", "x64", "client.tar.gz", new string('a', 64), 10)], "production")));

	[Fact]
	public void CatalogRejectsUnsignedChangedAndWrongDirectoryReleases() {
		var root = Path.Combine(Path.GetTempPath(), "skillhold-catalog-" + Guid.NewGuid().ToString("N"));
		var directory = Path.Combine(root, "0.7.0");
		Directory.CreateDirectory(directory);
		using var signer = RSA.Create(3072);
		var key = signer.ExportSubjectPublicKeyInfoPem();
		var manifest = new ReleaseManifest(1, "0.7.0", DateTimeOffset.UtcNow, new(1, 1),
			[new("client", "linux", "x64", "client.tar.gz", new string('a', 64), 10)], "production");
		var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ReleaseVerifier.JsonOptions);
		var signature = Convert.ToBase64String(signer.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
		try {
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
		} finally { Directory.Delete(root, true); }
	}

	[Fact]
	public async Task GitHubImportPreservesAnExplicitReleaseCandidate() {
		using var fixture = new ImportFixture("0.8.0-rc.2");
		await fixture.ImportAsync("0.8.0-rc.2");
		var release = Assert.Single(TrustedReleaseCatalog.Load(fixture.Root, fixture.PublicKey, ReleaseTrustPolicy.GitHubReleaseOrigin));
		Assert.Equal("0.8.0-rc.2", release.Manifest.Version);
		Assert.Equal([
			"https://github.com/Wiktor102/skillhold/releases/download/v0.8.0-rc.2/release.json",
			"https://github.com/Wiktor102/skillhold/releases/download/v0.8.0-rc.2/release.sig"
		], fixture.Addresses);
	}

	[Fact]
	public async Task GitHubImportRejectsASignedVersionDifferentFromTheRequestedVersion() {
		using var fixture = new ImportFixture("0.8.0");
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.ImportAsync("0.7.0"));
		Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
	}

	[Fact]
	public async Task GitHubImportLeavesNoPartialCatalogWhenTheSignatureDownloadFails() {
		using var fixture = new ImportFixture("0.8.0", failSignature: true);
		await Assert.ThrowsAsync<HttpRequestException>(() => fixture.ImportAsync("0.8.0"));
		Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Root));
	}

	[Fact]
	public async Task GitHubImportRefusesToReplaceAnInstalledReleaseBeforeDownloading() {
		using var fixture = new ImportFixture("0.8.0");
		await fixture.ImportAsync("0.8.0");
		var before = File.ReadAllBytes(Path.Combine(fixture.Root, "0.8.0", "release.json"));
		await Assert.ThrowsAsync<InvalidDataException>(() => fixture.ImportAsync("0.8.0"));
		Assert.Equal(2, fixture.Addresses.Count);
		Assert.Equal(before, File.ReadAllBytes(Path.Combine(fixture.Root, "0.8.0", "release.json")));
	}

	private sealed class ImportFixture : IDisposable {
		private readonly HttpClient http;
		public string Root { get; } = Path.Combine(Path.GetTempPath(), "skillhold-import-" + Guid.NewGuid().ToString("N"));
		public string PublicKey { get; }
		public List<string> Addresses { get; } = [];

		public ImportFixture(string version, bool failSignature = false) {
			using var signer = RSA.Create(3072);
			PublicKey = signer.ExportSubjectPublicKeyInfoPem();
			var manifest = new ReleaseManifest(1, version, DateTimeOffset.UtcNow, new(1, 1),
				[new("client", "linux", "x64", "client.tar.gz", new string('a', 64), 10)], "production");
			var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ReleaseVerifier.JsonOptions);
			var signature = Convert.ToBase64String(signer.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss));
			http = new HttpClient(new ImportServer(address => {
				Addresses.Add(address.AbsoluteUri);
				var isSignature = address.AbsolutePath.EndsWith("/release.sig", StringComparison.Ordinal);
				return new HttpResponseMessage(isSignature && failSignature ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK) {
					Content = isSignature ? new StringContent(signature) : new ByteArrayContent(bytes)
				};
			}));
		}

		public Task ImportAsync(string version) => TrustedReleaseCatalog.ImportGitHubAsync(http, version, PublicKey, Root, CancellationToken.None);
		public void Dispose() {
			http.Dispose();
			if (Directory.Exists(Root)) Directory.Delete(Root, true);
		}
	}

	private sealed class ImportServer(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler {
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			Task.FromResult(answer(request.RequestUri!));
	}

	[UnixFact]
	public void CatalogRejectsEscapingLinkedVersionDirectory() {
		var root = Path.Combine(Path.GetTempPath(), "skillhold-catalog-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		using var key = RSA.Create(3072);
		try {
			Directory.CreateSymbolicLink(Path.Combine(root, "0.7.0"), Path.GetTempPath());
			Assert.Throws<InvalidDataException>(() => TrustedReleaseCatalog.Load(root,
				key.ExportSubjectPublicKeyInfoPem(), "https://releases.example.invalid"));
		} finally { Directory.Delete(root, true); }
	}
}