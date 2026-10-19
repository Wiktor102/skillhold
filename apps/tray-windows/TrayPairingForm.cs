using System.Diagnostics;
using Skillhold.Agent;
using Skillhold.Contracts.Transport;

namespace Skillhold.Tray;

internal sealed class TrayPairingForm : Form {
	private readonly TextBox _server = new() { Width = 400, PlaceholderText = "https://skills.example.com" };
	private readonly CheckBox _http = new() { Text = "Allow HTTP for a Development server", AutoSize = true };
	private readonly Button _pair = new() { Text = "Pair this computer", AutoSize = true };
	private readonly Button _open = new() { Text = "Open dashboard", AutoSize = true, Enabled = false };
	private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(410, 0) };
	private readonly CancellationTokenSource _stopping = new();
	private Uri? _dashboard;
	public bool Paired { get; private set; }

	public TrayPairingForm(TrayPaths paths) {
		Text = "Set up Skillhold";
		StartPosition = FormStartPosition.CenterScreen;
		ClientSize = new Size(470, 330);
		MinimumSize = new Size(470, 330);
		var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
		layout.Controls.Add(new Label { Text = "Server address", AutoSize = true });
		layout.Controls.Add(_server);
		layout.Controls.Add(_http);
		layout.Controls.Add(_pair);
		layout.Controls.Add(_open);
		layout.Controls.Add(_status);
		Controls.Add(layout);
		AcceptButton = _pair;
		_pair.Click += async (_, _) => await PairAsync(paths);
		_open.Click += (_, _) => {
			try { if (_dashboard is not null) Process.Start(new ProcessStartInfo(_dashboard.AbsoluteUri) { UseShellExecute = true }); } catch (System.ComponentModel.Win32Exception) { _status.Text = "Open your server address in a browser and approve this computer in Devices."; }
		};
		FormClosing += (_, _) => _stopping.Cancel();
	}

	private async Task PairAsync(TrayPaths paths) {
		_pair.Enabled = false;
		_server.Enabled = false;
		_http.Enabled = false;
		try {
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
		} catch (OperationCanceledException) when (_stopping.IsCancellationRequested) {
		} catch (Exception exception) when (exception is IOException or HttpRequestException or BackgroundServiceApiException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException) {
			_status.Text = exception.Message;
		} finally {
			if (!IsDisposed) { _pair.Enabled = true; _server.Enabled = true; _http.Enabled = true; }
		}
	}
}