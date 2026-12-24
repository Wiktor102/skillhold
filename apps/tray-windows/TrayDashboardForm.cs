using Microsoft.UI.Xaml;

namespace Skillhold.Tray;

public sealed partial class TrayDashboardForm : Window {
	private readonly TrayApplicationContext _owner;
	internal TrayDashboardForm(TrayApplicationContext owner) {
		InitializeComponent();
		_owner = owner;
		Title = "Skillhold status and preferences";
		RetainedWindow.Configure(this, () => owner.Closing);
	}
	internal void ShowRetained(bool requestForeground = false) => RetainedWindow.Show(this, OpenButton, requestForeground);
	internal void SetAgentStatus(AgentStatusSnapshot snapshot) {
		StateLabel.Text = $"Background sync: {snapshot.State}";
		DetailsLabel.Text = snapshot.Details;
	}
	internal void SetUpdateStatus(string? status) {
		// Setting the text again would make a screen reader repeat it.
		if (UpdateLabel.Text != (status ?? "")) UpdateLabel.Text = status ?? "";
		UpdateLabel.Visibility = status is null ? Visibility.Collapsed : Visibility.Visible;
	}
	internal void SetLifecycleStatus(string status) => LifecycleLabel.Text = status;
	internal void SetNotificationStatus(string status) => NotificationLabel.Text = status;
	internal void SetNotifications(bool enabled) => Notifications.IsChecked = enabled;
	internal void SetStartupUnavailable() {
		Startup.IsEnabled = false;
		Startup.IsChecked = null;
		StartupGuidance.Text = "Windows startup settings are unavailable. Pairing and session sync remain usable; refresh to retry.";
	}
	internal void SetStartup(TrayStartupState state) {
		var choice = TrayStartupChoice.From(state);
		Startup.IsChecked = state == TrayStartupState.Disabled ? false : choice.Checked;
		Startup.IsEnabled = choice.CanChange;
		StartupGuidance.Text = state == TrayStartupState.Disabled ? "Start at sign-in is disabled." : choice.Guidance;
	}
	private async void Notifications_Click(object sender, RoutedEventArgs e) => await _owner.SetNotificationsAsync(Notifications.IsChecked == true);
	private async void Startup_Click(object sender, RoutedEventArgs e) {
		Startup.IsEnabled = false;
		await _owner.SetStartupAsync(Startup.IsChecked == true);
	}
	private void Open_Click(object sender, RoutedEventArgs e) => _owner.OpenDashboard();
	private async void Refresh_Click(object sender, RoutedEventArgs e) => await _owner.RefreshAsync();
	private async void Session_Click(object sender, RoutedEventArgs e) => await _owner.StartSessionAsync();
	private void Close_Click(object sender, RoutedEventArgs e) => RetainedWindow.Hide(this);
}