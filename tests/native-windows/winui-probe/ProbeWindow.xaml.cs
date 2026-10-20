using Microsoft.UI.Xaml;

namespace Skillhold.WinUiProbe;

public sealed partial class ProbeWindow : Window {
	private readonly App _owner;
	private readonly bool _pairing;
	public ProbeWindow(App owner, bool pairing) {
		InitializeComponent();
		_owner = owner;
		_pairing = pairing;
		Title = pairing ? "Probe pairing" : "Probe status and preferences";
		Heading.Text = Title;
		AppWindow.Resize(new Windows.Graphics.SizeInt32(560, 620));
		AppWindow.Closing += (_, args) => {
			if (_owner.Quitting) return;
			args.Cancel = true;
			AppWindow.Hide();
			_owner.Record("window hidden by close");
		};
	}
	public void Update(string text) => Events.Text = text;
	private void Other_Click(object sender, RoutedEventArgs e) => _owner.Show(!_pairing);
	private void Toast_Click(object sender, RoutedEventArgs e) => _owner.Toast();
	private void Hide_Click(object sender, RoutedEventArgs e) => AppWindow.Hide();
	private void Quit_Click(object sender, RoutedEventArgs e) => _owner.Quit();
}