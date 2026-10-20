namespace Skillhold.Tray;

// Shared by the real setup handler and portable tests. This owns the asynchronous
// failure boundary and resets setup controls after every operation outcome.
internal static class TrayPairingOperation {
	public static async Task RunAsync(Func<Task> operation,
		Action<bool> setBusy, Action<string> showError, Func<Exception, bool> isApiFailure, CancellationToken closing) {
		setBusy(true);
		try {
			await operation();
		} catch (OperationCanceledException) when (closing.IsCancellationRequested) {
			// Closing setup is a user cancellation, not a request failure.
		} catch (OperationCanceledException) {
			showError("The server request timed out. Check the server address and connection, then try again.");
		} catch (Exception exception) when (exception is InvalidDataException or IOException or HttpRequestException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException || isApiFailure(exception)) {
			showError(exception.Message);
		} finally {
			setBusy(false);
		}
	}
}