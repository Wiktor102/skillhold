using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace Skillhold.WinUiProbe;

public sealed partial class App : Application, IAsyncDisposable {
	private DispatcherQueue _queue = null!;
	private AppInstance? _instance;
	private ProbeWindow? _pairing;
	private ProbeWindow? _status;
	private NativeTray? _tray;
	private bool _registered;
	private Task? _quitTask;
	private ProbeBroker? _broker;
	private readonly List<string> _events = [];
	private readonly Queue<string> _pending = new();
	public bool Quitting { get; private set; }
	public App() => InitializeComponent();

	protected override async void OnLaunched(LaunchActivatedEventArgs args) {
		_queue = DispatcherQueue.GetForCurrentThread();
		try {
			// Registration order also applies to redirected/cold notification launches.
			AppNotificationManager.Default.NotificationInvoked += NotificationInvoked;
			AppNotificationManager.Default.Register();
			_registered = true;
			var current = AppInstance.GetCurrent();
			current.Activated += Activated;
			var activation = current.GetActivatedEventArgs();
			var sid = WindowsIdentity.GetCurrent().User?.Value
				?? throw new InvalidOperationException("No current-user SID.");
			var identity = sid + "|" + Path.GetFullPath(Environment.ProcessPath!);
			var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
			_instance = AppInstance.FindOrRegisterForKey("Skillhold.WinUiProbe." + key);
			if (!_instance.IsCurrent) {
				// Await with a running dispatcher. Never synchronously wait on this STA.
				await _instance.RedirectActivationToAsync(activation);
				AppNotificationManager.Default.NotificationInvoked -= NotificationInvoked;
				// Secondary exit does not remove the primary's COM registration.
				Exit();
				return;
			}
			_broker = new ProbeBroker(key);
			_pairing = new ProbeWindow(this, true);
			_status = new ProbeWindow(this, false);
			// Both HWNDs remain alive while hidden. Separate invisible native HWND
			// receives broadcasts even when both XAML windows are hidden.
			_tray = new NativeTray(command => _queue.TryEnqueue(() => Command(command)), Record);
			Record($"owner PID={Environment.ProcessId}; UI thread={Environment.CurrentManagedThreadId}; broker owners=1 (synthetic pipe)");
			Route(activation.Kind.ToString());
			while (_pending.TryDequeue(out var pending)) Route(pending);
		} catch (Exception exception) {
			// No arguments, paths, credentials or exception messages in diagnostics.
			Record("initialization failed: " + exception.GetType().Name);
			if (_status is null) _status = new ProbeWindow(this, false);
			Show(false);
		}
	}
	private void Activated(object? sender, AppActivationArguments args) =>
		_queue.TryEnqueue(() => Route("redirected " + args.Kind));
	private void NotificationInvoked(AppNotificationManager sender, AppNotificationActivatedEventArgs args) =>
		_queue.TryEnqueue(() => Route("notification callback"));
	private void Route(string kind) {
		if (Quitting) return;
		if (_pairing is null || _status is null) { _pending.Enqueue(kind); return; }
		Record("activation: " + kind);
		Show(false);
	}
	public void Show(bool pairing) {
		var window = pairing ? _pairing : _status;
		window?.AppWindow.Show();
		window?.Activate();
		Record(pairing ? "pairing shown" : "status shown");
	}
	public void Record(string value) {
		_events.Add($"{DateTimeOffset.Now:HH:mm:ss} {value}");
		if (_events.Count > 24) _events.RemoveAt(0);
		var text = string.Join(Environment.NewLine, _events);
		_pairing?.Update(text);
		_status?.Update(text);
	}
	private void Command(uint id) {
		if (Quitting) return;
		switch (id) {
			case 1: Show(false); break;
			case 2: Show(true); break;
			case 3: Toast(); break;
			case 4: Quit(); break;
		}
	}
	public void Toast() {
		try {
			var notification = new AppNotificationBuilder().AddArgument("action", "probe")
				.AddText("Skillhold WinUI probe").AddText("Synthetic activation test. Click to reopen status.").BuildNotification();
			AppNotificationManager.Default.Show(notification);
			Record($"notification ID={notification.Id}; setting={AppNotificationManager.Default.Setting}");
		} catch (Exception exception) { Record("notification failed: " + exception.GetType().Name); }
	}
	public async void Quit() => await DisposeAsync();
	public async ValueTask DisposeAsync() {
		await (_quitTask ??= QuitCoreAsync());
		GC.SuppressFinalize(this);
	}
	private async Task QuitCoreAsync() {
		Quitting = true;
		try { _tray?.Dispose(); } catch (Exception exception) { Record("tray cleanup failed: " + exception.GetType().Name); }
		try {
			if (_broker is not null) await _broker.DisposeAsync();
		} catch (Exception exception) { Record("broker cleanup failed: " + exception.GetType().Name); }
		if (_instance is not null) {
			AppInstance.GetCurrent().Activated -= Activated;
			if (_instance.IsCurrent) _instance.UnregisterKey();
		}
		AppNotificationManager.Default.NotificationInvoked -= NotificationInvoked;
		try {
			if (_registered) AppNotificationManager.Default.Unregister();
		} catch (Exception exception) { Record("notification cleanup failed: " + exception.GetType().Name); }
		_pairing?.Close();
		_status?.Close();
		Exit();
	}
}