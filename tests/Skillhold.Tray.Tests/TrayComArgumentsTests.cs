using Skillhold.Tray;

namespace Skillhold.Tray.Tests;

public sealed class TrayComArgumentsTests {
	private const string Marker = "----AppNotificationActivated:";

	[Theory]
	[InlineData("-Embedding", false)]
	[InlineData("-Embedding", true)]
	[InlineData("-eMbEdDiNg", false)]
	[InlineData("-eMbEdDiNg", true)]
	public void NotificationActivationAcceptsComFlagInEitherOrder(string flag, bool flagFirst) {
		var parsed = TrayArguments.Parse(flagFirst ? [flag, Marker] : [Marker, flag]);

		Assert.Equal(new TrayArguments(null, null, null, false, null), parsed);
	}

	[Theory]
	[InlineData("-Embedding")]
	[InlineData("-embedding")]
	[InlineData("--Embedding")]
	[InlineData("/Embedding")]
	[InlineData("-Embedding:extra")]
	[InlineData("--unknown")]
	public void StandaloneOptionsRemainRejected(string option) {
		Assert.Equal($"Unknown tray option: {option}", TrayArguments.Parse([option]).Error);
	}

	[Theory]
	[InlineData("--Embedding")]
	[InlineData("/Embedding")]
	[InlineData("-Embedding:extra")]
	[InlineData("--unknown")]
	public void NotificationMarkerDoesNotPermitOtherUnknownOptions(string option) {
		Assert.Equal($"Unknown tray option: {option}", TrayArguments.Parse([Marker, option]).Error);
	}

	[Fact]
	public void ComActivationPreservesExplicitPathsAndStartup() {
		var parsed = TrayArguments.Parse(["-Embedding", "--config-root", "/fixture/config",
			Marker, "--data-root", "/fixture/data", "--agent-path", "/fixture/agent", "--startup"]);

		Assert.Equal(new TrayArguments("/fixture/config", "/fixture/data", "/fixture/agent", false, null) {
			Startup = true
		}, parsed);
	}

	[Theory]
	[InlineData("--help")]
	[InlineData("-h")]
	public void ComActivationHelpClearsPathsAndStartup(string help) {
		var parsed = TrayArguments.Parse(["-Embedding", Marker, "--config-root", "/fixture/config",
			"--data-root", "/fixture/data", "--agent-path", "/fixture/agent", "--startup", help]);

		Assert.Equal(new TrayArguments(null, null, null, true, null), parsed);
	}

	[Fact]
	public void UnrecognizedMarkerDoesNotPermitComFlag() {
		Assert.Equal("Unknown tray option: -Embedding",
			TrayArguments.Parse(["-Embedding", "----appnotificationactivated:"]).Error);
	}
}