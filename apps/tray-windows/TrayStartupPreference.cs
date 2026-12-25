namespace Skillhold.Tray;

internal enum TrayStartupState { Unpackaged, Disabled, Enabled, DisabledByUser, DisabledByPolicy, EnabledByPolicy }

internal sealed record TrayStartupChoice(bool Checked, bool CanChange, string Guidance) {
	public static TrayStartupChoice From(TrayStartupState state) => state switch {
		TrayStartupState.Unpackaged => new(false, false, "Startup is managed by the advanced installation."),
		TrayStartupState.DisabledByUser => new(false, false, "Start at sign-in is turned off in Windows. Turn on Skillhold in Windows Settings > Apps > Startup."),
		TrayStartupState.DisabledByPolicy => new(false, false, "Your administrator turned off start at sign-in."),
		TrayStartupState.EnabledByPolicy => new(true, false, "Your administrator turned on start at sign-in."),
		_ => new(true, true, "Sync starts by itself when you sign in to Windows."),
	};
}

// The native adapter supplies Windows operations; this shared path also runs in
// portable tests. Re-read after approval because Settings or policy may change.
internal static class TrayStartupPreference {
	public static async Task<string> CompletePairingAsync(bool selected, Func<Task<TrayStartupState>> read,
		Func<Task> enable, Action disable, Func<Task> startSession) {
		string session;
		try {
			await startSession();
			session = "Sync is starting.";
		} catch (Exception exception) when (IsOperationalFailure(exception)) {
			session = "Sync could not start. Select Start sync to try again.";
		}
		string startup;
		try {
			var state = await read();
			if (selected && state == TrayStartupState.Disabled) { await enable(); state = await read(); } else if (!selected && state == TrayStartupState.Enabled) { disable(); state = await read(); }
			startup = state == TrayStartupState.Disabled
				? "Start at sign-in is off. You can turn it on below."
				: TrayStartupChoice.From(state).Guidance;
		} catch (Exception exception) when (IsOperationalFailure(exception)) {
			startup = "Start at sign-in could not be set. Try again below, or check Windows Settings > Apps > Startup.";
		}
		return $"{session} {startup}";
	}

	public static bool IsOperationalFailure(Exception exception) => exception is IOException or InvalidDataException or InvalidOperationException
		or OperationCanceledException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception
		or System.Text.Json.JsonException or System.Security.SecurityException;
}