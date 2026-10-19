namespace Skillhold.Tray.Tests;

public sealed class PairingOperationTests {
	[Fact]
	public async Task InvalidServerEntryIsShownAndControlsCanRetry() {
		var busy = new List<bool>();
		var errors = new List<string>();
		await TrayPairingOperation.RunAsync(async () => {
			await Task.Yield();
			TrayEnrollmentSafety.ValidateServer("http://fixture.invalid", false);
		}, busy.Add, errors.Add, _ => false, CancellationToken.None);
		Assert.Equal([true, false], busy);
		Assert.Contains("HTTPS", Assert.Single(errors));
	}

	[Fact]
	public async Task RequestTimeoutIsRetryableAndResetsControls() {
		var busy = new List<bool>();
		var errors = new List<string>();
		await TrayPairingOperation.RunAsync(() => Task.FromException(new TaskCanceledException("synthetic HttpClient timeout")),
			busy.Add, errors.Add, _ => false, CancellationToken.None);
		Assert.Equal([true, false], busy);
		Assert.Contains("timed out", Assert.Single(errors));
		Assert.Contains("try again", errors[0]);
	}

	[Fact]
	public async Task FormClosingCancellationIsSilentAndResetsControls() {
		using var closing = new CancellationTokenSource();
		var busy = new List<bool>();
		var errors = new List<string>();
		await TrayPairingOperation.RunAsync(async () => {
			await closing.CancelAsync();
			closing.Token.ThrowIfCancellationRequested();
		}, busy.Add, errors.Add, _ => false, closing.Token);
		Assert.Equal([true, false], busy);
		Assert.Empty(errors);
	}

	[Fact]
	public async Task SuccessfulRetryAfterTimeoutRunsAndRestoresControls() {
		var busy = new List<bool>();
		var errors = new List<string>();
		var complete = false;
		await TrayPairingOperation.RunAsync(() => Task.FromException(new OperationCanceledException()), busy.Add, errors.Add, _ => false, CancellationToken.None);
		await TrayPairingOperation.RunAsync(() => { complete = true; return Task.CompletedTask; }, busy.Add, errors.Add, _ => false, CancellationToken.None);
		Assert.True(complete);
		Assert.Equal([true, false, true, false], busy);
		Assert.Single(errors);
	}
}