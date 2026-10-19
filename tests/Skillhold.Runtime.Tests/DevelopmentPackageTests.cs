using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;
using Skillhold.Server;
using Skillhold.Server.Development;

namespace Skillhold.Runtime.Tests;

public sealed class DevelopmentPackageTests {
	[Fact]
	public async Task NativeWindowsDownloadsUseTheSignedMsixWithoutRequiringALegacyScript() {
		using var fixture = new PackageFixture(nativeWindows: true);
		var status = await fixture.Service.GetStatusAsync(default);
		var platform = Assert.Single(status.Platforms);
		Assert.Equal("windows", platform.Platform);
		Assert.Equal(fixture.ArtifactName, platform.InstallerFileName);
		Assert.Equal(fixture.ArtifactName, platform.ArtifactFileName);
		await using var download = await fixture.Service.OpenDownloadAsync(fixture.ArtifactName, default);
		Assert.NotNull(download);
		Assert.Equal(fixture.ArtifactBytes, await ReadAsync(download));
		Assert.Null(await fixture.Service.OpenDownloadAsync("install.ps1", default));
	}
	[Fact]
	public async Task ValidatedDownloadsAreBoundedAndDirtyEditsRemainStale() {
		using var fixture = new PackageFixture();
		var status = await fixture.Service.GetStatusAsync(default);
		Assert.False(status.Stale);
		Assert.Single(status.Platforms);
		await using var download = await fixture.Service.OpenDownloadAsync(fixture.ArtifactName, default);
		Assert.NotNull(download);
		Assert.Equal(fixture.ArtifactBytes, await ReadAsync(download));
		Assert.Null(await fixture.Service.OpenDownloadAsync("../trust/release-private-key.pem", default));
		Assert.Null(await fixture.Service.OpenDownloadAsync("release-private-key.pem", default));
		foreach (var fingerprint in new[] { new string('c', 64), new string('d', 64) }) {
			fixture.SetCurrent(fingerprint);
			var stale = await fixture.Service.GetStatusAsync(default);
			Assert.True(stale.Stale);
			Assert.Equal(new string('a', 64), stale.InputFingerprint);
			Assert.Single(stale.Platforms);
		}
	}

	[Fact]
	public async Task CachedVerificationStillChecksDownloadedBytes() {
		using var fixture = new PackageFixture();
		Assert.Single((await fixture.Service.GetStatusAsync(default)).Platforms);
		var path = Path.Combine(fixture.Assets, fixture.ArtifactName);
		var timestamp = File.GetLastWriteTimeUtc(path);
		File.WriteAllBytes(path, [255, 128, 1, 0]);
		File.SetLastWriteTimeUtc(path, timestamp);
		Assert.Null(await fixture.Service.OpenDownloadAsync(fixture.ArtifactName, default));
	}

	[Fact]
	public async Task CommittingTheSameInputsDoesNotRelabelOldDirtyDownloads() {
		using var fixture = new PackageFixture();
		File.WriteAllText(fixture.CurrentPath, JsonSerializer.Serialize(new {
			version = "0.7.0-dev.other",
			sourceCommit = new string('e', 40),
			dirty = false,
			inputFingerprint = new string('a', 64)
		}));
		var status = await fixture.Service.GetStatusAsync(default);
		Assert.True(status.Stale);
		Assert.Equal("0.7.0-dev.fixture", status.Version);
		Assert.Equal(new string('b', 40), status.SourceCommit);
		Assert.True(status.Dirty);
	}

