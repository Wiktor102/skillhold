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
			var restored = store.Restore();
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
}