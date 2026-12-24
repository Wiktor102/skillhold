namespace Skillhold.Tray.Tests;

public sealed class TrayUpdateTests : IDisposable {
	private static readonly DateTimeOffset Now = new(2026, 1, 2, 12, 0, 0, TimeSpan.Zero);
	private readonly string _stateRoot = Path.Combine(Path.GetTempPath(), "skillhold-tray-update-" + Guid.NewGuid().ToString("N"));

	[Fact]
	public void ReadsTheNewestCheckpointOfTheNewestUpdate() {
		Assert.Null(TrayUpdate.Read(_stateRoot));
		Checkpoint("first", 9, "healthy", Now.AddDays(-1));
		Checkpoint("second", 2, "downloading", Now.AddMinutes(-1));
		Checkpoint("second", 3, "failed", Now, "download-failed");
		File.WriteAllText(Path.Combine(_stateRoot, "update-checkpoints", "second", "ack.json"), "3");

		Assert.Equal(new TrayUpdate("1.0.0", "1.1.0", "failed", "download-failed", Now), TrayUpdate.Read(_stateRoot));
	}

	[Fact]
	public void UnreadableCheckpointShowsNoUpdate() {
		Checkpoint("damaged", 1, "downloading", Now);
		File.WriteAllText(Path.Combine(_stateRoot, "update-checkpoints", "damaged", "000000000002.json"), "{");
		Assert.Null(TrayUpdate.Read(_stateRoot));
	}

	[Theory]
	[InlineData("downloading", 0, "1.0.0", "Downloading 1.1.0")]
	[InlineData("switching", 4, "1.0.0", "Installing 1.1.0")]
	[InlineData("switching", 7, "1.0.0", "interrupted")]
	[InlineData("healthy", 90, "1.1.0", "Updated to 1.1.0")]
	[InlineData("failed", 90, "1.0.0", "still runs 1.0.0")]
	public void DescribesTheUpdate(string state, int minutesAgo, string installed, string expected) =>
		Assert.Contains(expected, Update(state, minutesAgo).Describe(installed, Now));

	[Fact]
	public void OutcomeDisappearsOnceAnotherVersionIsInstalled() {
		Assert.Null(Update("failed", 5).Describe("1.1.0", Now));
		Assert.Null(Update("healthy", 5).Describe("1.2.0", Now));
	}

	private static TrayUpdate Update(string state, int minutesAgo) => new("1.0.0", "1.1.0", state, null, Now.AddMinutes(-minutesAgo));

	private void Checkpoint(string job, int number, string state, DateTimeOffset at, string? error = null) {
		var file = Path.Combine(_stateRoot, "update-checkpoints", job, number.ToString("D12", System.Globalization.CultureInfo.InvariantCulture) + ".json");
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new { oldVersion = "1.0.0", version = "1.1.0", state, errorCode = error }));
		File.SetLastWriteTimeUtc(file, at.UtcDateTime);
	}

	public void Dispose() {
		if (Directory.Exists(_stateRoot)) Directory.Delete(_stateRoot, true);
	}
}