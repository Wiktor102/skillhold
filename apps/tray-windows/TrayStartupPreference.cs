namespace Skillhold.Tray;

internal enum TrayStartupState { Unpackaged, Disabled, Enabled, DisabledByUser, DisabledByPolicy, EnabledByPolicy }

internal sealed record TrayStartupChoice(bool Checked, bool CanChange, string Guidance) {
	public static TrayStartupChoice From(TrayStartupState state) => state switch {
		TrayStartupState.Unpackaged => new(false, false, "Startup is managed by the advanced installation."),
		TrayStartupState.DisabledByUser => new(false, false, "Start at sign-in is disabled. Enable Skillhold in Windows Settings > Apps > Startup."),
		TrayStartupState.DisabledByPolicy => new(false, false, "Start at sign-in is disabled by your administrator. Contact your administrator to change it."),
		TrayStartupState.EnabledByPolicy => new(true, false, "Start at sign-in is enabled by your administrator. Contact your administrator to change it."),
		TrayStartupState.Enabled => new(true, true, "Start at sign-in is enabled."),
		_ => new(true, true, "Start background sync automatically when you sign in. Pairing starts sync for this session either way."),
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
			session = "Sync was requested for this session.";
		} catch (Exception exception) when (IsOperationalFailure(exception)) {
			session = "Sync could not start. Retry from the tray menu.";
		}
		string startup;
		try {
			var state = await read();
			if (selected && state == TrayStartupState.Disabled) { await enable(); state = await read(); } else if (!selected && state == TrayStartupState.Enabled) { disable(); state = await read(); }
			startup = state == TrayStartupState.Disabled
				? "Start at sign-in is disabled. Use Start at sign-in in the tray menu to enable it."
				: TrayStartupChoice.From(state).Guidance;
		} catch (Exception exception) when (IsOperationalFailure(exception)) {
			startup = "Startup could not be configured. Check Windows Settings > Apps > Startup or retry from the tray menu.";
		}
		return $"Pairing succeeded. {session} {startup}";
	}

	public static bool IsOperationalFailure(Exception exception) => exception is IOException or InvalidDataException or InvalidOperationException
		or OperationCanceledException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception
		or System.Text.Json.JsonException or System.Security.SecurityException;
}