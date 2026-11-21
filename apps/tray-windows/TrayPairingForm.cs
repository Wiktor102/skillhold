using System.Diagnostics;
using Skillhold.Agent;
using Skillhold.Contracts.Transport;
using Microsoft.UI.Xaml;

namespace Skillhold.Tray;

public sealed partial class TrayPairingForm : Window, IAsyncDisposable {
	private readonly TrayPaths _paths;
	private readonly NativePackageLifecycle _lifecycle;
	private readonly TrayApplicationContext _owner;
	private CancellationTokenSource? _attempt;
	private bool _busy;
	private bool _disposed;
	private Task? _pairingTask;
	internal Task WaitForIdleAsync() => _pairingTask ?? Task.CompletedTask;
	private bool _startupCanChange;
	private Uri? _dashboard;
	public bool Paired { get; private set; }
	internal TrayPairingForm(TrayPaths paths, NativePackageLifecycle lifecycle, TrayApplicationContext owner) {
		InitializeComponent();
		_paths = paths; _lifecycle = lifecycle; _owner = owner;
		Title = "Set up Skillhold";
		RetainedWindow.Configure(this, () => owner.Closing, CancelAttempt);
	}
	internal void ShowRetained() => RetainedWindow.Show(this, Server);
	internal void CancelAttempt() => _attempt?.Cancel();
	internal async Task InitializeAsync() {
		try {
			var choice = TrayStartupChoice.From(await _lifecycle.ReadStartupAsync());
			Startup.IsChecked = choice.Checked; _startupCanChange = choice.CanChange;
			StartupGuidance.Text = choice.Guidance;
		} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) {
			_startupCanChange = _lifecycle.IsPackaged;
			StartupGuidance.Text = "Windows startup settings could not be read. You can still pair; your choice will be checked again after approval.";
		} finally { Pair.IsEnabled = true; Startup.IsEnabled = _startupCanChange; }
	}
	private async void Pair_Click(object sender, RoutedEventArgs e) {
		if (_disposed || _busy || Paired) return;
		_busy = true;
		var attempt = new CancellationTokenSource(TimeSpan.FromMinutes(15));
		_attempt = attempt;
		try { _pairingTask = RunPairingAsync(_paths); await _pairingTask; } finally {
			_busy = false;
			if (!Paired && attempt.IsCancellationRequested) Status.Text = "Pairing cancelled or timed out. Select Pair this computer to try again.";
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
	private void Cancel_Click(object sender, RoutedEventArgs e) { CancelAttempt(); RetainedWindow.Hide(this); }
	private void Open_Click(object sender, RoutedEventArgs e) {
		try { if (_dashboard is not null) Process.Start(new ProcessStartInfo(_dashboard.AbsoluteUri) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { Status.Text = "Open your server address in a browser and approve this computer in Devices."; }
	}
	private Task RunPairingAsync(TrayPaths paths) => TrayPairingOperation.RunAsync(async () => {
		var server = TrayEnrollmentSafety.ValidateServer(Server.Text, (Http.IsChecked == true));
		if (File.Exists(paths.ConfigPath)) throw new InvalidDataException("This computer already has enrollment. Existing settings were preserved.");
		using var publicClient = new BackgroundServiceApiClient(server);
		var token = _attempt!.Token;
		var bootstrap = await publicClient.GetBootstrapAsync(token);
		if (!bootstrap.Protocol.Supports(1)) throw new InvalidDataException("This server requires a different companion version.");
		if (server.Scheme == "http" && !bootstrap.IsDevelopment) throw new InvalidDataException("HTTP is allowed only for a server running in Development mode.");
		var started = await publicClient.BeginPairingAsync(new BeginPairingRequest(Environment.MachineName, "win-x64", AgentVersion.Value, new ProtocolRange(1, 1, 1), ["shared-library-sync-v1", "durable-outbox-v1"]), token);
		_dashboard = server;
		Open.IsEnabled = true;
		Status.Text = $"Approval code: {started.DisplayCode}\nSign in to the dashboard and approve this computer. You can approve on another device. Waiting for approval…";
		using var pending = new BackgroundServiceApiClient(server, started.PendingSecret);
		while (true) {
			if (DateTimeOffset.UtcNow >= started.ExpiresAt) throw new InvalidDataException("Pairing expired. Start again to request a new code.");
			var status = await pending.GetPairingStatusAsync(started.PairingId, token);
			if (status.State == "approved") break;
			if (status.State is "rejected" or "expired" or "claimed") throw new InvalidDataException($"Pairing {status.State}. Start again to request a new code.");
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
		Pair.IsEnabled = !busy && !Paired; Server.IsEnabled = !busy; Http.IsEnabled = !busy; Startup.IsEnabled = !busy && _startupCanChange;
	}, message => {
		Status.Text = message;
	}, exception => exception is BackgroundServiceApiException, _attempt!.Token);
}