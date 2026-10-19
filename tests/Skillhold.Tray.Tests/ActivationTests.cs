using System.Text.Json;

namespace Skillhold.Tray.Tests;

public sealed class ActivationTests {
	[Fact]
	public void ColdActivationRestoresExecutableInstallationAndRejectsUnknownOrCorruptSettings() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-activation-tests-{Guid.NewGuid():N}");
		try {
			var directory = Path.Combine(root, "activation");
			var executable = Path.Combine(root, "custom", "Skillhold.Tray.exe");
			var store = new TrayActivationStore(directory, executable);
			var custom = TrayPaths.Resolve(Path.Combine(root, "custom-config"), Path.Combine(root, "custom-data"));
			var agent = Path.Combine(root, "custom-agent.exe");
			store.Save(custom, agent);
			var marker = new[] { "----AppNotificationActivated:fixture" };
			Assert.Null(TrayArguments.Parse(marker).Error);
			Assert.True(TrayArguments.IsActivationMarker(marker[0]));
			var restored = store.ResolveLaunchArguments(TrayArguments.Parse(marker), true);
			Assert.Equal(custom, TrayPaths.Resolve(restored.ConfigRoot, restored.DataRoot));
			Assert.Equal(agent, restored.AgentPath);
			var other = new TrayActivationStore(directory, Path.Combine(root, "other", "Skillhold.Tray.exe"));
			Assert.Throws<InvalidOperationException>(() => other.Restore());
			var file = Directory.GetFiles(directory).Single();
			// A valid JSON record with another executable must also fail closed.
			File.WriteAllText(file, JsonSerializer.Serialize(new { Executable = "other", ConfigRoot = custom.ConfigRoot, DataRoot = custom.DataRoot, AgentPath = agent }));
			Assert.Throws<InvalidOperationException>(() => store.Restore());
			File.WriteAllText(file, "{");
			Assert.Throws<JsonException>(() => store.Restore());
		} finally {
			if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
		}
	}

	[Fact]
	public void PackageActivationSurvivesVersionedExecutableChangeWithoutSharingOtherPackageSettings() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-package-activation-{Guid.NewGuid():N}");
		try {
			var paths = TrayPaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data"));
			new TrayActivationStore(root, Path.Combine(root, "v1", "Skillhold.Tray.exe"), "fixture-family").Save(paths, null);
			var restored = new TrayActivationStore(root, Path.Combine(root, "v2", "Skillhold.Tray.exe"), "fixture-family").Restore();
			Assert.Equal(paths.ConfigRoot, restored.ConfigRoot);
			Assert.Equal(paths.DataRoot, restored.DataRoot);
			Assert.Throws<InvalidOperationException>(() => new TrayActivationStore(root, Path.Combine(root, "v2", "Skillhold.Tray.exe"), "different-family").Restore());
		} finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
	}

	[Fact]
	public void StartupMarkerCoexistsWithExplicitIsolationAndDoesNotAcceptUnknownFlags() {
		var parsed = TrayArguments.Parse(["--startup", "--config-root", "/fixture/config", "--data-root", "/fixture/data"]);
		Assert.Null(parsed.Error);
		Assert.True(parsed.Startup);
		Assert.Equal("/fixture/config", parsed.ConfigRoot);
		Assert.NotNull(TrayArguments.Parse(["--native-unknown"]).Error);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void PackagedRelaunchAndStartupRetainSavedEnrollmentRootsAcrossExecutableVersions(bool startup) {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-launch-context-{Guid.NewGuid():N}");
		try {
			var paths = TrayPaths.Resolve(Path.Combine(root, "custom-config"), Path.Combine(root, "custom-data"));
			var oldAgent = Path.Combine(root, "v1", "Skillhold.Agent.exe");
			new TrayActivationStore(root, Path.Combine(root, "v1", "Skillhold.Tray.exe"), "fixture-family").Save(paths, oldAgent);
			var store = new TrayActivationStore(root, Path.Combine(root, "v2", "Skillhold.Tray.exe"), "fixture-family");
			var launch = store.ResolveLaunchArguments(TrayArguments.Parse(startup ? ["--startup"] : []), false);
			Assert.Equal(paths, TrayPaths.Resolve(launch.ConfigRoot, launch.DataRoot));
			Assert.Equal(startup, launch.Startup);
			store.Save(TrayPaths.Resolve(launch.ConfigRoot, launch.DataRoot), launch.AgentPath);
			Assert.Equal(paths.ConfigRoot, store.Restore().ConfigRoot);
			Assert.Equal(paths.DataRoot, store.Restore().DataRoot);
		} finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
	}

	[Theory]
	[InlineData("--config-root")]
	[InlineData("--data-root")]
	public void ExplicitRootSelectsFreshContextWithoutMergingOtherSavedRoot(string option) {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-explicit-context-{Guid.NewGuid():N}");
		try {
			var store = new TrayActivationStore(root, Path.Combine(root, "Skillhold.Tray.exe"), "fixture-family");
			store.Save(TrayPaths.Resolve(Path.Combine(root, "old-config"), Path.Combine(root, "old-data")), null);
			var requested = TrayArguments.Parse([option, Path.Combine(root, "new-root"), "--startup"]);
			var selected = store.ResolveLaunchArguments(requested, false);
			Assert.Equal(requested, selected);
			Assert.Equal(requested, store.ResolveLaunchArguments(requested, true));
			Assert.Equal(TrayPaths.Resolve(requested.ConfigRoot, requested.DataRoot), TrayPaths.Resolve(selected.ConfigRoot, selected.DataRoot));
		} finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
	}

	[Fact]
	public void FirstPackagedLaunchDefaultsAndAnotherFamilyCannotRestorePreviousEnrollment() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-first-context-{Guid.NewGuid():N}");
		try {
			var executable = Path.Combine(root, "Skillhold.Tray.exe");
			var store = new TrayActivationStore(root, executable, "fixture-family");
			var arguments = TrayArguments.Parse([]);
			var first = store.ResolveLaunchArguments(arguments, false);
			Assert.Equal(TrayPaths.Resolve(null, null), TrayPaths.Resolve(first.ConfigRoot, first.DataRoot));
			Assert.Throws<InvalidOperationException>(() => store.ResolveLaunchArguments(arguments, true));
			store.Save(TrayPaths.Resolve(Path.Combine(root, "custom-config"), Path.Combine(root, "custom-data")), null);
			var other = new TrayActivationStore(root, executable, "other-family");
			Assert.Equal(arguments, other.ResolveLaunchArguments(arguments, false));
			Assert.Throws<InvalidOperationException>(() => other.ResolveLaunchArguments(arguments, true));
		} finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
	}

	[Fact]
	public void CorruptPackagedContextFailsClosedAndUnpackagedArgumentlessLaunchKeepsDefaults() {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-context-errors-{Guid.NewGuid():N}");
		try {
			var executable = Path.Combine(root, "Skillhold.Tray.exe");
			var paths = TrayPaths.Resolve(Path.Combine(root, "config"), Path.Combine(root, "data"));
			var unpackaged = new TrayActivationStore(Path.Combine(root, "legacy"), executable);
			unpackaged.Save(paths, null);
			Assert.Equal(TrayArguments.Parse([]), unpackaged.ResolveLaunchArguments(TrayArguments.Parse([]), false));
			var packaged = new TrayActivationStore(Path.Combine(root, "package"), executable, "fixture-family");
			packaged.Save(paths, null);
			var file = Directory.GetFiles(Path.Combine(root, "package")).Single();
			File.WriteAllText(file, "{");
			Assert.Throws<JsonException>(() => packaged.ResolveLaunchArguments(TrayArguments.Parse([]), false));
			Assert.Equal("{", File.ReadAllText(file));
			File.WriteAllText(file, new string('x', 64 * 1024 + 1));
			Assert.Throws<InvalidOperationException>(() => packaged.ResolveLaunchArguments(TrayArguments.Parse(["--startup"]), false));
		} finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
	}
}