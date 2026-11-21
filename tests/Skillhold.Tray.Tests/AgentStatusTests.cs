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
		Assert.Contains("Pending operations: 2", status.Details);
		Assert.Contains("Conflicts: 1", status.Details);
		Assert.Contains("Failed operations: 3", status.Details);
	}

	[Fact]
	public void UnreachableServerOverridesCachedAppliedState() {
		var status = AgentStatusReader.ParseStatus("State: offline\nBackground service: running\nSync state: applied", 0, DateTimeOffset.UtcNow);
		Assert.Equal("offline", status.State);
		Assert.Contains("queued", status.Details);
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