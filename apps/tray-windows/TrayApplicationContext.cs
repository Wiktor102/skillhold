using System.Diagnostics;
using Skillhold.Notifications;

namespace Skillhold.Tray;

internal sealed class TrayApplicationContext : ApplicationContext {
	private readonly TrayPaths _paths;
	private readonly TrayPreferencesStore _preferencesStore;
	private readonly NotifyIcon _notifyIcon;
	private readonly Icon _applicationIcon = LoadApplicationIcon();
	private readonly ToolStripMenuItem _statusItem;
	private readonly ToolStripMenuItem _notificationsItem;
	private readonly AgentStatusReader _statusReader;
	private readonly WindowsToastNotifier _toastNotifier = new();
	private readonly TrayDashboardForm _dashboard;
	private readonly object _brokerGate = new();
	private readonly TrayDeviceDiscovery _deviceDiscovery;
	private TrayDeviceInfo? _device;
	private TrayPreferences _preferences;
	private NotificationBrokerClient? _broker;
	private System.Windows.Forms.Timer? _statusTimer;
	private AgentStatusSnapshot _lastStatus = AgentStatusSnapshot.Error(DateTimeOffset.UtcNow, "Status has not been checked yet.");
	private readonly NativePackageLifecycle _lifecycle = new();
	private readonly string? _agentPath;
	private bool _closing;
	private bool _statusCheckPending;

	public TrayApplicationContext(TrayPaths paths, string? agentPath, bool startup = false) {
		_agentPath = agentPath;
		_paths = paths;
		_deviceDiscovery = new TrayDeviceDiscovery(paths.ConfigPath);
		_preferencesStore = new TrayPreferencesStore(paths.PreferencesPath);
		_statusReader = new AgentStatusReader(paths, agentPath);
		_preferences = _preferencesStore.LoadAsync().GetAwaiter().GetResult();

		_statusItem = new ToolStripMenuItem("Background sync: checking…") {
			Enabled = false,
		};
		_notificationsItem = new ToolStripMenuItem("Shared change notifications") {
			CheckOnClick = true,
			Checked = _preferences.NotificationsEnabled,
		};
		_notificationsItem.Click += async (_, _) => await ToggleNotificationsAsync();
		var openDashboardItem = new ToolStripMenuItem("Open dashboard");
		openDashboardItem.Click += (_, _) => OpenDashboard();
		var openStatusItem = new ToolStripMenuItem("Status and preferences…");
		openStatusItem.Click += (_, _) => ShowDashboard();
		var sessionItem = new ToolStripMenuItem("Start sync for this session");
		sessionItem.Click += async (_, _) => await StartSessionAsync();
		var startupItem = new ToolStripMenuItem("Start at sign-in…");
		startupItem.Click += async (_, _) => await ConfigureStartupAsync();
		var quitItem = new ToolStripMenuItem("Quit tray");
		quitItem.Click += (_, _) => QuitTray();

		var menu = new ContextMenuStrip();
		menu.Items.Add(_statusItem);
		menu.Items.Add(new ToolStripSeparator());
		menu.Items.Add(openDashboardItem);
		menu.Items.Add(openStatusItem);
		menu.Items.Add(_notificationsItem);
		if (_lifecycle.IsPackaged) {
			menu.Items.Add(sessionItem);
			menu.Items.Add(startupItem);
		}
		menu.Items.Add(new ToolStripSeparator());
		menu.Items.Add(quitItem);

		_notifyIcon = new NotifyIcon {
			Icon = _applicationIcon,
			Text = "Skillhold",
			Visible = true,
			ContextMenuStrip = menu,
		};
		_notifyIcon.DoubleClick += (_, _) => ShowDashboard();

		_dashboard = new TrayDashboardForm(OpenDashboard, RefreshStatus, HideDashboard);
		_dashboard.FormClosing += OnDashboardClosing;
		_ = _dashboard.Handle;
		_toastNotifier.Register(argument => {
			if (argument.Split('&', StringSplitOptions.RemoveEmptyEntries)
				.Any(part => part.Equals("action=dashboard", StringComparison.OrdinalIgnoreCase))) {
				UpdateUi(ShowDashboard);
			}
		});
		_dashboard.SetNotificationStatus(_toastNotifier.Status);

		_statusTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
		_statusTimer.Tick += (_, _) => RefreshStatus();
		_statusTimer.Start();
		RefreshStatus();
		ConnectNotifications();
		_dashboard.BeginInvoke(async () => await InitializeAsync(startup));
	}

