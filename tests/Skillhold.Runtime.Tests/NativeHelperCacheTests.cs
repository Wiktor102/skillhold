using System.Security.Cryptography;
using System.Text.Json;
using Skillhold.ReleaseTrust;
using Skillhold.Updater;

namespace Skillhold.Runtime.Tests;

public sealed class NativeHelperCacheTests {
	[Fact]
	public void PartialAndMissingFilesRepairWithoutChangingUnrelatedState() {
		using var fixture = new Fixture();
		var cache = fixture.Prepare();
		var helper = Path.Combine(cache, "Skillhold.Updater.exe");
		var key = Path.Combine(cache, "release-public-key.pem");
		File.WriteAllText(helper, "interrupted helper copy");
		File.WriteAllText(key, "interrupted initial key copy");
		File.Delete(Path.Combine(cache, "runtime", "runtime.dll"));
		File.WriteAllText(Path.Combine(cache, "Skillhold.Updater.exe.crash.tmp"), "interrupted temporary copy");
		var pending = Path.Combine(fixture.Data, "pending.bin");
		File.WriteAllBytes(pending, [0, 255, 123, 45]);
		Assert.Equal(cache, fixture.Prepare());
		Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.Binary, "updater", "Skillhold.Updater.exe")), File.ReadAllBytes(helper));
		Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.Binary, "release-public-key.pem")), File.ReadAllBytes(key));
		Assert.Equal("runtime bytes", File.ReadAllText(Path.Combine(cache, "runtime", "runtime.dll")));
		Assert.Equal(new byte[] { 0, 255, 123, 45 }, File.ReadAllBytes(pending));
		Assert.Equal("interrupted temporary copy", File.ReadAllText(Path.Combine(cache, "Skillhold.Updater.exe.crash.tmp")));
		File.Delete(helper);
		fixture.Prepare();
		Assert.True(File.Exists(helper));
	}

	[Fact]
	public void ValidCacheIsReusedWithoutRewritingFiles() {
		using var fixture = new Fixture();
		var cache = fixture.Prepare();
		var files = Directory.GetFiles(cache, "*", SearchOption.AllDirectories);
		var timestamp = new DateTime(2020, 1, 2, 3, 4, 6, DateTimeKind.Utc);
		foreach (var file in files) File.SetLastWriteTimeUtc(file, timestamp);
		fixture.Prepare();
		Assert.All(files, file => Assert.Equal(timestamp, File.GetLastWriteTimeUtc(file)));
		Assert.Equal(files.Order(), Directory.GetFiles(cache, "*", SearchOption.AllDirectories).Order());
	}

	[Fact]
	public void CacheLinksAreRejectedWithoutModifyingTheirTargets() {
		if (OperatingSystem.IsWindows()) return; // Creating links requires an independently enabled Windows privilege.
		using var fixture = new Fixture();
		var cache = fixture.Prepare();
		var helper = Path.Combine(cache, "Skillhold.Updater.exe");
		var outside = Path.Combine(fixture.Root, "private.bin");
		File.WriteAllText(outside, "private state");
		File.Delete(helper);
		File.CreateSymbolicLink(helper, outside);
		Assert.Throws<InvalidDataException>(() => fixture.Prepare());
		Assert.Equal("private state", File.ReadAllText(outside));
		File.Delete(helper);
		File.CreateSymbolicLink(helper, Path.Combine(fixture.Root, "absent.bin"));
		Assert.Throws<InvalidDataException>(() => fixture.Prepare());
		Assert.False(File.Exists(Path.Combine(fixture.Root, "absent.bin")));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void PackagesDisablingUpdatesRejectRetainedTrustWithoutChangingIt(bool development) {
		using var fixture = new Fixture();
		var cache = fixture.Prepare();
		var installation = new UpdateInstallation(fixture.Binary, fixture.Config, fixture.Data, Path.Combine(fixture.Data, "state"),
			"https://releases.example.invalid", Path.Combine(cache, "release-public-key.pem"), Path.Combine(cache, "Skillhold.Updater.exe"),
			"0.8.0", "msix", PackageName: "Skillhold", PackagePublisher: "CN=Synthetic Production");
		var config = Path.Combine(fixture.Config, "update-config.json");
		UpdateFiles.Write(config, installation);
		var original = File.ReadAllBytes(config);
		fixture.Metadata(development, null);
		var error = Assert.Throws<InvalidDataException>(() => NativePackageInstallation.RegisterCore(fixture.Binary, fixture.Config, fixture.Data, "0.8.0"));
		Assert.Contains("separate configuration/data roots", error.Message);
		Assert.Equal(original, File.ReadAllBytes(config));
	}

	[Fact]
	public void ExistingRegistrationRepairsMissingHelperAndDeploymentFromInstalledPackage() {
		using var fixture = new Fixture();
		fixture.Metadata(false, "https://releases.example.invalid");
		NativePackageInstallation.RegisterCore(fixture.Binary, fixture.Config, fixture.Data, "0.8.0");
		var original = UpdateInstallation.Load(fixture.Config)!;
		var pinnedKey = File.ReadAllBytes(original.PublicKeyPath);
		File.Delete(original.HelperPath);
		File.Delete(Path.Combine(Path.GetDirectoryName(original.HelperPath)!, "MsixDeployment.ps1"));
		NativePackageInstallation.RegisterCore(fixture.Binary, fixture.Config, fixture.Data, "0.8.0");
		var repaired = UpdateInstallation.Load(fixture.Config)!;
		Assert.Equal(original, repaired);
		Assert.Equal(pinnedKey, File.ReadAllBytes(repaired.PublicKeyPath));
		Assert.Equal("trusted helper bytes", File.ReadAllText(repaired.HelperPath));
		Assert.Equal("trusted fixed deployment operation", File.ReadAllText(Path.Combine(Path.GetDirectoryName(repaired.HelperPath)!, "MsixDeployment.ps1")));
	}

	[Fact]
	public void ChangedInstalledKeyRejectsBeforeRepairingCacheOrReplacingConfiguration() {
		using var fixture = new Fixture();
		fixture.Metadata(false, "https://releases.example.invalid");
		NativePackageInstallation.RegisterCore(fixture.Binary, fixture.Config, fixture.Data, "0.8.0");
		var original = UpdateInstallation.Load(fixture.Config)!;
		var config = Path.Combine(fixture.Config, "update-config.json");
		var configuration = File.ReadAllBytes(config);
		File.WriteAllText(original.HelperPath, "partial existing helper");
		using var replacement = RSA.Create(3072);
		File.WriteAllText(Path.Combine(fixture.Binary, "release-public-key.pem"), replacement.ExportSubjectPublicKeyInfoPem());
		var error = Assert.Throws<InvalidDataException>(() => NativePackageInstallation.RegisterCore(fixture.Binary, fixture.Config, fixture.Data, "0.8.0"));
		Assert.Contains("pinned update trust", error.Message);
		Assert.Equal("partial existing helper", File.ReadAllText(original.HelperPath));
		Assert.Equal(configuration, File.ReadAllBytes(config));
	}

	[Fact]
	public void DevelopmentWithoutExistingTrustDoesNotCreateUpdateConfiguration() {
		using var fixture = new Fixture();
		fixture.Metadata(true, "https://releases.example.invalid");
		NativePackageInstallation.RegisterCore(fixture.Binary, fixture.Config, fixture.Data, "0.8.0-dev.synthetic");
		Assert.False(File.Exists(Path.Combine(fixture.Config, "update-config.json")));
		Assert.False(Directory.Exists(Path.Combine(fixture.Data, "native-updater")));
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	[InlineData(false, true)]
	public async Task UpdateCapabilitiesRequireTheActivePackageAuthority(bool development, bool hasOrigin) {
		using var fixture = new Fixture();
		const string origin = "https://releases.example.invalid";
		fixture.Metadata(false, origin);
		NativePackageInstallation.RegisterCore(fixture.Binary, fixture.Config, fixture.Data, "0.8.0");
		var original = File.ReadAllBytes(Path.Combine(fixture.Config, "update-config.json"));
		fixture.Metadata(development, hasOrigin ? origin : null);
		var paths = Skillhold.Agent.BackgroundServicePaths.Resolve(fixture.Config, fixture.Data);
		using var api = new Skillhold.Agent.BackgroundServiceApiClient(new Uri("https://server.example.invalid"), handler: new RejectNetwork());
		var updates = new Skillhold.Agent.AgentUpdates(paths, api, fixture.Binary);
		Assert.Equal(hasOrigin && !development, updates.Heartbeat.Capabilities.Contains("remote-updates-v1"));
		Assert.Equal(hasOrigin && !development, updates.Heartbeat.Capabilities.Contains("native-msix-updates-v1"));
		if (!hasOrigin || development) {
			updates.RecoverPending();
			await updates.PollAsync(default);
			Assert.False(updates.ShouldStop);
		}
		Assert.Equal(original, File.ReadAllBytes(Path.Combine(fixture.Config, "update-config.json")));
	}

	private sealed class RejectNetwork : HttpMessageHandler {
		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
			throw new InvalidOperationException("An update-disabled package must not request or claim remote jobs.");
	}

	private sealed class Fixture : IDisposable {
		public string Root { get; } = Path.Combine(Path.GetTempPath(), "skillhold-native-cache-" + Guid.NewGuid().ToString("N"));
		public string Binary => Path.Combine(Root, "package");
		public string Data => Path.Combine(Root, "data");
		public string Config => Path.Combine(Root, "config");
		public Fixture() {
			Directory.CreateDirectory(Path.Combine(Binary, "updater", "runtime"));
			Directory.CreateDirectory(Config);
			Directory.CreateDirectory(Data);
			File.WriteAllText(Path.Combine(Binary, "updater", "Skillhold.Updater.exe"), "trusted helper bytes");
			File.WriteAllText(Path.Combine(Binary, "updater", "MsixDeployment.ps1"), "trusted fixed deployment operation");
			File.WriteAllText(Path.Combine(Binary, "updater", "runtime", "runtime.dll"), "runtime bytes");
			using var rsa = RSA.Create(3072);
			File.WriteAllText(Path.Combine(Binary, "release-public-key.pem"), rsa.ExportSubjectPublicKeyInfoPem());
		}
		public string Prepare() => NativePackageInstallation.PrepareHelperCache(Binary, Data);
		public void Metadata(bool development, string? origin) => File.WriteAllText(Path.Combine(Binary, "native-package.json"), JsonSerializer.Serialize(new {
			schemaVersion = 1,
			packageName = development ? "Skillhold.Development" : "Skillhold",
			publisher = "CN=Synthetic Production",
			releaseOrigin = origin,
			development
		}, ReleaseVerifier.JsonOptions));
		public void Dispose() => Directory.Delete(Root, recursive: true);
	}
}