using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;
using Skillhold.Updater;

namespace Skillhold.Runtime.Tests;

public sealed class WindowsPackageTests {
	[Theory]
	[InlineData("0.7.0-dev.abc", 1, "1.7.0.1")]
	[InlineData("0.7.0-dev.abc.dirty", 9999, "1.7.0.9999")]
	[InlineData("0.7.0-rc.1", null, "1.7.0.10001")]
	[InlineData("0.7.0-rc.49999", null, "1.7.0.59999")]
	[InlineData("0.7.0", null, "1.7.0.65535")]
	[InlineData("0.7.1-dev.next", 1, "1.7.1.1")]
	public void NumericVersionsPreserveChannelAndPatchOrdering(string product, int? sequence, string numeric) =>
		Assert.Equal(Version.Parse(numeric), WindowsPackageVersion.ToNumeric(product, sequence));

	[Theory]
	[InlineData("0.7.0-dev.abc", null)]
	[InlineData("0.7.0-dev.abc", 10000)]
	[InlineData("0.7.0-rc.1", 1)]
	[InlineData("0.7.0-rc.50000", null)]
	[InlineData("0.7.0-rc.0", null)]
	[InlineData("65535.0.0", null)]
	[InlineData("0.65536.0", null)]
	[InlineData("0.7.0-beta.1", null)]
	public void UnsupportedOrAmbiguousNumericVersionsAreRejected(string product, int? sequence) =>
		Assert.Throws<InvalidDataException>(() => WindowsPackageVersion.ToNumeric(product, sequence));

	[Fact]
	public async Task TamperedManifestNeverStopsOrDeploysAndPreservesPrivateState() {
		using var fixture = new Fixture();
		var result = await fixture.Engine.RunAsync(fixture.Command with { SignatureBase64 = Convert.ToBase64String(new byte[384]) }, default);
		Assert.Equal("failed", result.State);
		Assert.Equal(0, fixture.Platform.Deploys);
		Assert.Equal(0, fixture.Platform.Starts);
		fixture.AssertPreserved();
	}

	[Theory]
	[InlineData("publisher")]
	[InlineData("version")]
	[InlineData("schema")]
	[InlineData("origin")]
	public async Task SignedButIncompatiblePayloadNeverQuiesces(string mismatch) {
		using var fixture = new Fixture(mismatch);
		var result = await fixture.Engine.RunAsync(fixture.Command, default);
		Assert.Equal("failed", result.State);
		Assert.Equal("native-release-verification-failed", result.ErrorCode);
		Assert.Equal(0, fixture.Platform.Deploys);
		Assert.Equal(0, fixture.Platform.Starts);
		fixture.AssertPreserved();
	}

	[Fact]
	public async Task SuccessfulDeploymentRequiresNewAgentHealthAndPreservesPendingEdits() {
		using var fixture = new Fixture();
		fixture.Platform.Healthy = true;
		var result = await fixture.Engine.RunAsync(fixture.Command, default);
		Assert.Equal("healthy", result.State);
		Assert.Equal("0.8.0", result.ObservedVersion);
		Assert.Equal(1, fixture.Platform.Deploys);
		Assert.Equal(1, fixture.Platform.Starts);
		var repeated = await fixture.Engine.RunAsync(fixture.Command, default);
		Assert.Equal(result.Checkpoint, repeated.Checkpoint);
		Assert.Equal(1, fixture.Platform.Deploys);
		fixture.AssertPreserved();
	}

	[Fact]
	public async Task WindowsDeploymentRejectionRestartsRegisteredOldVersionWithoutClaimingRollback() {
		using var fixture = new Fixture();
		fixture.Platform.Reject = true;
		var result = await fixture.Engine.RunAsync(fixture.Command, default);
		Assert.Equal("failed", result.State);
		Assert.Equal("msix-repair-required", result.ErrorCode);
		Assert.Equal("0.7.0", result.ObservedVersion);
		Assert.Equal(1, fixture.Platform.Starts);
		fixture.AssertPreserved();
	}

