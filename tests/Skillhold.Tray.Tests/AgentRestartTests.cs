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
	public void LeavesTheAgentStoppedWhileTheUpdaterRuns() {
		Assert.False(Check(0, "applied", isRunning: true));
		Assert.False(Check(900, "stopped", isUpdaterRunning: true));
		Assert.True(Check(930, "stopped"));
	}

	[Fact]
	public void RejectedAgentStaysStoppedWhenTheServerIsUnreachableLater() {
		Assert.False(Check(0, "applied", isRunning: true));
		Assert.False(Check(30, "authorization required", isRunning: true));
		Assert.False(Check(60, "authorization required"));
		Assert.False(Check(90, "offline"));

		_restart.Started(Start.AddSeconds(120));
		Assert.True(Check(150, "offline"));
	}

	private bool Check(int seconds, string state, bool isRunning = false, bool isUpdaterRunning = false) =>
		_restart.TryBegin(new(state, "", "", Start.AddSeconds(seconds), isRunning), isUpdaterRunning);
}