using System.Diagnostics;
using Skillhold.Notifications;

namespace Skillhold.Tray;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly TrayPaths _paths;
    private readonly TrayPreferencesStore _preferencesStore;
    private readonly NotifyIcon _notifyIcon;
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
    private bool _closing;
    private bool _statusCheckPending;

    public TrayApplicationContext(TrayPaths paths, string? agentPath)
    {
        _paths = paths;
        _deviceDiscovery = new TrayDeviceDiscovery(paths.ConfigPath);
        _preferencesStore = new TrayPreferencesStore(paths.PreferencesPath);
        _statusReader = new AgentStatusReader(paths, agentPath);
        _preferences = _preferencesStore.LoadAsync().GetAwaiter().GetResult();

        _statusItem = new ToolStripMenuItem("Background sync: checking…")
        {
            Enabled = false,
        };
        _notificationsItem = new ToolStripMenuItem("Shared change notifications")
        {
            CheckOnClick = true,
            Checked = _preferences.NotificationsEnabled,
        };
        _notificationsItem.Click += async (_, _) => await ToggleNotificationsAsync();
        var openDashboardItem = new ToolStripMenuItem("Open dashboard");
        openDashboardItem.Click += (_, _) => OpenDashboard();
        var openStatusItem = new ToolStripMenuItem("Status and preferences…");
        openStatusItem.Click += (_, _) => ShowDashboard();
        var quitItem = new ToolStripMenuItem("Quit tray");
        quitItem.Click += (_, _) => QuitTray();

        var menu = new ContextMenuStrip();
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(openDashboardItem);
        menu.Items.Add(openStatusItem);
        menu.Items.Add(_notificationsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(quitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Skillhold",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowDashboard();

        _dashboard = new TrayDashboardForm(OpenDashboard, RefreshStatus, HideDashboard);
        _dashboard.FormClosing += OnDashboardClosing;
        _toastNotifier.Register(argument =>
        {
            if (argument.Split('&', StringSplitOptions.RemoveEmptyEntries)
                .Any(part => part.Equals("action=dashboard", StringComparison.OrdinalIgnoreCase)))
            {
                UpdateUi(ShowDashboard);
            }
        });
        _dashboard.SetNotificationStatus(_toastNotifier.Status);

        _statusTimer = new System.Windows.Forms.Timer { Interval = 30_000 };
        _statusTimer.Tick += (_, _) => RefreshStatus();
        _statusTimer.Start();
        RefreshStatus();
        ConnectNotifications();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closing = true;
            _statusTimer?.Stop();
            _statusTimer?.Dispose();
            _statusTimer = null;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _dashboard.Dispose();
            _toastNotifier.Dispose();
            _deviceDiscovery.Stop();
            NotificationBrokerClient? broker;
            lock (_brokerGate)
            {
                broker = _broker;
                _broker = null;
            }
            if (broker is not null)
            {
                broker.AvailabilityChanged -= OnBrokerAvailabilityChanged;
                broker.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        base.Dispose(disposing);
    }

    private void ConnectNotifications()
    {
        _ = Task.Run(async () =>
        {
            await _deviceDiscovery.TryConnectAsync(async device =>
            {
                var broker = new NotificationBrokerClient(
                    device.DeviceId,
                    _preferences.InstanceId,
                    _preferences.NotificationCursor,
                    _preferences.NotificationsEnabled,
                    ShowNotification,
                    AdvanceCursorAsync,
                    () => _toastNotifier.IsSupported);
                var disposeBroker = false;
                lock (_brokerGate)
                {
                    if (_closing || _broker is not null)
                    {
                        disposeBroker = true;
                    }
                    else
                    {
                        _device = device;
                        _broker = broker;
                        _broker.AvailabilityChanged += OnBrokerAvailabilityChanged;
                        _broker.Start();
                    }
                }
                if (disposeBroker)
                {
                    await broker.DisposeAsync();
                }
                return !disposeBroker;
            });
        });
    }

    private bool ShowNotification(NotificationItem item)
    {
        var result = _toastNotifier.Show(item);
        UpdateUi(() => _dashboard.SetNotificationStatus(_toastNotifier.Status));
        return result;
    }

    private async Task AdvanceCursorAsync(TrayNotificationCursor cursor)
    {
        _preferences = _preferences with { NotificationCursor = cursor.Sequence };
        try
        {
            await _preferencesStore.SaveAsync(_preferences);
        }
        catch (IOException)
        {
            // The broker owns its acknowledged cursor. A local cursor write failure
            // may replay one batch, which event ID de-duplication handles safely.
        }
    }

    private void OnBrokerAvailabilityChanged(object? sender, string message)
    {
        UpdateUi(() =>
        {
            _dashboard.SetNotificationStatus($"{message} {_toastNotifier.Status}");
            _notifyIcon.Text = LimitTooltip($"Skillhold — {_lastStatus.State}; {message}");
        });
    }

    private async Task ToggleNotificationsAsync()
    {
        var enabled = _notificationsItem.Checked;
        _preferences = _preferences with { NotificationsEnabled = enabled };
        try
        {
            await _preferencesStore.SaveAsync(_preferences);
        }
        catch (IOException ex)
        {
            MessageBox.Show(
                _dashboard,
                $"Could not save notification preference: {ex.Message}",
                "Skillhold",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }

        if (_broker is not null)
        {
            _broker.SetEnabled(enabled);
        }

        _dashboard.SetNotificationStatus(enabled
            ? "Shared change notifications are enabled; conflicts and failures still alert. Windows quiet hours and settings still apply."
            : "Shared change notifications are disabled; conflicts and failures still alert.");
    }

    private void RefreshStatus()
    {
        if (_statusCheckPending || _closing)
        {
            return;
        }

        ConnectNotifications();
        _toastNotifier.RefreshSetting();
        _dashboard.SetNotificationStatus(_toastNotifier.Status);
        _statusCheckPending = true;
        _ = Task.Run(async () =>
        {
            try
            {
                var status = await _statusReader.ReadAsync();
                UpdateUi(() => ApplyStatus(status));
            }
            finally
            {
                _statusCheckPending = false;
            }
        });
    }

    private void ApplyStatus(AgentStatusSnapshot status)
    {
        _lastStatus = status;
        _statusItem.Text = $"Background sync: {status.State}";
        _dashboard.SetAgentStatus(status);
        _notifyIcon.Text = LimitTooltip($"Skillhold — {status.State}");
    }

    private void ShowDashboard()
    {
        if (_dashboard.IsDisposed)
        {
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

    private void HideDashboard()
    {
        _dashboard.Hide();
    }

    private void OnDashboardClosing(object? sender, FormClosingEventArgs args)
    {
        if (!_closing && args.CloseReason == CloseReason.UserClosing)
        {
            args.Cancel = true;
            HideDashboard();
        }
    }

    private void OpenDashboard()
    {
        _ = Task.Run(async () =>
        {
            var device = _device ?? await TrayDeviceInfo.ReadAsync(_paths.ConfigPath);
            if (device is null)
            {
                UpdateUi(() => MessageBox.Show(
                    _dashboard,
                    "Pair this computer before opening the Skillhold dashboard.",
                    "Skillhold",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information));
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = device.ServerUri.ToString(),
                    UseShellExecute = true,
                });
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                UpdateUi(() => MessageBox.Show(
                    _dashboard,
                    $"The dashboard could not be opened: {exception.Message}",
                    "Skillhold",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning));
            }
        });
    }

    private void QuitTray()
    {
        // The tray is only an interactive notification consumer. Closing it never
        // touches the Task Scheduler task or the background agent process.
        _closing = true;
        ExitThread();
    }

    private void UpdateUi(Action action)
    {
        if (_closing || _dashboard.IsDisposed)
        {
            return;
        }

        try
        {
            if (_dashboard.InvokeRequired)
            {
                _dashboard.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
        catch (InvalidOperationException)
        {
            // The UI is closing.
        }
    }

    private static string LimitTooltip(string value)
    {
        var normalized = value.Replace('\r', ' ').Replace('\n', ' ');
        return normalized.Length <= 63 ? normalized : normalized[..60] + "…";
    }
}