	[Theory]
	[InlineData("inspect", "win32")]
	[InlineData("start", "win32")]
	[InlineData("inspect", "access")]
	[InlineData("start", "access")]
	[InlineData("inspect", "json")]
	public async Task RecoveryProcessFailuresPersistFailureAndReleaseStopMarker(string operation, string failure) {
		using var fixture = new Fixture();
		fixture.Platform.Reject = true;
		fixture.Platform.RecoveryFailureOperation = operation;
		fixture.Platform.RecoveryFailure = failure switch {
			"win32" => new System.ComponentModel.Win32Exception(2, "synthetic missing deployment executable"),
			"access" => new UnauthorizedAccessException("synthetic access rejection"),
			_ => new JsonException("synthetic malformed inspection result")
		};
		var result = await fixture.Engine.RunAsync(fixture.Command, default);
		Assert.Equal("failed", result.State);
		Assert.Equal("msix-repair-required", result.ErrorCode);
		var persisted = UpdateFiles.Read<UpdateJournal>(Path.Combine(fixture.Installation.StateRoot, "update-journal.json"));
		Assert.Equal(result, persisted);
		Assert.False(File.Exists(Path.Combine(fixture.Installation.StateRoot, "update-stop.json")));
		Assert.Equal(result, await fixture.Engine.RunAsync(null, default));
		fixture.AssertPreserved();
	}

	[Fact]
	public async Task FailedNewAgentHealthRetainsNewPackageAndRequestsRepair() {
		using var fixture = new Fixture();
		var result = await fixture.Engine.RunAsync(fixture.Command, default);
		Assert.Equal("failed", result.State);
		Assert.Equal("msix-repair-required", result.ErrorCode);
		Assert.Equal("0.8.0", result.ObservedVersion);
		Assert.Equal("0.8.0", fixture.Platform.Version);
		Assert.Equal(1, fixture.Platform.Deploys);
		fixture.AssertPreserved();
	}

	[Fact]
	public async Task RecoveryAfterRegistrationDoesNotDeployOrLoseTheCheckpointAgain() {
		using var fixture = new Fixture();
		await File.WriteAllBytesAsync(Path.Combine(fixture.Installation.StateRoot, "update-artifact.msix"), fixture.Package);
		fixture.Platform.Version = "0.8.0";
		fixture.Platform.Healthy = true;
		UpdateFiles.Write(Path.Combine(fixture.Installation.StateRoot, "update-journal.json"),
			new UpdateJournal(fixture.Command.Job.JobId, "0.7.0", "0.8.0", "switching", 5, fixture.Command, HealthNonce: "retained-nonce"));
		var result = await fixture.Engine.RunAsync(null, default);
		Assert.Equal("healthy", result.State);
		Assert.Equal(0, fixture.Platform.Deploys);
		Assert.Equal(7, result.Checkpoint);
		fixture.AssertPreserved();
	}

	[Fact]
	public void ExternalHelperTaskUsesOnlyTheInteractiveUserAndFixedArguments() {
		using var fixture = new Fixture();
		var task = XDocument.Parse(MsixDeployment.CreateTaskXml(fixture.Installation, "S-1-5-21-1001"));
		XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
		Assert.Equal("InteractiveToken", task.Descendants(ns + "LogonType").Single().Value);
		Assert.Equal("LeastPrivilege", task.Descendants(ns + "RunLevel").Single().Value);
		Assert.Equal("S-1-5-21-1001", task.Descendants(ns + "UserId").Single().Value);
		Assert.Equal(fixture.Installation.HelperPath, task.Descendants(ns + "Command").Single().Value);
		Assert.DoesNotContain("Password", task.ToString(), StringComparison.OrdinalIgnoreCase);
		Assert.Throws<InvalidDataException>(() => MsixDeployment.CreateTaskXml(fixture.Installation with { ConfigRoot = "bad\"path" }, "S-1-5-21-1001"));
	}

