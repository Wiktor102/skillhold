using System.Runtime.InteropServices;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Skillhold.Notifications;

namespace Skillhold.Tray;

internal sealed class WindowsToastNotifier : IDisposable {
	private Windows.Foundation.TypedEventHandler<AppNotificationManager, AppNotificationActivatedEventArgs>? _activationHandler;
	private bool _registered;
	private bool _disposed;

	public bool IsSupported { get; private set; }

	public bool IsRegistered => _registered;

	/// <summary>Why Windows shows no notifications, or null when it does.</summary>
	public string? Problem { get; private set; } = "Notifications are not available yet.";

	public void Register(Action<string>? activationHandler = null) {
		if (_registered || _disposed) {
			return;
		}

		try {
			if (!AppNotificationManager.IsSupported()) {
				Problem = "Windows does not support notifications on this computer.";
				return;
			}

			if (activationHandler is not null) {
				_activationHandler = (_, args) => activationHandler(args.Argument);
				AppNotificationManager.Default.NotificationInvoked += _activationHandler;
			}

			// Register before the first Show call. For unpackaged desktop apps the
			// Windows App SDK registers the COM activation server for this process.
			AppNotificationManager.Default.Register();
			_registered = true;
			ReadSetting();
		} catch (Exception exception) when (exception is COMException or InvalidOperationException or TypeInitializationException or DllNotFoundException or BadImageFormatException or PlatformNotSupportedException) {
			Problem = $"Notifications could not be set up. {exception.Message}";
			IsSupported = false;
		}
	}

	public bool Show(NotificationItem item) {
		if (_disposed || !_registered || !IsSupported) {
			return false;
		}

		try {
			var builder = new AppNotificationBuilder()
				.AddArgument("action", "dashboard")
				.AddArgument("kind", item.Kind.ToString())
				.AddArgument("sequence", item.LastSequence.ToString(System.Globalization.CultureInfo.InvariantCulture))
				.AddText(item.Title)
				.AddText(TrayNotificationText.BuildBody(item));
			var notification = builder.BuildNotification();
			notification.Group = "skillhold";
			notification.Tag = $"{item.Kind}-{item.LastSequence}";
			AppNotificationManager.Default.Show(notification);
			if (notification.Id == 0) {
				Problem = "Windows did not show the last notification.";
				return false;
			}

			return true;
		} catch (Exception exception) when (exception is COMException or InvalidOperationException or DllNotFoundException or BadImageFormatException or PlatformNotSupportedException) {
			Problem = $"Windows did not show the last notification. {exception.Message}";
			return false;
		}
	}

	public void RefreshSetting() {
		if (!_registered) {
			return;
		}

		try {
			ReadSetting();
		} catch (Exception exception) when (exception is COMException or InvalidOperationException or TypeInitializationException or DllNotFoundException or BadImageFormatException or PlatformNotSupportedException) {
			IsSupported = false;
			Problem = $"Windows notification settings could not be read. {exception.Message}";
		}
	}

	private void ReadSetting() {
		var setting = AppNotificationManager.Default.Setting;
		IsSupported = setting == AppNotificationSetting.Enabled;
		Problem = setting switch {
			AppNotificationSetting.Enabled => null,
			AppNotificationSetting.DisabledForUser => "All notifications are turned off in Windows.",
			AppNotificationSetting.DisabledByGroupPolicy => "Your administrator turned off notifications.",
			_ => "Skillhold notifications are turned off in Windows."
		};
	}

	public void DetachActivationHandler() {
		if (_activationHandler is null) return;
		AppNotificationManager.Default.NotificationInvoked -= _activationHandler;
		_activationHandler = null;
	}

	public void Dispose() {
		if (_disposed) {
			return;
		}

		_disposed = true;
		DetachActivationHandler();
		if (_registered) {
			try {
				AppNotificationManager.Default.Unregister();
			} catch (COMException) {
				// A session ending or a runtime update can make unregister fail.
			}
		}
	}
}