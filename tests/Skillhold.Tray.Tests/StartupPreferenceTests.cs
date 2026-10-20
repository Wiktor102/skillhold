using Skillhold.Tray;

namespace Skillhold.Tray.Tests;

public sealed class StartupPreferenceTests {
	[Theory]
	[InlineData((int)TrayStartupState.Disabled, true, 1, 0)]
	[InlineData((int)TrayStartupState.Enabled, false, 0, 1)]
	[InlineData((int)TrayStartupState.Enabled, true, 0, 0)]
	[InlineData((int)TrayStartupState.Disabled, false, 0, 0)]
	[InlineData((int)TrayStartupState.DisabledByUser, true, 0, 0)]
	[InlineData((int)TrayStartupState.DisabledByPolicy, true, 0, 0)]
	[InlineData((int)TrayStartupState.EnabledByPolicy, false, 0, 0)]
	[InlineData((int)TrayStartupState.Unpackaged, true, 0, 0)]
	[InlineData((int)TrayStartupState.Unpackaged, false, 0, 0)]
	public async Task AppliesOnlyAppControlledStartupAfterPairing(int stateValue, bool selected, int enables, int disables) {
		var state = (TrayStartupState)stateValue;
		var enabled = 0;
		var disabled = 0;
		var launches = 0;
		var result = await TrayStartupPreference.CompletePairingAsync(selected, () => Task.FromResult(state),
			() => { enabled++; state = TrayStartupState.Enabled; return Task.CompletedTask; },
			() => { disabled++; state = TrayStartupState.Disabled; },
			() => { launches++; return Task.CompletedTask; });
		Assert.Equal(enables, enabled);
		Assert.Equal(disables, disabled);
		Assert.Equal(1, launches);
		Assert.StartsWith("Pairing succeeded.", result);
	}

	[Theory]
	[InlineData("read")]
	[InlineData("enable")]
	[InlineData("disable")]
	public async Task StartupFailureStillLaunchesCurrentSession(string failure) {
		var launches = 0;
		var result = await TrayStartupPreference.CompletePairingAsync(failure != "disable",
			() => failure == "read" ? throw new IOException("fixture") : Task.FromResult(failure == "disable" ? TrayStartupState.Enabled : TrayStartupState.Disabled),
			() => throw new IOException("fixture"), () => throw new IOException("fixture"),
			() => { launches++; return Task.CompletedTask; });
		Assert.Equal(1, launches);
		Assert.Contains("Pairing succeeded.", result);
		Assert.Contains("Startup could not be configured.", result);
		Assert.Contains("Windows Settings", result);
	}

	[Fact]
	public async Task LaunchFailurePreservesSuccessfulPairingAndStartupOutcome() {
		var result = await TrayStartupPreference.CompletePairingAsync(false,
			() => Task.FromResult(TrayStartupState.DisabledByUser), () => throw new InvalidOperationException("Unexpected enable"),
			() => throw new InvalidOperationException("Unexpected disable"), () => throw new IOException("fixture"));
		Assert.StartsWith("Pairing succeeded. Sync could not start.", result);
		Assert.Contains("Windows Settings", result);
	}

	[Theory]
	[InlineData("read")]
	[InlineData("enable")]
	[InlineData("cancel")]
	public async Task SuccessfulEnrollmentSurvivesStartupFailure(string failure) {
		var root = Path.Combine(Path.GetTempPath(), $"skillhold-startup-{Guid.NewGuid():N}");
		Directory.CreateDirectory(root);
		try {
			var enrollment = Path.Combine(root, "enrollment.fixture");
			var bytes = new byte[] { 10, 20, 30 };
			var errors = new List<string>();
			var launched = false;
			string? result = null;
			await TrayPairingOperation.RunAsync(async () => {
				await File.WriteAllBytesAsync(enrollment, bytes);
				result = await TrayStartupPreference.CompletePairingAsync(true, () => {
					Assert.True(launched);
					if (failure == "read") throw new IOException("fixture");
					return Task.FromResult(TrayStartupState.Disabled);
				}, () => failure == "cancel" ? throw new OperationCanceledException() : throw new IOException("fixture"),
				() => throw new InvalidOperationException("Unexpected disable"),
				() => { launched = true; return Task.CompletedTask; });
			}, _ => { }, errors.Add, _ => false, CancellationToken.None);
			Assert.Empty(errors);
			Assert.Equal(bytes, await File.ReadAllBytesAsync(enrollment));
			Assert.True(launched);
			Assert.Contains("Pairing succeeded.", result);
			Assert.Contains("Startup could not be configured.", result);
		} finally { Directory.Delete(root, true); }
	}

	[Theory]
	[InlineData((int)TrayStartupState.Disabled, "disabled")]
	[InlineData((int)TrayStartupState.DisabledByUser, "Windows Settings")]
	[InlineData((int)TrayStartupState.DisabledByPolicy, "administrator")]
	public async Task DeniedEnableReportsFreshWindowsState(int finalState, string guidance) {
		var reads = 0;
		var result = await TrayStartupPreference.CompletePairingAsync(true,
			() => Task.FromResult(++reads == 1 ? TrayStartupState.Disabled : (TrayStartupState)finalState),
			() => Task.CompletedTask, () => throw new InvalidOperationException("Unexpected disable"), () => Task.CompletedTask);
		Assert.Equal(2, reads);
		Assert.Contains(guidance, result);
		Assert.DoesNotContain("is enabled", result);
	}

	[Fact]
	public void ChoiceDefaultsAndRestrictionsMatchWindowsState() {
		Assert.True(TrayStartupChoice.From(TrayStartupState.Disabled).Checked);
		Assert.True(TrayStartupChoice.From(TrayStartupState.Disabled).CanChange);
		foreach (var state in new[] { TrayStartupState.DisabledByUser, TrayStartupState.DisabledByPolicy, TrayStartupState.EnabledByPolicy, TrayStartupState.Unpackaged })
			Assert.False(TrayStartupChoice.From(state).CanChange);
		Assert.True(TrayStartupChoice.From(TrayStartupState.EnabledByPolicy).Checked);
		Assert.Contains("administrator", TrayStartupChoice.From(TrayStartupState.DisabledByPolicy).Guidance);
		Assert.Contains("advanced installation", TrayStartupChoice.From(TrayStartupState.Unpackaged).Guidance);
	}
}