	private sealed class Fixture : IDisposable {
		private readonly string root = Path.Combine(Path.GetTempPath(), "skillhold-msix-unit-" + Guid.NewGuid().ToString("N"));
		public UpdateInstallation Installation { get; }
		public UpdateCommandResponse Command { get; }
		public byte[] Package { get; }
		public FakeDeployment Platform { get; }
		public MsixUpdateEngine Engine { get; }
		public Fixture(string? mismatch = null) {
			Directory.CreateDirectory(root);
			var config = Path.Combine(root, "config"); var state = Path.Combine(root, "state");
			Directory.CreateDirectory(config); Directory.CreateDirectory(state);
			using var signer = RSA.Create(3072);
			var key = Path.Combine(root, "public.pem"); var helper = Path.Combine(root, "Skillhold.Updater.exe");
			File.WriteAllText(key, signer.ExportSubjectPublicKeyInfoPem()); File.WriteAllText(helper, "synthetic helper");
			File.WriteAllText(Path.Combine(root, "MsixDeployment.ps1"), "synthetic bridge");
			File.WriteAllText(Path.Combine(config, "device.json"), "synthetic protected enrollment");
			File.WriteAllText(Path.Combine(state, "pending-edit"), "synthetic unsent bytes");
			Installation = new(root, config, root, state, "https://releases.example.invalid", key, helper, "0.7.0", "msix", HealthTimeoutSeconds: 1,
				PackageName: "Skillhold", PackagePublisher: "CN=Synthetic Fixture");
			using var bytes = new MemoryStream();
			using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true)) {
				void Write(string name, string value) { using var writer = new StreamWriter(archive.CreateEntry(name).Open()); writer.Write(value); }
				Write("release-public-key.pem", signer.ExportSubjectPublicKeyInfoPem());
				Write("AppxManifest.xml", $"<Package xmlns=\"http://schemas.microsoft.com/appx/manifest/foundation/windows10\"><Identity Name=\"Skillhold\" Publisher=\"CN={(mismatch == "publisher" ? "Other" : "Synthetic Fixture")}\" ProcessorArchitecture=\"x64\" Version=\"{(mismatch == "version" ? "1.9.0.65535" : "1.8.0.65535")}\"/></Package>");
				Write("version.json", JsonSerializer.Serialize(new { version = "0.8.0", protocol = 1, component = "client", clientStateSchema = mismatch == "schema" ? 2 : 1, rollbackReadableSchema = 1 }));
				Write("native-package.json", JsonSerializer.Serialize(new { schemaVersion = 1, packageName = "Skillhold", publisher = "CN=Synthetic Fixture", releaseOrigin = mismatch == "origin" ? "https://other.example.invalid" : Installation.ReleaseOrigin, development = false }));
			}
			Package = bytes.ToArray();
			var artifact = new ReleaseArtifact("client", "windows", "x64", "synthetic.msix", Convert.ToHexStringLower(SHA256.HashData(Package)), Package.Length);
			var manifest = JsonSerializer.SerializeToUtf8Bytes(new ReleaseManifest(1, "0.8.0", DateTimeOffset.UtcNow, new(1, 1), [artifact], "production"), ReleaseVerifier.JsonOptions);
			var now = DateTimeOffset.UtcNow;
			Command = new(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "synthetic-release", "0.8.0", "downloading", 0, null, null, false, now, now),
				Installation.ReleaseOrigin, Convert.ToBase64String(manifest), Convert.ToBase64String(signer.SignData(manifest, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)), ReleaseVerifier.KeyId(signer.ExportSubjectPublicKeyInfoPem()));
			Platform = new(state);
			Engine = new(Installation, Platform, (path, _, token) => File.WriteAllBytesAsync(path, Package, token));
		}
		public void AssertPreserved() {
			Assert.Equal("synthetic protected enrollment", File.ReadAllText(Path.Combine(Installation.ConfigRoot, "device.json")));
			Assert.Equal("synthetic unsent bytes", File.ReadAllText(Path.Combine(Installation.StateRoot, "pending-edit")));
			Assert.False(File.Exists(Path.Combine(Installation.StateRoot, "update-stop.json")));
		}
		public void Dispose() => Directory.Delete(root, true);
	}
	private sealed class FakeDeployment(string state) : IMsixDeployment {
		public string Version { get; set; } = "0.7.0";
		public bool Reject { get; set; }
		public bool Healthy { get; set; }
		public string? RecoveryFailureOperation { get; set; }
		public Exception? RecoveryFailure { get; set; }
		public int Deploys { get; private set; }
		public int Starts { get; private set; }
		public Task<MsixPackageState> InspectAsync(CancellationToken token) {
			if (Deploys > 0 && RecoveryFailureOperation == "inspect") throw RecoveryFailure!;
			return Task.FromResult(new MsixPackageState(Version, "synthetic", "1.8.0.65535"));
		}
		public Task DeployAsync(string archive, CancellationToken token) {
			Deploys++;
			if (Reject) throw new IOException("synthetic Windows rejection");
			Version = "0.8.0";
			return Task.CompletedTask;
		}
		public Task StartAsync(CancellationToken token) {
			Starts++;
			if (RecoveryFailureOperation == "start") throw RecoveryFailure!;
			if (Healthy) {
				var journal = UpdateFiles.Read<UpdateJournal>(Path.Combine(state, "update-journal.json"));
				UpdateFiles.Write(Path.Combine(state, "update-health.json"), new LocalUpdateHealth(journal.JobId, Version, Environment.ProcessId, journal.HealthNonce!));
			}
			return Task.CompletedTask;
		}
	}
}