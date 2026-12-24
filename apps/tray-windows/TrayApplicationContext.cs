using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Skillhold.Notifications;

namespace Skillhold.Tray;

internal sealed class TrayApplicationContext : IAsyncDisposable {
	private readonly TrayPaths _paths;
	private readonly string? _agentPath;
	private readonly WindowsToastNotifier _notifier;
	private readonly NativePackageLifecycle _lifecycle = new();
	private readonly TrayPreferencesStore _preferencesStore;
	private readonly AgentStatusReader _reader;
	private readonly TrayDeviceDiscovery _discovery;
	private readonly DispatcherQueue _queue = DispatcherQueue.GetForCurrentThread();
	private readonly TrayDashboardForm _status;
	private readonly TrayPairingForm _pairing;
	private readonly NativeTray _tray;
	private readonly DispatcherQueueTimer _timer;
	private readonly Func<Task> _quit;
	private readonly AgentRestart _restart = new();
	private readonly CancellationTokenSource _stopping = new();
	private TrayPreferences _preferences = null!;
	private NotificationBrokerClient? _broker;
	private Task? _refresh;
	private Task? _session;
	private bool _connecting;
	private bool _initialized;
	private readonly Queue<uint> _pendingCommands = new();
	public bool Closing { get; private set; }
	public TrayApplicationContext(TrayPaths paths, string? agentPath, WindowsToastNotifier notifier, string identity, Func<Task> quit) {
		_paths = paths; _agentPath = agentPath; _notifier = notifier; _quit = quit;
		_preferencesStore = new(paths.PreferencesPath);
		_reader = new(paths, agentPath); _discovery = new(paths.ConfigPath);
		_status = new(this); _pairing = new(paths, _lifecycle, this);
		_tray = new NativeTray(Command, message => _status.SetNotificationStatus(message), identity);
		_timer = _queue.CreateTimer(); _timer.Interval = TimeSpan.FromSeconds(30);
		_timer.Tick += TimerTick;
	}
	public async Task InitializeAsync(bool startHidden, bool requestForeground) {
		_preferences = await _preferencesStore.LoadAsync();
		_status.SetNotifications(_preferences.NotificationsEnabled);
		_timer.Start();
		if (!File.Exists(_paths.ConfigPath)) {
			_pairing.ShowRetained();
			await _pairing.InitializeAsync();
		} else {
			// Present Status for the notification click before waiting for agent startup.
			if (requestForeground) _status.ShowRetained(requestForeground: true);
			// Automatic launch honors startup state; explicit session actions do not depend on it.
			try { if (await _lifecycle.StartEnrolledAgentAsync(_paths, _agentPath)) _restart.Started(DateTimeOffset.UtcNow); } catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) { ShowMessage("Automatic session startup needs attention. Start sync for this session can be used independently of startup settings. " + exception.Message); }
			if (!startHidden && !requestForeground) _status.ShowRetained();
		}
		await RefreshAsync();
		_initialized = true;
		while (_pendingCommands.TryDequeue(out var command)) Command(command);
	}
	private async void TimerTick(DispatcherQueueTimer sender, object args) => await RefreshAsync();
	private async void Command(uint id) {
		if (Closing) return;
		if (!_initialized) { if (_pendingCommands.Count < 32) _pendingCommands.Enqueue(id); return; }
		switch (id) {
			case 1: ShowStatus(); break;
			case 2: OpenDashboard(); break;
			case 3: await StartSessionAsync(); break;
			case 4: await _quit(); break;
		}
	}
	public void ShowStatus() {
		if (Closing) return;
		if (!File.Exists(_paths.ConfigPath)) _pairing.ShowRetained(); else _status.ShowRetained();
	}
	public void ShowMessage(string message) { _status.SetLifecycleStatus(message); _status.ShowRetained(); }
	public async Task PairingCompletedAsync(bool startup) {
		if (Closing) return;
		string result;
		try { result = await _lifecycle.CompletePairingAsync(_paths, _agentPath, startup, StartSessionCoreAsync); } catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) { result = "Pairing succeeded. Session sync or startup needs attention. " + exception.Message; }
		if (Closing) return;
		await RefreshAsync();
		_status.SetLifecycleStatus(result);
		_status.ShowRetained();
	}
	private Task StartSessionCoreAsync() => _session is { IsCompleted: false } ? _session : _session = StartAgentAsync();
	private async Task StartAgentAsync() {
		try { if (await _lifecycle.StartEnrolledAgentAsync(_paths, _agentPath, pairedNow: true)) _restart.Started(DateTimeOffset.UtcNow); } catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) {
			_status.SetLifecycleStatus("Sync could not start. Use Start sync for this session to retry. " + exception.Message);
			throw;
		}
	}
	public async Task StartSessionAsync() {
		if (Closing) return;
		if (!File.Exists(_paths.ConfigPath)) { _pairing.ShowRetained(); return; }
		if (_session?.IsFaulted == true || _session?.IsCanceled == true) _session = null;
		try { await StartSessionCoreAsync(); _status.SetLifecycleStatus("Sync was requested for this session. Closing the tray leaves sync running."); } catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) { }
		_status.ShowRetained();
		await RefreshAsync();
	}
	public async Task SetStartupAsync(bool enabled) {
		try {
			await _lifecycle.SetStartupAsync(enabled);
		} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) {
			_status.SetLifecycleStatus("Startup could not be changed. Check Windows Settings > Apps > Startup. " + exception.Message);
		} finally { await ReadStartupAsync(); }
	}
	private async Task ReadStartupAsync() {
		try { _status.SetStartup(await _lifecycle.ReadStartupAsync()); } catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) { _status.SetStartupUnavailable(); }
	}
	public async Task SetNotificationsAsync(bool enabled) {
		var next = _preferences with { NotificationsEnabled = enabled };
		try {
			await _preferencesStore.SaveAsync(next); _preferences = next;
			_broker?.SetEnabled(enabled);
		} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) {
			_status.SetNotifications(_preferences.NotificationsEnabled);
			_status.SetNotificationStatus("The notification preference could not be saved. " + exception.Message);
		}
	}
	public Task RefreshAsync() {
		if (Closing) return Task.CompletedTask;
		return _refresh is { IsCompleted: false } ? _refresh : _refresh = RefreshCoreAsync();
	}
	private async Task RefreshCoreAsync() {
		try {
			var snapshot = await _reader.ReadAsync();
			if (Closing) return;
			_status.SetAgentStatus(snapshot);
			var update = TrayUpdate.Read(_paths.StateRoot);
			var isUpdaterRunning = TrayUpdate.IsUpdaterRunning(_paths.StateRoot, update);
			_status.SetUpdateStatus(update?.Describe(_reader.InstalledVersion, isUpdaterRunning, snapshot.IsRunning));
			_tray.SetTip(isUpdaterRunning && update is not null ? $"Skillhold: updating to {update.Version}" : "Skillhold");
			if (_restart.TryBegin(snapshot, isUpdaterRunning)) await RestartAgentAsync();
			_notifier.RefreshSetting(); _status.SetNotificationStatus(_notifier.Status);
			await ReadStartupAsync();
			await ConnectAsync();
		} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) {
			if (!Closing) _status.SetLifecycleStatus("Status could not be refreshed. " + exception.Message);
		}
	}
	private async Task RestartAgentAsync() {
		// StartAgentAsync shows its own failures, and the next attempt waits longer.
		try {
			await StartSessionCoreAsync();
			_status.SetLifecycleStatus("Background sync had stopped, so Skillhold started it again.");
		} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) { }
	}
	private async Task ConnectAsync() {
		if (_broker is not null || _connecting || Closing) return;
		_connecting = true;
		try {
			await _discovery.TryConnectAsync(device => {
				if (Closing || _broker is not null) return Task.FromResult(false);
				_broker = new NotificationBrokerClient(device.DeviceId, _preferences.InstanceId, _preferences.NotificationsEnabled,
					ShowNotification, () => !Closing && _notifier.IsSupported);
				_broker.AvailabilityChanged += BrokerAvailability;
				_broker.Start();
				return Task.FromResult(true);
			});
		} finally { _connecting = false; }
	}
	private bool ShowNotification(NotificationItem item) {
		// The broker's synchronous callback returns only after Show assigns an ID.
		// Quit awaits the broker asynchronously, leaving this dispatcher free.
		if (Closing) return false;
		var accepted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		if (!_queue.TryEnqueue(() => {
			if (Closing || accepted.Task.IsCompleted) { accepted.TrySetResult(false); return; }
			accepted.TrySetResult(_notifier.Show(item));
		})) return false;
		try { return accepted.Task.WaitAsync(TimeSpan.FromSeconds(5), _stopping.Token).GetAwaiter().GetResult(); } catch (Exception exception) when (exception is TimeoutException or OperationCanceledException) { accepted.TrySetResult(false); return false; }
	}
	private void BrokerAvailability(object? sender, string message) => _queue.TryEnqueue(() => { if (!Closing) _status.SetNotificationStatus(message + " " + _notifier.Status); });
	public async void OpenDashboard() {
		try {
			var device = await TrayDeviceInfo.ReadAsync(_paths.ConfigPath);
			if (Closing) return;
			if (device is null) { _pairing.ShowRetained(); return; }
			Process.Start(new ProcessStartInfo(device.ServerUri.AbsoluteUri) { UseShellExecute = true });
		} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) { ShowMessage("The dashboard could not be opened. " + exception.Message); }
	}
	public async ValueTask DisposeAsync() {
		if (Closing) return;
		Closing = true; _stopping.Cancel(); _pairing.CancelAttempt();
		_timer.Stop(); _timer.Tick -= TimerTick; _tray.Dispose(); _discovery.Stop();
		await _pairing.DisposeAsync();
		if (_refresh is not null) await _refresh;
		if (_broker is not null) { _broker.AvailabilityChanged -= BrokerAvailability; await _broker.DisposeAsync(); }
		_pairing.Close(); _status.Close(); _stopping.Dispose();
	}
}