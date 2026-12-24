using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Skillhold.Tray;

public sealed partial class TrayDashboardForm : Window {
	private readonly TrayApplicationContext _owner;
	// Setting a switch from code also raises Toggled. Only a difference from these is the user's choice.
	private bool _notifications;
	private bool _startup;
	internal TrayDashboardForm(TrayApplicationContext owner) {
		InitializeComponent();
		_owner = owner;
		RetainedWindow.Configure(this, AppTitleBar, () => owner.Closing);
	}
	internal void ShowRetained(bool requestForeground = false) => RetainedWindow.Show(this, OpenButton, height: 560, requestForeground);
	internal void SetAgentStatus(AgentStatusSnapshot snapshot) {
		// Setting the text again would make a screen reader repeat it.
		if (StateLabel.Text != snapshot.Title) StateLabel.Text = snapshot.Title;
		DetailsLabel.Text = snapshot.Details;
		CountsLabel.Text = snapshot.Counts ?? "";
		CountsLabel.Visibility = VisibleWhen(snapshot.Counts is not null);
		var isBusy = snapshot.State is "syncing" or "updating";
		var (style, glyph) = snapshot.State switch {
			"applied" => ("GoodStatusStyle", "\uE73E"),
			"pending" => ("NeutralStatusStyle", "\uE895"),
			"stopped" => ("WarningStatusStyle", "\uE769"),
			"conflict" or "offline" or "authorization required" => ("WarningStatusStyle", "\uE8C9"),
			"failed" => ("ErrorStatusStyle", "\uE711"),
			_ => ("NeutralStatusStyle", "\uE9CE")
		};
		StateBadge.Style = (Style)Application.Current.Resources[style];
		StateIcon.Glyph = glyph;
		StateBadge.Visibility = StateIcon.Visibility = VisibleWhen(!isBusy);
		StateProgress.IsActive = isBusy;
		// Starting sync cannot help while an update runs or after the server rejected this computer.
		var canStart = !snapshot.IsRunning && snapshot.State is not ("updating" or "authorization required" or "unpaired");
		StartButton.Visibility = VisibleWhen(canStart);
		// An unreachable server has no dashboard to open, so the button does not stand out then.
		OpenButton.Style = (Style)Application.Current.Resources[canStart || snapshot.State == "offline" ? "DefaultButtonStyle" : "AccentButtonStyle"];
		ToolTipService.SetToolTip(RefreshButton, $"Check again. Last checked {snapshot.CheckedAt.ToLocalTime():t}.");
	}
	internal void SetUpdateStatus(TrayUpdateStatus? status) {
		if (status is null or { Level: TrayUpdateLevel.Done }) {
			UpdateBar.IsOpen = false;
			return;
		}
		UpdateBar.Title = status.Title;
		UpdateBar.Message = status.Message;
		UpdateBar.Severity = status.Level switch {
			TrayUpdateLevel.Failed => InfoBarSeverity.Error,
			TrayUpdateLevel.Interrupted => InfoBarSeverity.Warning,
			_ => InfoBarSeverity.Informational
		};
		UpdateBar.IsOpen = true;
	}
	internal void SetAbout(params string?[] facts) => AboutLabel.Text = string.Join(" · ", facts.OfType<string>());
	internal void SetMessage(InfoBarSeverity severity, string title, string message = "") {
		// Reopening announces the new message to screen readers.
		MessageBar.IsOpen = false;
		MessageBar.Severity = severity;
		MessageBar.Title = title;
		MessageBar.Message = message;
		MessageBar.IsOpen = true;
	}
	internal void SetNotificationState(string? problem, bool isWaitingForSync) {
		NotificationLabel.Text = problem ?? (isWaitingForSync
			? "Notifications arrive while sync is running."
			: "Conflicts and failures always notify you.");
		NotificationSettings.Visibility = VisibleWhen(problem is not null);
	}
	internal void SetNotifications(bool enabled) => Notifications.IsOn = _notifications = enabled;
	internal void SetStartupUnavailable() {
		Startup.IsEnabled = false;
		StartupGuidance.Text = "Windows startup settings are unavailable. Sync still works. Check again to retry.";
		StartupSettings.Visibility = Visibility.Collapsed;
	}
	internal void SetStartup(TrayStartupState state) {
		var choice = TrayStartupChoice.From(state);
		Startup.IsOn = _startup = state != TrayStartupState.Disabled && choice.Checked;
		Startup.IsEnabled = choice.CanChange;
		StartupGuidance.Text = choice.Guidance;
		StartupSettings.Visibility = VisibleWhen(state == TrayStartupState.DisabledByUser);
	}
	private static Visibility VisibleWhen(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
	private async void Notifications_Toggled(object sender, RoutedEventArgs e) {
		if (Notifications.IsOn == _notifications) return;
		_notifications = Notifications.IsOn;
		await _owner.SetNotificationsAsync(_notifications);
	}
	private async void Startup_Toggled(object sender, RoutedEventArgs e) {
		if (Startup.IsOn == _startup) return;
		_startup = Startup.IsOn;
		Startup.IsEnabled = false;
		await _owner.SetStartupAsync(_startup);
	}
	private void Open_Click(object sender, RoutedEventArgs e) => _owner.OpenDashboard();
	private async void Refresh_Click(object sender, RoutedEventArgs e) => await _owner.RefreshAsync();
	private async void Session_Click(object sender, RoutedEventArgs e) {
		StartButton.IsEnabled = false;
		await _owner.StartSessionAsync();
		StartButton.IsEnabled = true;
	}
}