	private async Task InitializeAsync(bool startup) {
		try {
			// App SDK requires the notification handler and COM registration before
			// retrieving activation arguments, including cold notification launches.
			if (_lifecycle.IsPackaged && _toastNotifier.IsRegistered) {
				startup |= Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs().Kind == Microsoft.Windows.AppLifecycle.ExtendedActivationKind.StartupTask;
			}
			var pairedNow = false;
			var startAtSignIn = false;
			if (!File.Exists(_paths.ConfigPath)) {
				using var setup = new TrayPairingForm(_paths, _lifecycle);
				setup.ShowDialog();
				pairedNow = setup.Paired;
				startAtSignIn = setup.StartAtSignIn;
			}
			if (pairedNow) {
				_dashboard.SetLifecycleStatus(await _lifecycle.CompletePairingAsync(_paths, _agentPath, startAtSignIn));
			} else {
				await _lifecycle.StartEnrolledAgentAsync(_paths, _agentPath);
				await _lifecycle.RefreshAsync();
				_dashboard.SetLifecycleStatus(_lifecycle.Status);
			}
			if (_lifecycle.IsPackaged && !startup) ShowDashboard();
			RefreshStatus();
		} catch (Exception exception) when (exception is InvalidDataException or IOException or InvalidOperationException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException) {
			_dashboard.SetLifecycleStatus($"Background startup needs attention: {exception.Message}");
			ShowDashboard();
		}
	}

	private async Task StartSessionAsync() {
		if (!File.Exists(_paths.ConfigPath)) {
			await InitializeAsync(false);
			return;
		}
		try {
			await _lifecycle.StartEnrolledAgentAsync(_paths, _agentPath, pairedNow: true);
			_dashboard.SetLifecycleStatus($"{_lifecycle.Status} Sync was requested for this session. Closing the tray leaves sync running.");
			RefreshStatus();
		} catch (Exception exception) when (exception is InvalidDataException or IOException or InvalidOperationException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException) {
			_dashboard.SetLifecycleStatus($"Sync could not be started: {exception.Message}");
		}
		ShowDashboard();
	}

