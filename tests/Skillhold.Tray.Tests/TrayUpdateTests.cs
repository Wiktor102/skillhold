namespace Skillhold.Tray.Tests;

public sealed class TrayUpdateTests : IDisposable {
	private static readonly DateTimeOffset Now = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
	private readonly string _stateRoot = Path.Combine(Path.GetTempPath(), "skillhold-tray-update-" + Guid.NewGuid().ToString("N"));

	[Fact]
	public void ReadsTheNewestCheckpointOfTheNewestUpdate() {
		Assert.Null(TrayUpdate.Read(_stateRoot));
		Checkpoint("first", 9, "healthy", Now.AddDays(-1));
		Checkpoint("second", 2, "downloading", Now.AddMinutes(-1));
		Checkpoint("second", 3, "failed", Now, "1.0.0");
		File.WriteAllText(Path.Combine(_stateRoot, "update-checkpoints", "second", "ack.json"), "3");

		Assert.Equal(new TrayUpdate("1.0.0", "1.1.0", "failed", "1.0.0", Now), TrayUpdate.Read(_stateRoot));
	}

	[Fact]
	public void UnreadableCheckpointShowsNoUpdate() {
		Checkpoint("damaged", 1, "downloading", Now);
		File.WriteAllText(Path.Combine(_stateRoot, "update-checkpoints", "damaged", "000000000002.json"), "{");
		Assert.Null(TrayUpdate.Read(_stateRoot));
	}

	[Theory]
	[InlineData("downloading", true, "1.0.0", (int)TrayUpdateLevel.Progress, "Downloading 1.1.0")]
	[InlineData("downloading", false, "1.0.0", (int)TrayUpdateLevel.Interrupted, "interrupted")]
	[InlineData("switching", true, "1.0.0", (int)TrayUpdateLevel.Progress, "Installing 1.1.0")]
	[InlineData("switching", false, "1.0.0", (int)TrayUpdateLevel.Interrupted, "interrupted")]
	[InlineData("healthy", false, "1.1.0", (int)TrayUpdateLevel.Done, "Updated to 1.1.0")]
	[InlineData("failed", false, "1.0.0", (int)TrayUpdateLevel.Failed, "still runs 1.0.0")]
	public void DescribesTheUpdate(string state, bool isUpdaterRunning, string installed, int level, string expected) {
		var status = Update(state).Describe(installed, isUpdaterRunning, isSyncRunning: false);
		Assert.Equal((TrayUpdateLevel)level, status!.Level);
		Assert.Contains(expected, status.Title + " " + status.Message);
	}

	[Fact]
	public void SaysWhenTheNewVersionWasInstalledButSyncDidNotStart() {
		var update = Update("failed", observed: "1.1.0");
		Assert.Contains("did not start", update.Describe("1.1.0", false, isSyncRunning: false)!.Title);
		Assert.Null(update.Describe("1.1.0", false, isSyncRunning: true));
	}

	[Fact]
	public void UpdaterRunsWhileItHoldsItsLock() {
		Assert.False(TrayUpdate.IsUpdaterRunning(_stateRoot, null));
		Directory.CreateDirectory(_stateRoot);
		using (new FileStream(Path.Combine(_stateRoot, "updater.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) {
			Assert.True(TrayUpdate.IsUpdaterRunning(_stateRoot, null));
			Assert.True(TrayUpdate.IsUpdaterRunning(_stateRoot, Update("switching")));
		}
		Assert.False(TrayUpdate.IsUpdaterRunning(_stateRoot, Update("switching")));
	}

	[Fact]
	public void OutcomeDisappearsOnceAnotherVersionIsInstalled() {
		Assert.Null(Update("failed", observed: "1.0.0").Describe("1.1.0", false, isSyncRunning: false));
		Assert.Null(Update("healthy").Describe("1.2.0", false, isSyncRunning: false));
	}

	private static TrayUpdate Update(string state, string? observed = null) => new("1.0.0", "1.1.0", state, observed, Now);

	private void Checkpoint(string job, int number, string state, DateTimeOffset at, string? observed = null) {
		var file = Path.Combine(_stateRoot, "update-checkpoints", job, number.ToString("D12", System.Globalization.CultureInfo.InvariantCulture) + ".json");
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new { oldVersion = "1.0.0", version = "1.1.0", state, observedVersion = observed }));
		File.SetLastWriteTimeUtc(file, at.UtcDateTime);
	}

	public void Dispose() {
		if (Directory.Exists(_stateRoot)) Directory.Delete(_stateRoot, true);
	}
}