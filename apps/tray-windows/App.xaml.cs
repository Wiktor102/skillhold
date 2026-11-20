using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Windows.ApplicationModel.Activation;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Skillhold.Tray;

public sealed partial class App : Application, IAsyncDisposable {
	private readonly WindowsToastNotifier _notifier = new();
	private readonly Queue<AppActivationArguments> _pending = new();
	private DispatcherQueue _queue = null!;
	private AppInstance? _instance;
	private TrayApplicationContext? _owner;
	private TrayActivationStore? _store;
	private TrayPaths? _paths;
	private string? _agent;
	private bool _quitting;
	private bool _toastPending;
	private bool _ready;
	private string? _gatePath;
	private Task? _quitTask;
	public App() => InitializeComponent();

	protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args) {
		_queue = DispatcherQueue.GetForCurrentThread();
		try {
			var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The tray executable is unavailable.");
			var family = NativePackageLifecycle.FamilyName;
			var sid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("The current user identity is unavailable.");
			var key = TrayIconIdentity.OwnerKey(sid, family, executable);
			var activationDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skillhold", "tray", "activations");
			_gatePath = Path.Combine(activationDirectory, key + ".lock");
			TrayArguments parsed;
			AppActivationArguments activation;
			using (await TrayInstanceGate.AcquireAsync(_gatePath)) {
				// Notification callback, registration, then activation arguments, including cold launch.
				_notifier.Register(argument => {
					if (TrayUiContext.IsDashboardActivation(argument)) Dispatch(RequestNotificationStatus);
				});
				var current = AppInstance.GetCurrent();
				current.Activated += Activated;
				activation = current.GetActivatedEventArgs();
				parsed = TrayArguments.Parse(Environment.GetCommandLineArgs().Skip(1).ToArray());
				if (parsed.Error is not null) throw new InvalidOperationException(parsed.Error);
				// Subscribe before registering the owner key so arrivals cannot be lost.
				for (var retry = 0; retry < 2; retry++) {
					_instance = AppInstance.FindOrRegisterForKey(key);
					if (_instance.IsCurrent) break;
					try {
						await _instance.RedirectActivationToAsync(activation).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
						current.Activated -= Activated;
						_notifier.DetachActivationHandler();
						Exit();
						return;
					} catch (Exception exception) when (exception is TimeoutException or COMException or InvalidOperationException) {
						if (retry != 0) throw new InvalidOperationException("The running tray could not accept this launch. Wait for it to exit, then start Skillhold again.");
						await Task.Delay(250);
					}
				}
				_store = new TrayActivationStore(activationDirectory, executable, family);
				parsed = _store.ResolveLaunchArguments(parsed, Environment.GetCommandLineArgs().Any(TrayArguments.IsActivationMarker));
				if (family is not null) parsed = parsed with { AgentPath = Path.Combine(Windows.ApplicationModel.Package.Current.InstalledPath, "Skillhold.Agent.exe") };
				_paths = TrayPaths.Resolve(parsed.ConfigRoot, parsed.DataRoot);
				_agent = parsed.AgentPath;
				_store.Save(_paths, _agent);
				_owner = new TrayApplicationContext(_paths, _agent, _notifier, key, QuitAsync);
			}
			// Present a validated cold notification before preferences, agent startup or refresh can yield.
			if (_toastPending || IsDashboardActivation(activation)) RequestNotificationStatus();
			// The SDK stores the first COM payload in the lifecycle arguments on a toast launch.
			var startHidden = parsed.Startup || activation.Kind == ExtendedActivationKind.StartupTask ||
				(activation.Kind == ExtendedActivationKind.AppNotification && !IsDashboardActivation(activation));
			await _owner.InitializeAsync(startHidden);
			_ready = true;
			while (_pending.TryDequeue(out var pending)) Route(pending);
		} catch (Exception exception) {
			// Native error dialog works even if XAML initialization/context restoration failed.
			_ = MessageBox(0, "Skillhold could not start. Saved enrollment was preserved. Repair or relaunch the installed tray.\n\n" + exception.Message, "Skillhold", 0x10);
			await QuitAsync();
		}
	}

	private void Activated(object? sender, AppActivationArguments args) => Dispatch(() => {
		if (!_ready && args.Kind == ExtendedActivationKind.AppNotification && IsDashboardActivation(args)) RequestNotificationStatus();
		else if (!_ready) { if (_pending.Count < 32) _pending.Enqueue(args); } else Route(args);
	});
	private void RequestNotificationStatus() {
		if (_quitting) return;
		if (_owner is null) { _toastPending = true; return; }
		_toastPending = false;
		if (_ready) _owner.ShowStatus(); else _owner.ShowStatusFromNotification();
	}
	private static bool IsDashboardActivation(AppActivationArguments args) =>
		args.Data is AppNotificationActivatedEventArgs notification && TrayUiContext.IsDashboardActivation(notification.Argument);

	private void Route(AppActivationArguments args) {
		if (_quitting || _owner is null) return;
		try {
			if (args.Kind == ExtendedActivationKind.AppNotification) {
				if (IsDashboardActivation(args)) _owner.ShowStatus();
				return;
			}
			if (args.Data is ILaunchActivatedEventArgs launch) {
				var incoming = TrayArguments.Parse(SplitArguments(launch.Arguments));
				if (incoming.Error is not null) throw new InvalidOperationException(incoming.Error);
				if (incoming.ConfigRoot is not null || incoming.DataRoot is not null || incoming.AgentPath is not null) {
					var paths = TrayPaths.Resolve(incoming.ConfigRoot, incoming.DataRoot);
					if (!TrayUiContext.Matches(_paths!, _agent, paths, incoming.AgentPath))
						throw new InvalidOperationException("This tray is already using another enrollment context. Quit the tray and relaunch the intended installation. Saved settings were preserved.");
				}
			}
			_owner.ShowStatus();
		} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception) || exception is ArgumentException) { _owner.ShowMessage(exception.Message); }
	}
	private void Dispatch(Action action) { if (!_quitting) _queue.TryEnqueue(() => { if (!_quitting) action(); }); }
	public async ValueTask DisposeAsync() {
		await QuitAsync();
		GC.SuppressFinalize(this);
	}
	private Task QuitAsync() => _quitTask ??= QuitCoreAsync();
	private async Task QuitCoreAsync() {
		if (_quitting) return;
		// A secondary rechecks AppInstance only after teardown releases this gate.
		// Keep the activation callback live while waiting for an earlier redirect.
		using var gate = _gatePath is null ? null : await TrayInstanceGate.AcquireAsync(_gatePath);
		_quitting = true;
		AppInstance.GetCurrent().Activated -= Activated;
		try {
			if (_owner is not null) await _owner.DisposeAsync();
		} finally {
			try {
				if (_instance?.IsCurrent == true) _notifier.Dispose();
				else _notifier.DetachActivationHandler();
			} finally {
				try { if (_instance?.IsCurrent == true) _instance.UnregisterKey(); } finally { Exit(); }
			}
		}
	}
	private static string[] SplitArguments(string value) {
		if (string.IsNullOrWhiteSpace(value)) return [];
		if (value.Length > 64 * 1024) throw new InvalidOperationException("Launch arguments exceed the supported limit.");
		var pointer = CommandLineToArgvW("tray.exe " + value, out var count);
		if (pointer == 0) throw new InvalidOperationException("Launch arguments could not be read.");
		try { return TrayUiContext.NormalizeLaunchTokens(Enumerable.Range(1, count - 1).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, i * IntPtr.Size))!).ToArray(), Environment.ProcessPath!); } finally { LocalFree(pointer); }
	}
	[DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint CommandLineToArgvW(string command, out int count);
	[DllImport("kernel32.dll")] private static extern nint LocalFree(nint pointer);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBox(nint window, string text, string caption, uint type);
}