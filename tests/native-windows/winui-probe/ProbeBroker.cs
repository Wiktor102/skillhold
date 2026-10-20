using System.IO.Pipes;

namespace Skillhold.WinUiProbe;

// Synthetic, current-user-only lifetime experiment. Never connects to the agent.
internal sealed class ProbeBroker : IAsyncDisposable {
	private readonly CancellationTokenSource _stop = new();
	private readonly Task _loop;
	public ProbeBroker(string key) => _loop = ServeAsync("Skillhold.WinUiProbe." + key);
	private async Task ServeAsync(string name) {
		try {
			while (!_stop.IsCancellationRequested) {
				await using var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1,
					PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
				await pipe.WaitForConnectionAsync(_stop.Token);
				await pipe.WriteAsync("synthetic-probe-owner\n"u8.ToArray(), _stop.Token);
			}
		} catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
	}
	public async ValueTask DisposeAsync() {
		await _stop.CancelAsync();
		await _loop;
		_stop.Dispose();
	}
}