namespace Skillhold.Tray.Tests;

public sealed class AgentRestartTests {
	private static readonly DateTimeOffset Start = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
	private readonly AgentRestart _restart = new();

	[Theory]
	[InlineData("stopped")]
	[InlineData("offline")]
	public void StartsAnAgentThatWasRunningAndStopped(string state) {
		Assert.False(Check(0, "applied", isRunning: true));
		Assert.True(Check(30, state));
	}

	[Fact]
	public void LeavesAnAgentAloneThatNobodyStarted() => Assert.False(Check(0, "stopped"));

	[Theory]
	[InlineData("authorization required")]
	[InlineData("unpaired")]
	[InlineData("unknown")]
	[InlineData("failed")]
	public void DoesNotStartWhenItCannotHelpOrTheStateIsUnclear(string state) {
		_restart.Started(Start);
		Assert.False(Check(60, state));
	}

	[Fact]
	public void WaitsLongerAfterEveryCrashUntilTheAgentStaysUp() {
		_restart.Started(Start);
		Assert.False(Check(10, "stopped"));
		Assert.True(Check(30, "stopped"));
		Assert.False(Check(60, "stopped"));
		Assert.True(Check(90, "stopped"));
		Assert.False(Check(180, "stopped"));
		Assert.True(Check(210, "stopped"));

		Assert.False(Check(600, "applied", isRunning: true));
		Assert.True(Check(630, "stopped"));
	}

	[Fact]
	public void LeavesTheAgentStoppedWhileAnUpdateRunsAndResumesAnInterruptedOne() {
		var update = new TrayUpdate("1.0.0", "1.1.0", "switching", null, Start);
		Assert.False(Check(0, "applied", isRunning: true, update));
		Assert.False(Check(60, "stopped", update: update));
		Assert.True(Check(360, "stopped", update: update));
	}

	[Fact]
	public void InterruptedUpdateIsResumedByATrayThatNeverSawTheAgent() =>
		Assert.True(Check(360, "stopped", update: new TrayUpdate("1.0.0", "1.1.0", "switching", null, Start)));

	private bool Check(int seconds, string state, bool isRunning = false, TrayUpdate? update = null) =>
		_restart.TryBegin(new(state, "", Start.AddSeconds(seconds), isRunning), update);
}