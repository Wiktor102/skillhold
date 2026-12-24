using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace Skillhold.Tray;

// Both windows keep their HWND and form state until the owner quits.
internal static class RetainedWindow {
	private sealed class FocusMemory { public Control? Control { get; set; } }
	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, FocusMemory> Focus = new();
	public static void Hide(Window window) {
		if (window.Content.XamlRoot is { } root && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is Control control)
			Focus.GetOrCreateValue(window).Control = control;
		window.AppWindow.Hide();
	}
	public static void Configure(Window window, TitleBar titleBar, Func<bool> quitting, Action? hiding = null) {
		window.Title = titleBar.Title;
		window.ExtendsContentIntoTitleBar = true;
		window.SetTitleBar(titleBar);
		if (window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.IsMaximizable = false;
		// The icon that ApplicationIcon compiles into the executable, for the taskbar and Alt+Tab.
		var icon = LoadIcon(GetModuleHandle(null), 32512);
		if (icon != 0) window.AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(icon));
		window.AppWindow.Closing += (_, args) => {
			if (quitting()) return;
			args.Cancel = true;
			hiding?.Invoke();
			Hide(window);
		};
	}

	public static void Show(Window window, Control initialFocus, int height, bool requestForeground = false) {
		var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
		var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
		var dpi = GetDpiForWindow(hwnd);
		var width = Math.Min((int)(520 * dpi / 96), area.Width);
		height = Math.Min((int)(height * dpi / 96), area.Height);
		var position = window.AppWindow.Position;
		window.AppWindow.MoveAndResize(new RectInt32(
			Math.Clamp(position.X, area.X, area.X + area.Width - width),
			Math.Clamp(position.Y, area.Y, area.Y + area.Height - height), width, height));
		window.AppWindow.Show();
		window.Activate();
		if (requestForeground) _ = SetForegroundWindow(hwnd);
		initialFocus.DispatcherQueue.TryEnqueue(() => {
			// Focus returns false for a control that is disabled or hidden by now.
			if (Focus.GetOrCreateValue(window).Control?.Focus(FocusState.Programmatic) != true) initialFocus.Focus(FocusState.Programmatic);
		});
	}

	[System.Runtime.InteropServices.DllImport("user32.dll")]
	private static extern uint GetDpiForWindow(nint hwnd);

	[System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "LoadIconW")]
	private static extern nint LoadIcon(nint module, nint resource);

	[System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
	private static extern nint GetModuleHandle(string? name);

	[System.Runtime.InteropServices.DllImport("user32.dll")]
	[return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
	private static extern bool SetForegroundWindow(nint hwnd);
}