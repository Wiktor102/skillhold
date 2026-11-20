namespace Skillhold.Tray.Tests;

public sealed class TrayUiContextTests {
	private static string Root(string name) => Path.Combine(Path.GetTempPath(), "skillhold-ui-synthetic", name);

	[Fact]
	public void EquivalentRootsAllowNavigationWithoutAnAgentOverride() {
		var owner = TrayPaths.Resolve(Root("config"), Root("data"));
		var incoming = TrayPaths.Resolve(Root("config") + Path.DirectorySeparatorChar, Root("data"));
		Assert.True(TrayUiContext.Matches(owner, Root("agent.exe"), incoming, null));
	}

	[Theory]
	[InlineData("other-config", "data", null)]
	[InlineData("config", "other-data", null)]
	[InlineData("config", "data", "other-agent.exe")]
	public void IncompatibleLaunchCannotSwitchLiveEnrollment(string config, string data, string? agent) {
		var owner = TrayPaths.Resolve(Root("config"), Root("data"));
		var incoming = TrayPaths.Resolve(Root(config), Root(data));
		Assert.False(TrayUiContext.Matches(owner, Root("agent.exe"), incoming, agent is null ? null : Root(agent)));
	}

	[Fact]
	public void ExplicitAgentCannotReplaceAnImplicitAgentContext() {
		var paths = TrayPaths.Resolve(Root("config"), Root("data"));
		Assert.False(TrayUiContext.Matches(paths, null, paths, Root("agent.exe")));
	}

	[Theory]
	[InlineData("action=dashboard", true)]
	[InlineData("action=dashboard;kind=Conflict;sequence=4", true)]
	[InlineData("kind=Conflict;sequence=4;action=dashboard", true)]
	[InlineData("action=dashboard&kind=Conflict&sequence=4", false)]
	[InlineData("action=dashboard;action=dashboard", false)]
	[InlineData("action=other", false)]
	[InlineData("kind=Conflict", false)]
	[InlineData("action=dashboard;action=other", false)]
	public void ToastNavigationAcceptsOnlyTheFixedAction(string argument, bool expected) =>
		Assert.Equal(expected, TrayUiContext.IsDashboardActivation(argument));

	[Fact]
	public void ExecutablePrefixedAndArgsOnlyLaunchesSelectTheSameRoots() {
		var executable = Root("Skillhold.Tray.exe");
		string[] arguments = ["--config-root", Root("config"), "--data-root", Root("data")];
		var prefixed = TrayArguments.Parse(TrayUiContext.NormalizeLaunchTokens([executable, .. arguments], executable));
		var ordinary = TrayArguments.Parse(TrayUiContext.NormalizeLaunchTokens(arguments, executable));
		Assert.Equal(ordinary, prefixed);
		Assert.Null(prefixed.Error);
	}

	[Fact]
	public void UnknownExecutablePrefixIsRejected() {
		var tokens = TrayUiContext.NormalizeLaunchTokens([Root("other.exe"), "--startup"], Root("Skillhold.Tray.exe"));
		Assert.NotNull(TrayArguments.Parse(tokens).Error);
	}
}