using System.Diagnostics;
using Skillhold.Agent;
using Skillhold.Contracts.Transport;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace Skillhold.Tray;

public sealed partial class TrayPairingForm : Window, IAsyncDisposable {
	private readonly TrayPaths _paths;
	private readonly NativePackageLifecycle _lifecycle;
	private readonly TrayApplicationContext _owner;
	private CancellationTokenSource? _attempt;
	private bool _busy;
	private bool _cancelled;
	private bool _disposed;
	private Task? _pairingTask;
	internal Task WaitForIdleAsync() => _pairingTask ?? Task.CompletedTask;
	private bool _startupCanChange;
	private Uri? _dashboard;
	public bool Paired { get; private set; }
	internal TrayPairingForm(TrayPaths paths, NativePackageLifecycle lifecycle, TrayApplicationContext owner) {
		InitializeComponent();
		_paths = paths; _lifecycle = lifecycle; _owner = owner;
		RetainedWindow.Configure(this, AppTitleBar, () => owner.Closing, CancelAttempt);
	}
	internal void ShowRetained() => RetainedWindow.Show(this, Server, height: 500);
	internal void CancelAttempt() { _cancelled = true; _attempt?.Cancel(); }
	internal async Task InitializeAsync() {
		try {
			var choice = TrayStartupChoice.From(await _lifecycle.ReadStartupAsync());
			Startup.IsChecked = choice.Checked; _startupCanChange = choice.CanChange;
			StartupGuidance.Text = choice.Guidance;
		} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) {
			_startupCanChange = _lifecycle.IsPackaged;
			StartupGuidance.Text = "Windows startup settings could not be read. You can still connect. Skillhold checks your choice again afterwards.";
		} finally { Pair.IsEnabled = true; Startup.IsEnabled = _startupCanChange; }
	}
	private async void Pair_Click(object sender, RoutedEventArgs e) {
		if (_disposed || _busy || Paired) return;
		_busy = true; _cancelled = false;
		ErrorBar.IsOpen = false;
		var attempt = new CancellationTokenSource(TimeSpan.FromMinutes(15));
		_attempt = attempt;
		try { _pairingTask = RunPairingAsync(_paths); await _pairingTask; } finally {
			_busy = false;
			ShowStep(AddressStep);
			if (!Paired && !_cancelled && attempt.IsCancellationRequested) ShowError("This computer was not approved in time. Select Connect to get a new code.");
			_attempt = null;
			attempt.Dispose();
		}
	}
	public async ValueTask DisposeAsync() {
		_disposed = true;
		CancelAttempt();
		try { await WaitForIdleAsync(); } finally { _attempt?.Dispose(); _attempt = null; }
		GC.SuppressFinalize(this);
	}
	private void Cancel_Click(object sender, RoutedEventArgs e) => CancelAttempt();
	private void Server_KeyDown(object sender, KeyRoutedEventArgs e) {
		if (e.Key == Windows.System.VirtualKey.Enter && Pair.IsEnabled) Pair_Click(sender, e);
	}
	private void Server_TextChanged(object sender, TextChangedEventArgs e) {
		var isHttp = Server.Text.TrimStart().StartsWith("http://", StringComparison.OrdinalIgnoreCase);
		HttpChoice.Visibility = isHttp ? Visibility.Visible : Visibility.Collapsed;
		// The choice is saved with the enrollment, so it must not stay on out of sight.
		if (!isHttp) Http.IsChecked = false;
	}
	private void ShowStep(StackPanel step) {
		AddressStep.Visibility = step == AddressStep ? Visibility.Visible : Visibility.Collapsed;
		ApprovalStep.Visibility = step == ApprovalStep ? Visibility.Visible : Visibility.Collapsed;
		(step == AddressStep ? Server : (Control)Open).Focus(FocusState.Programmatic);
	}
	private void ShowError(string message) {
		ErrorBar.Title = "This computer is not connected";
		ErrorBar.Message = message;
		ErrorBar.IsOpen = true;
	}
	private void Open_Click(object sender, RoutedEventArgs e) {
		try { if (_dashboard is not null) Process.Start(new ProcessStartInfo(_dashboard.AbsoluteUri) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { ApprovalGuidance.Text = "Your browser could not be opened. Open your server address yourself and approve this computer in Devices."; }
	}
	private Task RunPairingAsync(TrayPaths paths) => TrayPairingOperation.RunAsync(async () => {
		var server = TrayEnrollmentSafety.ValidateServer(Server.Text, (Http.IsChecked == true));
		if (File.Exists(paths.ConfigPath)) throw new InvalidDataException("This computer is already connected. Its settings were kept.");
		using var publicClient = new BackgroundServiceApiClient(server);
		var token = _attempt!.Token;
		var bootstrap = await publicClient.GetBootstrapAsync(token);
		if (!bootstrap.Protocol.Supports(1)) throw new InvalidDataException("This server needs a different version of Skillhold. Install the one from its dashboard.");
		if (server.Scheme == "http" && !bootstrap.IsDevelopment) throw new InvalidDataException("This server does not run in Development mode, so it needs an HTTPS address.");
		var started = await publicClient.BeginPairingAsync(new BeginPairingRequest(Environment.MachineName, "win-x64", AgentVersion.Value, new ProtocolRange(1, 1, 1), ["shared-library-sync-v1", "durable-outbox-v1"]), token);
		_dashboard = server;
		Code.Text = started.DisplayCode;
		ApprovalGuidance.Text = $"Open Devices in the dashboard. If “{Environment.MachineName}” shows this code there, select Codes match.";
		ShowStep(ApprovalStep);
		using var pending = new BackgroundServiceApiClient(server, started.PendingSecret);
		while (true) {
			if (DateTimeOffset.UtcNow >= started.ExpiresAt) throw new InvalidDataException("The code expired. Select Connect to get a new one.");
			try {
				if ((await pending.GetPairingStatusAsync(started.PairingId, token)).State == "approved") break;
			} catch (BackgroundServiceApiException exception) when (exception.StatusCode == System.Net.HttpStatusCode.Unauthorized) {
				// The server forgets the pending secret as soon as the request is rejected or expires.
				throw new InvalidDataException("The request was rejected in the dashboard, or its code expired. Select Connect to try again.");
			}
			await Task.Delay(1000, token);
		}
		var claimed = await pending.ClaimPairingAsync(started.PairingId, token);
		// Stage protected credentials separately, then create the enrollment without
		// replacement. A concurrent CLI pairing must never lose its identity.
		Directory.CreateDirectory(paths.ConfigRoot);
		var staging = Path.Combine(paths.ConfigRoot, $".pair-{Guid.NewGuid():N}");
		try {
			var stagedPaths = BackgroundServicePaths.Resolve(staging, paths.DataRoot);
			await BackgroundServiceConfigStore.SaveAsync(stagedPaths, new BackgroundServiceConfig(server, claimed.DeviceId, Environment.MachineName, claimed.Credential, claimed.CredentialExpiresAt, claimed.NegotiatedProtocol, (Http.IsChecked == true)), token);
			File.Move(stagedPaths.ConfigPath, paths.ConfigPath, overwrite: false);
		} finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
		Paired = true;
		RetainedWindow.Hide(this);
		await _owner.PairingCompletedAsync(Startup.IsChecked == true);
	}, busy => {
		Connecting.IsActive = busy; Pair.IsEnabled = !busy && !Paired; Server.IsEnabled = !busy; Http.IsEnabled = !busy; Startup.IsEnabled = !busy && _startupCanChange;
	}, ShowError, exception => exception is BackgroundServiceApiException, _attempt!.Token);
}