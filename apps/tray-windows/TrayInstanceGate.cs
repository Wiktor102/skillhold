using System.Diagnostics;

namespace Skillhold.Tray;

// Serializes AppInstance selection/redirection with shutdown. The user-local
// file contains no data and the OS releases its exclusive handle after a crash.
internal sealed class TrayInstanceGate : IDisposable {
	private readonly FileStream stream;
	private TrayInstanceGate(FileStream stream) => this.stream = stream;

	public static async Task<TrayInstanceGate> AcquireAsync(string path, TimeSpan? timeout = null,
		CancellationToken cancellationToken = default) {
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		var elapsed = Stopwatch.StartNew();
		while (true) {
			cancellationToken.ThrowIfCancellationRequested();
			try {
				return new(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
			} catch (IOException) {
				if (elapsed.Elapsed >= (timeout ?? TimeSpan.FromSeconds(20)))
					throw new InvalidOperationException("The tray is still starting or closing. Wait for it to finish, then start Skillhold again.");
				await Task.Delay(25, cancellationToken);
			}
		}
	}

	public void Dispose() => stream.Dispose();
}