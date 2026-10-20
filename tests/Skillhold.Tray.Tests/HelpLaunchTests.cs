namespace Skillhold.Tray.Tests;

public sealed class HelpLaunchTests {
	[Theory]
	[InlineData("--help")]
	[InlineData("-h")]
	public void HelpReturnsWithoutInitializingResidentApplication(string option) {
		var helpCalls = 0;
		TrayLaunchMode.Run(["--startup", "--config-root", "synthetic-config", "--data-root", "synthetic-data", "--agent-path", "synthetic-agent.exe", option],
			() => helpCalls++, () => throw new InvalidOperationException("Help must not initialize the application, activation store or agent."));
		Assert.Equal(1, helpCalls);
	}

	[Fact]
	public void OptionValueNamedHelpDoesNotSuppressNormalStartup() {
		var starts = 0;
		TrayLaunchMode.Run(["--config-root", "--help"], () => throw new InvalidOperationException("A root value is not a help option."), () => starts++);
		Assert.Equal(1, starts);
	}

	[Fact]
	public void OrdinaryLaunchStillStartsApplication() {
		var starts = 0;
		TrayLaunchMode.Run([], () => throw new InvalidOperationException("Ordinary launch must not show help."), () => starts++);
		Assert.Equal(1, starts);
	}
}