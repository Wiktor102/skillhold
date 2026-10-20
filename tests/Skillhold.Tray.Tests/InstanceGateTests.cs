using Skillhold.Tray;

namespace Skillhold.Tray.Tests;

public sealed class InstanceGateTests {
	[Fact]
	public async Task RelaunchWaitsForShutdownAndCanAcquireAfterOwnerReleases() {
		var root = Path.Combine(Path.GetTempPath(), "skillhold-instance-" + Guid.NewGuid().ToString("N"));
		var path = Path.Combine(root, "owner.lock");
		try {
			var owner = await TrayInstanceGate.AcquireAsync(path);
			Task<TrayInstanceGate> relaunch;
			try {
				relaunch = TrayInstanceGate.AcquireAsync(path);
				await Task.Delay(75);
				Assert.False(relaunch.IsCompleted);
			} finally { owner.Dispose(); }
			using var nextOwner = await relaunch.WaitAsync(TimeSpan.FromSeconds(5));
			Assert.Equal(0, new FileInfo(path).Length);
		} finally { Directory.Delete(root, recursive: true); }
	}

	[Fact]
	public async Task BusyOwnerHasBoundedRetryAndCancellation() {
		var root = Path.Combine(Path.GetTempPath(), "skillhold-instance-" + Guid.NewGuid().ToString("N"));
		var path = Path.Combine(root, "owner.lock");
		try {
			using var owner = await TrayInstanceGate.AcquireAsync(path);
			await Assert.ThrowsAsync<InvalidOperationException>(() => TrayInstanceGate.AcquireAsync(path, TimeSpan.FromMilliseconds(50)));
			using var stopping = new CancellationTokenSource();
			var waiting = TrayInstanceGate.AcquireAsync(path, cancellationToken: stopping.Token);
			await stopping.CancelAsync();
			await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
		} finally { Directory.Delete(root, recursive: true); }
	}
}