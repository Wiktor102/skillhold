using System.Security.Cryptography;
using System.Text.Json;
using Skillhold.Contracts;
using Skillhold.Contracts.Transport;
using Skillhold.ReleaseTrust;
using Skillhold.Updater;

namespace Skillhold.Runtime.Tests;

public sealed class UpdaterTests {
	private static readonly string[] UserLaunchArguments = ["--user", "start", "skillhold-updater.service"];
	private static readonly string[] SystemLaunchArguments = ["--system", "start", "skillhold-updater.service"];
	[UnixFact]
	public async Task InvalidSignatureNeverStopsOldServiceOrChangesLocalState() {
		using var fixture = new Fixture();
		using var wrongSigner = RSA.Create(3072);
		var command = fixture.Command(wrongSigner);
		var result = await new UpdateEngine(fixture.Installation).RunAsync(command, CancellationToken.None);
		Assert.Equal("failed", result.State);
		Assert.Equal("1.0.0", new DirectoryInfo(Path.Combine(fixture.Installation.InstallRoot, "current")).ResolveLinkTarget(true)!.Name);
		Assert.Equal("unsent edit", await File.ReadAllTextAsync(fixture.EditPath));
		Assert.False(File.Exists(Path.Combine(fixture.Installation.StateRoot, "update-stop.json")));
	}