	[Theory]
	[InlineData("artifact")]
	[InlineData("signature")]
	[InlineData("installer")]
	[InlineData("catalog-secret")]
	public async Task CorruptOrUnsafeCatalogOffersNoDownloads(string corruption) {
		using var fixture = new PackageFixture();
		switch (corruption) {
			case "artifact": File.WriteAllBytes(Path.Combine(fixture.Assets, fixture.ArtifactName), [0]); break;
			case "installer": File.WriteAllText(Path.Combine(fixture.Assets, "install.sh"), "corrupt"); break;
			case "signature": File.WriteAllText(Path.Combine(fixture.Assets, "release.sig"), "not-a-signature"); break;
			case "catalog-secret": fixture.AddSecretToCatalog(); break;
		}
		Assert.Empty((await fixture.Service.GetStatusAsync(default)).Platforms);
		Assert.Null(await fixture.Service.OpenDownloadAsync(fixture.ArtifactName, default));
		await Assert.ThrowsAsync<InvalidDataException>(() => DevelopmentPackageVerifier.VerifyAsync(fixture.PackageRoot, fixture.KeyPath));
	}

	[UnixFact]
	public async Task LinkedCatalogArtifactOffersNoDownloads() {
		using var fixture = new PackageFixture();
		var path = Path.Combine(fixture.Assets, fixture.ArtifactName);
		File.Delete(path);
		var foreign = Path.Combine(fixture.Root, "foreign");
		File.WriteAllBytes(foreign, fixture.ArtifactBytes);
		File.CreateSymbolicLink(path, foreign);
		Assert.Empty((await fixture.Service.GetStatusAsync(default)).Platforms);
		Assert.Null(await fixture.Service.OpenDownloadAsync(fixture.ArtifactName, default));
		await Assert.ThrowsAsync<InvalidDataException>(() => DevelopmentPackageVerifier.VerifyAsync(fixture.PackageRoot, fixture.KeyPath));
	}

	[Fact]
	public async Task RuntimeEnvironmentControlsBootstrapAndDownloadRoutes() {
		using var fixture = new PackageFixture();
		foreach (var environment in new[] { Environments.Development, Environments.Production }) {
			await using var factory = new ServerTestFactory(new Dictionary<string, string?> {
				["Authority:DatabasePath"] = Path.Combine(fixture.Root, environment + ".db"),
				["Authority:AllowInsecureCookies"] = "false",
				["Library:StoreRoot"] = Path.Combine(fixture.Root, environment, "store"),
				["Library:CanonicalRoot"] = Path.Combine(fixture.Root, environment, "canonical"),
				["DevelopmentPackages:Root"] = fixture.PackageRoot,
				["DevelopmentPackages:PublicKeyPath"] = fixture.KeyPath,
				["DevelopmentPackages:CurrentBuildPath"] = fixture.CurrentPath,
			}, environment);
			using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
			var bootstrap = await client.GetFromJsonAsync<BootstrapResponse>("/api/bootstrap");
			Assert.Equal(environment == Environments.Development, bootstrap!.IsDevelopment);
			using var asset = await client.GetAsync("/api/development/downloads/" + fixture.ArtifactName);
			Assert.Equal(environment == Environments.Development ? HttpStatusCode.OK : HttpStatusCode.NotFound, asset.StatusCode);
			using var catalog = await client.GetAsync("/api/development/packages");
			Assert.Equal(environment == Environments.Development ? HttpStatusCode.Unauthorized : HttpStatusCode.NotFound, catalog.StatusCode);
			using var unsafePath = await client.GetAsync("/api/development/downloads/release-private-key.pem");
			Assert.Equal(HttpStatusCode.NotFound, unsafePath.StatusCode);
		}
	}

	[Fact]
	public void ProductionCannotUseDevelopmentVersionsEvenWithProductionTrust() {
		var manifest = new ReleaseManifest(1, "0.7.0-dev.fixture", DateTimeOffset.UtcNow, new(1, 1),
			[new("client", "linux", "x64", "fixture.tar.gz", new string('a', 64), 1)], "production");
		Assert.Throws<InvalidDataException>(() => ReleaseVerifier.Validate(manifest));
	}

	private static async Task<byte[]> ReadAsync(Stream stream) {
		using var memory = new MemoryStream();
		await stream.CopyToAsync(memory);
		return memory.ToArray();
	}

