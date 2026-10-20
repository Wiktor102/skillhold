using System.Diagnostics;
using Skillhold.Agent;
using Skillhold.Contracts.Transport;

namespace Skillhold.Tray;

internal sealed class TrayPairingForm : Form {
	private readonly TextBox _server = new() { Width = 400, PlaceholderText = "https://skills.example.com" };
	private readonly CheckBox _http = new() { Text = "Allow HTTP for a Development server", AutoSize = true };
	private readonly CheckBox _startup = new() { Text = "Start at &sign-in", AutoSize = true, Checked = true, Enabled = false };
	private readonly Label _startupGuidance = new() { AutoSize = true, MaximumSize = new Size(410, 0), Text = "Checking Windows startup settings…" };
	private bool _startupCanChange;
	public bool StartAtSignIn => _startup.Checked;
	private readonly Button _pair = new() { Text = "Pair this computer", AutoSize = true, Enabled = false };
	private readonly Button _open = new() { Text = "Open dashboard", AutoSize = true, Enabled = false };
	private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(410, 0) };
	private readonly CancellationTokenSource _stopping = new();
	private Uri? _dashboard;
	public bool Paired { get; private set; }

	public TrayPairingForm(TrayPaths paths, NativePackageLifecycle lifecycle) {
		Text = "Set up Skillhold";
		StartPosition = FormStartPosition.CenterScreen;
		ClientSize = new Size(470, 420);
		MinimumSize = new Size(470, 420);
		var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
		layout.Controls.Add(new Label { Text = "Server address", AutoSize = true });
		layout.Controls.Add(_server);
		layout.Controls.Add(_http);
		layout.Controls.Add(_startup);
		layout.Controls.Add(_startupGuidance);
		layout.Controls.Add(_pair);
		layout.Controls.Add(_open);
		layout.Controls.Add(_status);
		Controls.Add(layout);
		AcceptButton = _pair;
		_server.TabIndex = 0;
		_http.TabIndex = 1;
		_startup.TabIndex = 2;
		_pair.TabIndex = 3;
		_open.TabIndex = 4;
		Shown += async (_, _) => {
			try {
				var choice = TrayStartupChoice.From(await lifecycle.ReadStartupAsync());
				if (IsDisposed) return;
				_startup.Checked = choice.Checked;
				_startupCanChange = choice.CanChange;
				_startupGuidance.Text = choice.Guidance;
				_startup.Enabled = _startupCanChange && _pair.Enabled;
			} catch (Exception exception) when (TrayStartupPreference.IsOperationalFailure(exception)) {
				if (!IsDisposed) {
					_startupCanChange = lifecycle.IsPackaged;
					_startup.Enabled = _startupCanChange;
					_startupGuidance.Text = lifecycle.IsPackaged
						? "Windows startup settings could not be read. Your choice will be applied after pairing if Windows allows it."
						: "Startup is managed by the advanced installation.";
				}
			} finally {
				if (!IsDisposed && !_stopping.IsCancellationRequested) {
					_pair.Enabled = true;
					_startup.Enabled = _startupCanChange;
				}
			}
		};
		_pair.Click += async (_, _) => await PairAsync(paths);
		_open.Click += (_, _) => {
			try { if (_dashboard is not null) Process.Start(new ProcessStartInfo(_dashboard.AbsoluteUri) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { _status.Text = "Open your server address in a browser and approve this computer in Devices."; }
		};
		FormClosing += (_, _) => _stopping.Cancel();
	}

	private Task PairAsync(TrayPaths paths) => TrayPairingOperation.RunAsync(async () => {
		var server = TrayEnrollmentSafety.ValidateServer(_server.Text, _http.Checked);
		if (File.Exists(paths.ConfigPath)) throw new InvalidDataException("This computer already has enrollment. Existing settings were preserved.");
		using var publicClient = new BackgroundServiceApiClient(server);
		var token = _stopping.Token;
		var bootstrap = await publicClient.GetBootstrapAsync(token);
		if (!bootstrap.Protocol.Supports(1)) throw new InvalidDataException("This server requires a different companion version.");
		if (server.Scheme == "http" && !bootstrap.IsDevelopment) throw new InvalidDataException("HTTP is allowed only for a server running in Development mode.");
		var started = await publicClient.BeginPairingAsync(new BeginPairingRequest(Environment.MachineName, "win-x64", AgentVersion.Value, new ProtocolRange(1, 1, 1), ["shared-library-sync-v1", "durable-outbox-v1"]), token);
		_dashboard = server;
		_open.Enabled = true;
		_status.Text = $"Approval code: {started.DisplayCode}\nSign in to the dashboard and approve this computer. You can approve on another device. Waiting for approval…";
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
			await BackgroundServiceConfigStore.SaveAsync(stagedPaths, new BackgroundServiceConfig(server, claimed.DeviceId, Environment.MachineName, claimed.Credential, claimed.CredentialExpiresAt, claimed.NegotiatedProtocol, _http.Checked), token);
			File.Move(stagedPaths.ConfigPath, paths.ConfigPath, overwrite: false);
		} finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
		Paired = true;
		Close();
	}, busy => {
		if (!IsDisposed) { _pair.Enabled = !busy; _server.Enabled = !busy; _http.Enabled = !busy; _startup.Enabled = !busy && _startupCanChange; }
	}, message => {
		if (!IsDisposed) _status.Text = message;
	}, exception => exception is BackgroundServiceApiException, _stopping.Token);
}