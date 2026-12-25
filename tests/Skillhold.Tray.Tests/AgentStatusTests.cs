using Skillhold.Tray;

namespace Skillhold.Tray.Tests;

public sealed class AgentStatusTests {
	[Theory]
	[InlineData("pending")]
	[InlineData("syncing")]
	[InlineData("applied")]
	[InlineData("conflict")]
	[InlineData("failed")]
	[InlineData("offline")]
	public void DisplaysReportedAgentProgress(string state) {
		var status = AgentStatusReader.ParseStatus($"State: connected\nBackground service: running\nSync state: {state}\nPending operations: 2\nConflicts: 1\nFailed operations: 3", 0, DateTimeOffset.UtcNow);
		Assert.Equal(state, status.State);
		Assert.True(status.IsRunning);
		Assert.Equal("2 changes waiting · 1 conflict · 3 changes failed", status.Counts);
	}

	[Fact]
	public void CountsAreLeftOutWhenNothingIsOutstanding() =>
		Assert.Null(AgentStatusReader.ParseStatus("State: connected\nBackground service: running\nSync state: applied\nPending operations: 0\nConflicts: 0\nFailed operations: 0", 0, DateTimeOffset.UtcNow).Counts);

	[Fact]
	public void SyncStoppedByTheUpdaterIsShownAsPausedInsteadOfOff() {
		var now = DateTimeOffset.UtcNow;
		var stopped = AgentStatusReader.ParseStatus("State: connected\nBackground service: stopped", 0, now).DuringUpdate();
		Assert.Equal("updating", stopped.State);
		Assert.Contains("paused", stopped.Title);
		var running = AgentStatusReader.ParseStatus("State: connected\nBackground service: running\nSync state: applied", 0, now);
		Assert.Same(running, running.DuringUpdate());
	}

	[Fact]
	public void UnreachableServerOverridesCachedAppliedState() {
		var status = AgentStatusReader.ParseStatus("State: offline\nBackground service: running\nSync state: applied", 0, DateTimeOffset.UtcNow);
		Assert.Equal("offline", status.State);
		Assert.Contains("queued", status.Details);
		Assert.DoesNotContain("Start it", status.Details);
		Assert.Contains("Start it", AgentStatusReader.ParseStatus("State: offline\nBackground service: stopped", 0, DateTimeOffset.UtcNow).Details);
	}

	[Fact]
	public void EnrollmentStatusShowsExpiryWarningAndDistinguishesRejectedAuthorization() {
		var now = DateTimeOffset.UtcNow;
		var warning = AgentStatusReader.ParseStatus(
			$"State: offline\nCredential expires: {now.AddDays(2):O}\nBackground service: running", 0, now);
		Assert.Contains("expires", warning.Details);
		Assert.Contains("so it can renew", warning.Details);

		var rejected = AgentStatusReader.ParseStatus(
			$"State: authorization required\nCredential expires: {now.AddDays(-2):O}\nSync state: applied", 0, now);
		Assert.Equal("authorization required", rejected.State);
		Assert.Contains("recovery instructions", rejected.Details);
	}

	[Fact]
	public void ReachableServerDoesNotProveRunningSyncOrDelivery() {
		Assert.Equal("stopped", AgentStatusReader.ParseStatus("State: connected\nBackground service: stopped\nSync state: applied", 0, DateTimeOffset.UtcNow).State);
		Assert.Equal("unknown", AgentStatusReader.ParseStatus("State: connected\nBackground service: running", 0, DateTimeOffset.UtcNow).State);
	}

	[Fact]
	public void FailedProcessAndInvalidOutputCannotReportSuccessfulSync() {
		Assert.Equal("failed", AgentStatusReader.ParseStatus("State: connected\nBackground service: running\nSync state: applied", 1, DateTimeOffset.UtcNow).State);
		Assert.Equal("unknown", AgentStatusReader.ParseStatus("", 0, DateTimeOffset.UtcNow).State);
		Assert.Equal("unpaired", AgentStatusReader.ParseStatus("State: unpaired", 0, DateTimeOffset.UtcNow).State);
	}
}