	[UnixFact]
	public async Task SingleJobLockRejectsConcurrentHelperBeforeAnyCheckpoint() {
		using var fixture = new Fixture();
		using var held = new FileStream(Path.Combine(fixture.Installation.StateRoot, "updater.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
		await Assert.ThrowsAsync<IOException>(() => new UpdateEngine(fixture.Installation).RunAsync(fixture.Command(fixture.Signer), CancellationToken.None));
		Assert.False(File.Exists(Path.Combine(fixture.Installation.StateRoot, "update-journal.json")));
	}

	[UnixFact]
	public async Task ServerSuppliedOriginCannotOverridePinnedInstallation() {
		using var fixture = new Fixture();
		var result = await new UpdateEngine(fixture.Installation).RunAsync(
			fixture.Command(fixture.Signer) with { ReleaseOrigin = "https://other.invalid/releases" }, CancellationToken.None);
		Assert.Equal("failed", result.State);
		Assert.Equal("unsent edit", await File.ReadAllTextAsync(fixture.EditPath));
	}

	[UnixFact]
	public async Task ExhaustedRollbackJournalDoesNotSpawnAFourthProcess() {
		using var fixture = new Fixture();
		var command = fixture.Command(fixture.Signer);
		var journal = new UpdateJournal(command.Job.JobId, "1.0.0", "1.1.0", "rolling-back", 9,
			command, "local-health-failed", "fixture-nonce", 3);
		UpdateFiles.Write(Path.Combine(fixture.Installation.StateRoot, "update-journal.json"), journal);
		var result = await new UpdateEngine(fixture.Installation).RunAsync(null, CancellationToken.None);
		Assert.Equal("failed", result.State);
		Assert.Equal("rollback-health-failed", result.ErrorCode);
		Assert.Equal(3, result.RollbackAttempts);
		Assert.False(File.Exists(Path.Combine(fixture.Installation.StateRoot, "update-health.json")));
		Assert.Equal("1.0.0", new DirectoryInfo(Path.Combine(fixture.Installation.InstallRoot, "current")).ResolveLinkTarget(true)!.Name);
	}

	[UnixFact]
	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	public async Task LinuxOwnershipFingerprintMatchesInstallerCanonicalRows() {
		using var fixture = new Fixture();
		using var wrongSigner = RSA.Create(3072);
		var command = fixture.Command(wrongSigner);
		var engine = new UpdateEngine(fixture.Installation);
		await engine.RunAsync(command, CancellationToken.None);
		var staging = Path.Combine(fixture.Installation.InstallRoot, "fingerprint-fixture");
		Directory.CreateDirectory(Path.Combine(staging, "bin"));
		var executable = Path.Combine(staging, "bin", "Skillhold.Agent");
		await File.WriteAllTextAsync(executable, "fixture executable");
		File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		var writeOwnership = typeof(UpdateEngine).GetMethod("WriteOwnership", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
		writeOwnership.Invoke(engine, [staging, new string('a', 64), Convert.FromBase64String(command.ManifestBase64)]);
		// Fixture digest produced with install.sh release_tree_hash's Python JSON row format.
		Assert.Equal("720b5991cb9ff51491263bbe849b3265f64de2f3c43230e90f2f1068591e75e4\n",
			await File.ReadAllTextAsync(Path.Combine(staging, "metadata", "tree.sha256")));
	}

	[UnixFact]
	public void LegacyMetadataAndScopedLifecycleArgumentsRemainCompatible() {
		using var fixture = new Fixture();
		var installation = fixture.SystemdInstallation(system: false);
		var metadata = JsonSerializer.SerializeToNode(installation, ReleaseVerifier.JsonOptions)!;
		metadata.AsObject().Remove("accountHome");
		File.WriteAllText(Path.Combine(installation.ConfigRoot, "update-config.json"), metadata.ToJsonString());
		var loaded = UpdateInstallation.Load(installation.ConfigRoot)!;
		Assert.Null(loaded.AccountHome);
		foreach (var action in new[] { "stop", "restart" }) {
			var info = SystemdLifecycle.CreateStartInfo(loaded, action);
			Assert.Equal("/usr/bin/systemctl", info.FileName);
			Assert.Equal(new[] { "--user", action, "skillhold-agent.service" }, info.ArgumentList);
		}
		Assert.Equal(UserLaunchArguments, UpdateLauncher.CreateStartInfo(loaded).ArgumentList);
		Assert.Equal(fixture.Installation.HelperPath, UpdateLauncher.CreateStartInfo(fixture.Installation).FileName);
	}

	[UnixFact]
	public void SystemLifecyclePreservesRecordedRootHomeAndRejectsAlteredUnits() {
		using var fixture = new Fixture();
		var installation = fixture.SystemdInstallation(system: true);
		if (Environment.UserName != "root") {
			Assert.Throws<InvalidDataException>(installation.Validate);
			return;
		}
		foreach (var action in new[] { "stop", "restart" }) {
			var info = SystemdLifecycle.CreateStartInfo(installation, action);
			Assert.Equal(new[] { "--system", action, "skillhold-agent.service" }, info.ArgumentList);
			Assert.Equal(installation.AccountHome, info.Environment["HOME"]);
		}
		Assert.Equal(SystemLaunchArguments, UpdateLauncher.CreateStartInfo(installation).ArgumentList);
		Assert.Throws<InvalidDataException>(() => (installation with { AccountHome = null }).Validate());
		Assert.Throws<InvalidDataException>(() => (installation with { UnitPath = installation.UnitPath!.Replace("skillhold-agent", "unrelated") }).Validate());
		foreach (var path in new[] { installation.UnitPath!, Path.Combine(Path.GetDirectoryName(installation.UnitPath)!, "skillhold-updater.service") }) {
			var original = File.ReadAllText(path);
			File.WriteAllText(path, original.Replace("[Install]", "Environment=\"PATH=/usr/bin:/bin\"\nEnvironment=\"CODEX_HOME=/fixture/codex\"\n[Install]"));
			installation.Validate();
			foreach (var altered in new[] { original.Replace("User=root", "User=nobody"), original.Replace("HOME=", "OTHER="),
				original + "ExecStart=/bin/false\n", original + "ExecStart\n", original + "User=root\n",
				original + " User = root\n", original + "Environment=\"HOME=" + installation.AccountHome + "\"\n", original + "EnvironmentFile=/tmp/other\n",
				original + "Environment=\"HOME=/other\"\n", original + "Environment=\"PATH=/bin\" \"HOME=/other\"\n",
				original + "UnsetEnvironment=HOME\n", original + " User = nobody\n",
				original.Replace("[Service]", "[Install]") }) {
				File.WriteAllText(path, altered);
				Assert.Throws<InvalidDataException>(installation.Validate);
			}
			File.WriteAllText(path, original);
		}
	}

	[UnixFact]
	public void LoadedSystemUnitMustMatchRecordedPathExactly() {
		using var fixture = new Fixture();
		var installation = fixture.SystemdInstallation(system: true);
		SystemdLifecycle.ValidateFragmentPath(installation, installation.UnitPath + "\n", updater: false);
		SystemdLifecycle.ValidateFragmentPath(installation, Path.Combine(Path.GetDirectoryName(installation.UnitPath!)!, "skillhold-updater.service") + "\n", updater: true);
		foreach (var output in new[] { "", "/other/skillhold-agent.service\n", installation.UnitPath + "\n/other.service\n", " " + installation.UnitPath + "\n" })
			Assert.Throws<InvalidDataException>(() => SystemdLifecycle.ValidateFragmentPath(installation, output, updater: false));
		Assert.Throws<InvalidDataException>(() => SystemdLifecycle.ValidateFragmentPath(installation, installation.UnitPath!, updater: true));
	}

	[UnixFact]
	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	public void SystemUnitsRejectWritableFilesAndLinkedAncestors() {
		using var fixture = new Fixture();
		var installation = fixture.SystemdInstallation(system: true);
		if (Environment.UserName != "root") return;
		var unit = installation.UnitPath!;
		File.SetUnixFileMode(unit, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite);
		Assert.Throws<InvalidDataException>(installation.Validate);
		File.SetUnixFileMode(unit, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		var directory = Path.GetDirectoryName(unit)!;
		var link = directory + "-link";
		Directory.CreateSymbolicLink(link, directory);
		Assert.Throws<InvalidDataException>(() => (installation with { UnitPath = Path.Combine(link, "skillhold-agent.service") }).Validate());
		using var ownership = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/chown") {
			UseShellExecute = false,
			ArgumentList = { "65534", unit }
		})!;
		ownership.WaitForExit();
		Assert.Equal(0, ownership.ExitCode);
		Assert.Throws<InvalidDataException>(installation.Validate);
	}

	[UnixFact]
	public async Task SystemVerificationAndExhaustedRecoveryPreserveCredentialsOutboxAndEdits() {
		using var fixture = new Fixture();
		var installation = fixture.SystemdInstallation(system: true);
		if (Environment.UserName != "root") return;
		var credential = Path.Combine(installation.ConfigRoot, "credential-fixture.json");
		var outbox = Path.Combine(installation.DataRoot, "outbox-fixture.bin");
		File.WriteAllText(credential, "synthetic credential");
		File.WriteAllBytes(outbox, [0, 1, 2, 255]);
		using (var held = new FileStream(Path.Combine(installation.StateRoot, "updater.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
			await Assert.ThrowsAsync<IOException>(() => new UpdateEngine(installation).RunAsync(fixture.Command(fixture.Signer), CancellationToken.None));
		using var wrong = RSA.Create(3072);
		Assert.Equal("failed", (await new UpdateEngine(installation).RunAsync(fixture.Command(wrong), CancellationToken.None)).State);
		var command = fixture.Command(fixture.Signer);
		UpdateFiles.Write(Path.Combine(installation.StateRoot, "update-journal.json"),
			new UpdateJournal(command.Job.JobId, "1.0.0", "1.1.0", "rolling-back", 9, command, "fixture-failed", "fixture-nonce", 3));
		Assert.Equal("rollback-health-failed", (await new UpdateEngine(installation).RunAsync(null, CancellationToken.None)).ErrorCode);
		Assert.Equal("synthetic credential", File.ReadAllText(credential));
		Assert.Equal(new byte[] { 0, 1, 2, 255 }, File.ReadAllBytes(outbox));
		Assert.Equal("unsent edit", File.ReadAllText(fixture.EditPath));
		installation.Validate();
	}

	[UnixFact]
	public void EffectiveSystemSettingsAreCheckedBeforeEveryLifecycleOperation() {
		using var fixture = new Fixture();
		var installation = fixture.SystemdInstallation(system: true);
		if (Environment.UserName != "root") return;
		foreach (var updater in new[] { false, true }) {
			var executable = updater ? installation.HelperPath : installation.InstallRoot + "/current/bin/Skillhold.Agent";
			var arguments = executable + (updater ? "" : " run") + " --config-root " + installation.ConfigRoot +
				(updater ? "" : " --data-root " + installation.DataRoot);
			var fragment = updater ? Path.Combine(Path.GetDirectoryName(installation.UnitPath!)!, "skillhold-updater.service") : installation.UnitPath;
			var safe = $"FragmentPath={fragment}\nDropInPaths=\nUser=root\nExecStart={{ path={executable} ; argv[]={arguments} ; ignore_errors=no ; start_time=[n/a] ; stop_time=[n/a] ; pid=0 ; code=(null) ; status=0/0 }}\nEnvironment=HOME={installation.AccountHome} PATH=/usr/bin:/bin\nPassEnvironment=\nUnsetEnvironment=\n";
			foreach (var action in updater ? new[] { "start" } : new[] { "start", "stop", "restart" }) {
				foreach (var output in new[] { safe, safe.Replace("User=root", "User=nobody"),
					safe.Replace("path=" + executable, "path=/bin/false"), safe.Replace("argv[]=" + arguments, "argv[]=/bin/false"),
					safe.Replace("HOME=" + installation.AccountHome, "HOME=/other"),
					safe + "EnvironmentFiles=/other (ignore_errors=no)\n",
					safe.Replace("DropInPaths=", "DropInPaths=/other/override.conf"),
					safe.Replace("FragmentPath=" + fragment, "FragmentPath=/other.service"),
					safe.Replace("PassEnvironment=", "PassEnvironment=HOME"), safe.Replace("UnsetEnvironment=", "UnsetEnvironment=HOME") }) {
					var response = Path.Combine(installation.StateRoot, "systemctl-response");
					File.WriteAllText(response, output);
					var managed = false;
					System.Diagnostics.Process? StartMock(System.Diagnostics.ProcessStartInfo info) {
						if (info.ArgumentList[1] == "show") {
							Assert.Contains("ExecStart", info.ArgumentList[2]);
							return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/cat") {
								UseShellExecute = false,
								RedirectStandardOutput = true,
								ArgumentList = { response }
							});
						}
						managed = true;
						return System.Diagnostics.Process.Start("/bin/true");
					}
					if (output == safe) {
						using var process = SystemdLifecycle.Start(installation, action, updater, StartMock);
						process!.WaitForExit();
						Assert.True(managed);
					} else {
						Assert.Throws<InvalidDataException>(() => SystemdLifecycle.Start(installation, action, updater, StartMock));
						Assert.False(managed);
					}
				}
			}
		}
	}

	[Theory]
	[InlineData("/root/home with spaces", "\"HOME=/root/home with spaces\"")]
	[InlineData("/root/home\\folder", "\"HOME=/root/home\\\\folder\"")]
	[InlineData("/root/home\"quoted", "\"HOME=/root/home\\\"quoted\"")]
	[InlineData("/root/home\u007f", "\"HOME=/root/home\\177\"")]
	[InlineData("/root/home$`value", "\"HOME=/root/home\\$\\`value\"")]
	public void EffectiveEnvironmentUsesSystemctlShellEscaping(string home, string serialized) {
		// Effective-unit validation only reads these values. It needs neither files nor symlink privileges.
		var installation = new UpdateInstallation("/fixture/app", "/fixture/config with spaces", "/fixture/data", "/fixture/state",
			"https://releases.invalid", "/fixture/key.pem", "/fixture/helper space\\\"quoted", "1.0.0", "systemd-system",
			UnitPath: Path.Combine("/fixture", "skillhold-agent.service"), AccountHome: home);
		foreach (var updater in new[] { false, true }) {
			// Match the host path semantics used to derive the sibling updater unit, including on Windows.
			var fragment = updater ? Path.Combine(Path.GetDirectoryName(installation.UnitPath)!, "skillhold-updater.service") : installation.UnitPath;
			var executable = updater ? installation.HelperPath : installation.InstallRoot + "/current/bin/Skillhold.Agent";
			var arguments = executable + (updater ? "" : " run") + " --config-root " + installation.ConfigRoot +
				(updater ? "" : " --data-root " + installation.DataRoot);
			var output = $"FragmentPath={fragment}\nDropInPaths=\nUser=root\nExecStart={{ path={executable} ; argv[]={arguments} ; ignore_errors=no ; start_time=[n/a] ; stop_time=[n/a] ; pid=0 ; code=(null) ; status=0/0 }}\nEnvironment={serialized} PATH=/usr/bin:/bin\nPassEnvironment=\nUnsetEnvironment=\n";
			SystemdLifecycle.ValidateEffectiveUnit(installation, output, updater);
			SystemdLifecycle.ValidateEffectiveUnit(installation, output + "EnvironmentFiles=\n", updater);
			foreach (var environment in new[] { "HOME=/other", serialized + " HOME=/other", "\"HOME=/unterminated", serialized + "suffix",
				serialized + " \"EXTRA=invalid\\q\"", serialized + " \"EXTRA=invalid\\17\"", serialized + " \"EXTRA=trailing\\" })
				Assert.Throws<InvalidDataException>(() => SystemdLifecycle.ValidateEffectiveUnit(installation,
					output.Replace("Environment=" + serialized + " PATH=/usr/bin:/bin", "Environment=" + environment), updater));
			foreach (var property in new[] { "DropInPaths=", "PassEnvironment=", "UnsetEnvironment=" })
				Assert.Throws<InvalidDataException>(() => SystemdLifecycle.ValidateEffectiveUnit(installation, output.Replace(property + "\n", ""), updater));
			Assert.Throws<InvalidDataException>(() => SystemdLifecycle.ValidateEffectiveUnit(installation,
				output.Replace("FragmentPath=" + fragment, "FragmentPath=" + fragment + ".other"), updater));
		}
	}

	[UnixFact]
	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	public void NewReleaseReplacesTheInstalledUpdater() {
		using var fixture = new Fixture();
		var (packaged, installation) = fixture.InstalledUpdater("#!/bin/sh\nexit 2\n");
		var installed = Path.GetDirectoryName(installation.HelperPath)!;
		Assert.True(UpdaterRefresh.TryRun(packaged, installation));
		Assert.Equal("#!/bin/sh\nexit 2\n", File.ReadAllText(installation.HelperPath));
		Assert.True(File.GetUnixFileMode(installation.HelperPath).HasFlag(UnixFileMode.UserExecute));
		Assert.Equal("new", File.ReadAllText(Path.Combine(installed, "runtime", "library.dll")));
		Assert.False(File.Exists(Path.Combine(installed, "removed.dll")));
		Assert.False(Directory.Exists(installed + ".next"));
	}

	[UnixFact]
	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	public void UpdaterThatDoesNotRunIsNotInstalled() {
		using var fixture = new Fixture();
		var (packaged, installation) = fixture.InstalledUpdater("#!/bin/sh\nexit 1\n");
		Assert.Throws<IOException>(() => UpdaterRefresh.TryRun(packaged, installation));
		Assert.Equal("old updater", File.ReadAllText(installation.HelperPath));
	}

	[UnixFact]
	[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
	public void RunningUpdaterIsNotReplaced() {
		using var fixture = new Fixture();
		var (packaged, installation) = fixture.InstalledUpdater("#!/bin/sh\nexit 2\n");
		using (new FileStream(Path.Combine(installation.StateRoot, "updater.lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
			Assert.False(UpdaterRefresh.TryRun(packaged, installation));
			Assert.Equal("old updater", File.ReadAllText(installation.HelperPath));
		}
		Assert.True(UpdaterRefresh.TryRun(packaged, installation));
	}

	private sealed class Fixture : IDisposable {
		private readonly string root = Path.Combine(Path.GetTempPath(), "skillhold-updater-" + Guid.NewGuid().ToString("N"));
		public RSA Signer { get; } = RSA.Create(3072);
		public UpdateInstallation Installation { get; }
		public string EditPath { get; }
		public Fixture() {
			var install = Path.Combine(root, "app"); var config = Path.Combine(root, "config");
			var data = Path.Combine(root, "data"); var state = Path.Combine(data, "state");
			foreach (var path in new[] { install, config, data, state, Path.Combine(install, "releases", "1.0.0") }) Directory.CreateDirectory(path);
			Directory.CreateSymbolicLink(Path.Combine(install, "current"), Path.Combine(install, "releases", "1.0.0"));
			var key = Path.Combine(config, "release-public-key.pem"); File.WriteAllText(key, Signer.ExportSubjectPublicKeyInfoPem());
			var helper = Path.Combine(install, "helper"); File.WriteAllText(helper, "fixture");
			EditPath = Path.Combine(data, "pending-edit.txt"); File.WriteAllText(EditPath, "unsent edit");
			Installation = new(install, config, data, state, "http://127.0.0.1:1/releases", key, helper, "1.0.0", "process", FixtureMode: true);
		}
		/// <summary>Installs an old updater and returns a release folder holding a new one that runs the given script.</summary>
		[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
		public (string BinaryRoot, UpdateInstallation Installation) InstalledUpdater(string script) {
			var binaries = Path.Combine(Installation.InstallRoot, "releases", "1.1.0", "bin");
			var installed = Path.Combine(Installation.InstallRoot, "updater");
			Directory.CreateDirectory(Path.Combine(binaries, "updater", "runtime"));
			Directory.CreateDirectory(installed);
			File.WriteAllText(Path.Combine(installed, "Skillhold.Updater"), "old updater");
			File.WriteAllText(Path.Combine(installed, "removed.dll"), "old");
			File.WriteAllText(Path.Combine(binaries, "updater", "runtime", "library.dll"), "new");
			var updater = Path.Combine(binaries, "updater", "Skillhold.Updater");
			File.WriteAllText(updater, script);
			File.SetUnixFileMode(updater, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
			return (binaries, Installation with { HelperPath = Path.Combine(installed, "Skillhold.Updater") });
		}
		public UpdateInstallation SystemdInstallation(bool system) {
			var units = Path.Combine(root, "units");
			var home = Path.Combine(root, "home");
			Directory.CreateDirectory(units);
			Directory.CreateDirectory(home);
			var installation = Installation with {
				Lifecycle = system ? "systemd-system" : "systemd-user",
				UnitPath = Path.Combine(units, "skillhold-agent.service"),
				AccountHome = system ? home : null
			};
			string Unit(string command) => "# Managed by Skillhold installer v1\n[Service]\n" +
				(system ? $"User=root\nEnvironment={SystemdLifecycle.Quote("HOME=" + home)}\n" : "") + command +
				"\n[Install]\nWantedBy=" + (system ? "multi-user.target" : "default.target") + "\n";
			File.WriteAllText(installation.UnitPath, Unit($"ExecStart={SystemdLifecycle.Quote(installation.InstallRoot + "/current/bin/Skillhold.Agent")} run --config-root {SystemdLifecycle.Quote(installation.ConfigRoot)} --data-root {SystemdLifecycle.Quote(installation.DataRoot)}"));
			File.WriteAllText(Path.Combine(units, "skillhold-updater.service"), Unit($"ExecStart={SystemdLifecycle.Quote(installation.HelperPath)} --config-root {SystemdLifecycle.Quote(installation.ConfigRoot)}"));
			return installation;
		}
		public UpdateCommandResponse Command(RSA signer) {
			var manifest = new ReleaseManifest(1, "1.1.0", DateTimeOffset.UtcNow, new(1, 1),
				[new("client", "linux", "x64", "client.tar.gz", new string('a', 64), 1)], "production");
			var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ReleaseVerifier.JsonOptions);
			var job = new UpdateJobResponse(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "1.1.0", "1.1.0", "downloading", 1,
				null, null, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
			return new(job, Installation.ReleaseOrigin, Convert.ToBase64String(bytes),
				Convert.ToBase64String(signer.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)), ReleaseVerifier.KeyId(Signer.ExportSubjectPublicKeyInfoPem()));
		}
		public void Dispose() { Signer.Dispose(); Directory.Delete(root, true); }
	}
}