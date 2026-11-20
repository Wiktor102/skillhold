using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Windowing;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace Skillhold.Tray;

// Both windows keep their HWND and form state until the owner quits.
internal static class RetainedWindow {
	private const uint FlashTaskbar = 2;
	private sealed class FocusMemory { public Control? Control { get; set; } }
	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, FocusMemory> Focus = new();
	public static void Hide(Window window) {
		if (window.Content.XamlRoot is { } root && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is Control control)
			Focus.GetOrCreateValue(window).Control = control;
		window.AppWindow.Hide();
	}
	public static void Configure(Window window, Func<bool> quitting, Action? hiding = null) {
		window.AppWindow.Closing += (_, args) => {
			if (quitting()) return;
			args.Cancel = true;
			hiding?.Invoke();
			Hide(window);
		};
	}

	public static void Show(Window window, Control initialFocus, bool requestForeground = false) {
		var area = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
		var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
		var dpi = GetDpiForWindow(hwnd);
		var width = Math.Min((int)(560 * dpi / 96), area.Width);
		var height = Math.Min((int)(640 * dpi / 96), area.Height);
		var position = window.AppWindow.Position;
		window.AppWindow.MoveAndResize(new RectInt32(
			Math.Clamp(position.X, area.X, area.X + area.Width - width),
			Math.Clamp(position.Y, area.Y, area.Y + area.Height - height), width, height));
		window.AppWindow.Show();
		window.Activate();
		// Windows can refuse a foreground request even after a notification click.
		if (requestForeground && !SetForegroundWindow(hwnd)) {
			var attention = new FlashWindowInfo {
				Size = (uint)Marshal.SizeOf<FlashWindowInfo>(),
				Window = hwnd,
				Flags = FlashTaskbar,
				Count = 3,
				Timeout = 0,
			};
			_ = FlashWindowEx(ref attention);
		}
		initialFocus.DispatcherQueue.TryEnqueue(() => {
			var saved = Focus.GetOrCreateValue(window).Control;
			(saved is { IsEnabled: true, Visibility: Visibility.Visible } ? saved : initialFocus).Focus(FocusState.Programmatic);
		});
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct FlashWindowInfo {
		public uint Size;
		public nint Window;
		public uint Flags;
		public uint Count;
		public uint Timeout;
	}
	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetForegroundWindow(nint hwnd);
	[DllImport("user32.dll")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool FlashWindowEx(ref FlashWindowInfo info);
	[DllImport("user32.dll")]
	private static extern uint GetDpiForWindow(nint hwnd);
}