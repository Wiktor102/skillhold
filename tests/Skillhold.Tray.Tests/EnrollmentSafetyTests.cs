namespace Skillhold.Tray.Tests;

public sealed class EnrollmentSafetyTests {
	[Theory]
	[InlineData("http://fixture.invalid", false)]
	[InlineData("https://user:secret@fixture.invalid", false)]
	[InlineData("https://fixture.invalid?token=synthetic", true)]
	[InlineData("https://fixture.invalid/#fragment", true)]
	[InlineData("file:///fixture", true)]
	[InlineData("https://fixture.invalid/base", false)]
	[InlineData("http://fixture.invalid/api/", true)]
	public void ServerEntryRejectsInsecureOrCredentialBearingAddresses(string address, bool development) =>
		Assert.Throws<InvalidDataException>(() => TrayEnrollmentSafety.ValidateServer(address, development));

	[Fact]
	public void DevelopmentHttpRequiresExplicitSelection() {
		Assert.Equal("http", TrayEnrollmentSafety.ValidateServer("http://fixture.invalid", true).Scheme);
		Assert.Equal("https", TrayEnrollmentSafety.ValidateServer("https://fixture.invalid", false).Scheme);
	}

	[Theory]
	[InlineData("lifecycle")]
	[InlineData("Lifecycle")]
	public void LegacyLifecycleRequiresExplicitMigrationAndPreservesEnrollmentAndQueue(string key) {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-native-migration-{Guid.NewGuid():N}");
		try {
			var paths = TrayPaths.Resolve(Path.Combine(root, "config"), root);
			Directory.CreateDirectory(paths.ConfigRoot);
			Directory.CreateDirectory(paths.StateRoot);
			File.WriteAllText(paths.ConfigPath, "synthetic enrollment");
			var queue = Path.Combine(paths.StateRoot, "synthetic-outbox");
			File.WriteAllText(queue, "pending edit");
			var configuration = Path.Combine(paths.ConfigRoot, "update-config.json");
			var json = $"{{\"{key}\":\"task-scheduler\"}}";
			File.WriteAllText(configuration, json);
			Assert.Throws<InvalidDataException>(() => TrayEnrollmentSafety.EnsureNativeLifecycleCompatible(paths));
			Assert.Equal("synthetic enrollment", File.ReadAllText(paths.ConfigPath));
			Assert.Equal("pending edit", File.ReadAllText(queue));
			Assert.Equal(json, File.ReadAllText(configuration));
		} finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
	}
}