	private async Task ConfigureStartupAsync() {
		try {
			await _lifecycle.RequestEnableAsync();
			_dashboard.SetLifecycleStatus(_lifecycle.Status);
			await _lifecycle.StartEnrolledAgentAsync(_paths, _agentPath);
		} catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception or InvalidDataException or IOException or System.Text.Json.JsonException) {
			_dashboard.SetLifecycleStatus($"Startup could not be changed: {exception.Message}");
		}
		ShowDashboard();
	}

	protected override void Dispose(bool disposing) {
		if (disposing) {
			_closing = true;
			_statusTimer?.Stop();
			_statusTimer?.Dispose();
			_statusTimer = null;
			_notifyIcon.Visible = false;
			_notifyIcon.Dispose();
			_applicationIcon.Dispose();
			_dashboard.Dispose();
			_toastNotifier.Dispose();
			_deviceDiscovery.Stop();
			NotificationBrokerClient? broker;
			lock (_brokerGate) {
				broker = _broker;
				_broker = null;
			}
			if (broker is not null) {
				broker.AvailabilityChanged -= OnBrokerAvailabilityChanged;
				broker.DisposeAsync().AsTask().GetAwaiter().GetResult();
			}
		}

		base.Dispose(disposing);
	}

	private void ConnectNotifications() {
		_ = Task.Run(async () => {
			await _deviceDiscovery.TryConnectAsync(async device => {
				var broker = new NotificationBrokerClient(
					device.DeviceId,
					_preferences.InstanceId,
					_preferences.NotificationsEnabled,
					ShowNotification,
					() => _toastNotifier.IsSupported);
				var disposeBroker = false;
				lock (_brokerGate) {
					if (_closing || _broker is not null) {
						disposeBroker = true;
					} else {
						_device = device;
						_broker = broker;
						_broker.AvailabilityChanged += OnBrokerAvailabilityChanged;
						_broker.Start();
					}
				}
				if (disposeBroker) {
					await broker.DisposeAsync();
				}
				return !disposeBroker;
			});
		});
	}

	private bool ShowNotification(NotificationItem item) {
		var result = _toastNotifier.Show(item);
		UpdateUi(() => _dashboard.SetNotificationStatus(_toastNotifier.Status));
		return result;
	}

	private void OnBrokerAvailabilityChanged(object? sender, string message) {
		UpdateUi(() => {
			_dashboard.SetNotificationStatus($"{message} {_toastNotifier.Status}");
			_notifyIcon.Text = LimitTooltip($"Skillhold — {_lastStatus.State}; {message}");
		});
	}

	private async Task ToggleNotificationsAsync() {
		var enabled = _notificationsItem.Checked;
		_preferences = _preferences with { NotificationsEnabled = enabled };
		try {
			await _preferencesStore.SaveAsync(_preferences);
		} catch (IOException ex) {
			MessageBox.Show(
				_dashboard,
				$"Could not save notification preference: {ex.Message}",
				"Skillhold",
				MessageBoxButtons.OK,
				MessageBoxIcon.Warning);
		}

		if (_broker is not null) {
			_broker.SetEnabled(enabled);
		}

		_dashboard.SetNotificationStatus(enabled
			? "Shared change notifications are enabled; conflicts and failures still alert. Windows quiet hours and settings still apply."
			: "Shared change notifications are disabled; conflicts and failures still alert.");
	}

	private void RefreshStatus() {
		if (_statusCheckPending || _closing) {
			return;
		}

		ConnectNotifications();
		_toastNotifier.RefreshSetting();
		_dashboard.SetNotificationStatus(_toastNotifier.Status);
		_statusCheckPending = true;
		_ = Task.Run(async () => {
			try {
				var status = await _statusReader.ReadAsync();
				UpdateUi(() => ApplyStatus(status));
			} finally {
				_statusCheckPending = false;
			}
		});
	}

	private void ApplyStatus(AgentStatusSnapshot status) {
		_lastStatus = status;
		_statusItem.Text = $"Background sync: {status.State}";
		_dashboard.SetAgentStatus(status);
		_notifyIcon.Text = LimitTooltip($"Skillhold — {status.State}");
	}

	private void ShowDashboard() {
		if (_dashboard.IsDisposed) {
			return;
		}

		_toastNotifier.RefreshSetting();
		_dashboard.SetAgentStatus(_lastStatus);
		_dashboard.SetNotificationStatus(_toastNotifier.Status);
		_dashboard.Show();
		_dashboard.WindowState = FormWindowState.Normal;
		_dashboard.BringToFront();
		_dashboard.Activate();
		RefreshStatus();
	}

	private void HideDashboard() {
		_dashboard.Hide();
	}

	private void OnDashboardClosing(object? sender, FormClosingEventArgs args) {
		if (!_closing && args.CloseReason == CloseReason.UserClosing) {
			args.Cancel = true;
			HideDashboard();
		}
	}

	private void OpenDashboard() {
		_ = Task.Run(async () => {
			var device = _device ?? await TrayDeviceInfo.ReadAsync(_paths.ConfigPath);
			if (device is null) {
				UpdateUi(async () => await InitializeAsync(false));
				return;
			}

			try {
				Process.Start(new ProcessStartInfo {
					FileName = device.ServerUri.ToString(),
					UseShellExecute = true,
				});
			} catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException) {
				UpdateUi(() => MessageBox.Show(
					_dashboard,
					$"The dashboard could not be opened: {exception.Message}",
					"Skillhold",
					MessageBoxButtons.OK,
					MessageBoxIcon.Warning));
			}
		});
	}

	private void QuitTray() {
		// The tray is only an interactive notification consumer. Closing it never
		// touches the Task Scheduler task or the background agent process.
		_closing = true;
		ExitThread();
	}

	private void UpdateUi(Action action) {
		if (_closing || _dashboard.IsDisposed) {
			return;
		}

		try {
			if (_dashboard.InvokeRequired) {
				_dashboard.BeginInvoke(action);
			} else {
				action();
			}
		} catch (InvalidOperationException) {
			// The UI is closing.
		}
	}

	private static Icon LoadApplicationIcon() {
		using var stream = typeof(TrayApplicationContext).Assembly
			.GetManifestResourceStream("Skillhold.Tray.Assets.skillhold.ico")
			?? throw new InvalidOperationException("The Skillhold application icon is missing.");
		using var icon = new Icon(stream, SystemInformation.SmallIconSize);
		return (Icon)icon.Clone();
	}

	private static string LimitTooltip(string value) {
		var normalized = value.Replace('\r', ' ').Replace('\n', ' ');
		return normalized.Length <= 63 ? normalized : normalized[..60] + "…";
	}
}