	private sealed class PackageFixture : IDisposable {
		public string Root { get; } = Path.Combine(Path.GetTempPath(), "skillhold-dev-download-" + Guid.NewGuid());
		public string PackageRoot => Path.Combine(Root, "packages");
		public string Assets => Path.Combine(PackageRoot, "assets");
		public string KeyPath => Path.Combine(Root, "public.pem");
		public string CurrentPath => Path.Combine(Root, "current.json");
		public string ArtifactName { get; } = "skillhold-client-0.7.0-dev.fixture-linux-x64.tar.gz";
		public byte[] ArtifactBytes { get; } = [0, 1, 128, 255];
		public DevelopmentPackageCatalog Service { get; }
		private readonly List<object> installers = [];

		public PackageFixture(bool nativeWindows = false) {
			if (nativeWindows) ArtifactName = "skillhold-client-synthetic-windows-x64.msix";
			Directory.CreateDirectory(Assets);
			using var key = RSA.Create(3072);
			File.WriteAllText(KeyPath, key.ExportSubjectPublicKeyInfoPem());
			File.WriteAllText(Path.Combine(Assets, "release-public-key.pem"), key.ExportSubjectPublicKeyInfoPem());
			File.WriteAllBytes(Path.Combine(Assets, ArtifactName), ArtifactBytes);
			File.WriteAllText(Path.Combine(Assets, "install.sh"), "#!/bin/sh\nexit 0\n");
			var manifest = new ReleaseManifest(1, "0.7.0-dev.fixture", DateTimeOffset.UtcNow, new(1, 1),
				[new("client", nativeWindows ? "windows" : "linux", "x64", ArtifactName, Hash(ArtifactBytes), ArtifactBytes.Length)], "development");
			var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ReleaseVerifier.JsonOptions);
			File.WriteAllBytes(Path.Combine(Assets, "release.json"), bytes);
			File.WriteAllText(Path.Combine(Assets, "release.sig"), Convert.ToBase64String(key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)));
			if (!nativeWindows) foreach (var path in new[] { Path.Combine(Assets, "install.sh") }) installers.Add(new { fileName = Path.GetFileName(path), sha256 = Hash(File.ReadAllBytes(path)), sizeBytes = new FileInfo(path).Length });
			WriteCatalog();
			SetCurrent(new string('a', 64));
			Service = new(new() { Root = PackageRoot, PublicKeyPath = KeyPath, CurrentBuildPath = CurrentPath }, new FixtureEnvironment(Root));
		}
		public void SetCurrent(string fingerprint) => File.WriteAllText(CurrentPath, JsonSerializer.Serialize(new { version = "0.7.0-dev.fixture", sourceCommit = new string('b', 40), dirty = true, inputFingerprint = fingerprint }));
		public void AddSecretToCatalog() {
			var bytes = "synthetic secret sentinel"u8.ToArray();
			File.WriteAllBytes(Path.Combine(Assets, "release-private-key.pem"), bytes);
			installers.Add(new { fileName = "release-private-key.pem", sha256 = Hash(bytes), sizeBytes = bytes.Length });
			WriteCatalog();
		}
		private void WriteCatalog() => File.WriteAllText(Path.Combine(PackageRoot, "catalog.json"), JsonSerializer.Serialize(new {
			schemaVersion = 2,
			sourceCommit = new string('b', 40),
			dirty = true,
			inputFingerprint = new string('a', 64),
			installers
		}));
		private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
		public void Dispose() {
			Service.Dispose(); Directory.Delete(Root, true);
		}
	}
	private sealed class FixtureEnvironment(string root) : IHostEnvironment {
		public string EnvironmentName { get; set; } = Environments.Development;
		public string ApplicationName { get; set; } = "Synthetic";
		public string ContentRootPath { get; set; } = root;
		public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
	}
}