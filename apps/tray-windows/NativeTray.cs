using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Skillhold.Tray;

// Owned Win32 notification-area bridge. All methods and callbacks run on the WinUI STA.
internal sealed class NativeTray : IDisposable {
	private const uint Callback = 0x8001;
	private readonly WindowProc _procedure;
	private readonly Action<uint> _command;
	private readonly Action<string> _record;
	private readonly uint _taskbarCreated;
	private readonly string _className = "Skillhold.Tray." + Environment.ProcessId;
	private nint _window;
	private nint _icon;
	private bool _disposed;
	private string _tip = "Skillhold";
	private readonly Guid _guid;
	private readonly string _iconPath;

	public NativeTray(Action<uint> command, Action<string> record, string identity) {
		_guid = TrayIconIdentity.Create(identity, Environment.ProcessPath ?? throw new InvalidOperationException("The tray executable is unavailable."));
		_iconPath = Path.Combine(Path.GetTempPath(), "skillhold-icon-" + Guid.NewGuid().ToString("N") + ".ico");
		using (var source = typeof(NativeTray).Assembly.GetManifestResourceStream("Skillhold.Tray.Assets.skillhold.ico") ?? throw new InvalidOperationException("Application icon unavailable."))
		using (var destination = File.Create(_iconPath)) source.CopyTo(destination);
		_command = command;
		_record = record;
		_procedure = ProcessMessage; // Root the delegate until DestroyWindow completes.
		_taskbarCreated = RegisterWindowMessage("TaskbarCreated");
		var type = new WindowClass {
			Size = (uint)Marshal.SizeOf<WindowClass>(),
			Procedure = _procedure,
			Instance = GetModuleHandle(null),
			ClassName = _className
		};
		if (RegisterClassEx(ref type) == 0) { File.Delete(_iconPath); throw new Win32Exception(); }
		// Invisible top-level tool window, not HWND_MESSAGE: receives Explorer broadcasts.
		_window = CreateWindowEx(0x80, _className, "Skillhold tray callback", 0,
			0, 0, 0, 0, 0, 0, type.Instance, 0);
		if (_window == 0) {
			UnregisterClass(_className, type.Instance);
			File.Delete(_iconPath);
			throw new Win32Exception();
		}
		try { ReloadIcon(); Add(); } catch { Dispose(); throw; }
	}
	private NotifyIconData Data() => new() {
		Size = (uint)Marshal.SizeOf<NotifyIconData>(),
		Window = _window,
		Id = 1,
		Flags = 1 | 2 | 4 | 0x20 | 0x80,
		CallbackMessage = Callback,
		Icon = _icon,
		Tip = _tip,
		Info = "",
		InfoTitle = "",
		Guid = _guid
	};
	private void Add() {
		var data = Data();
		if (!Shell_NotifyIcon(0, ref data)) throw new Win32Exception();
		data.Version = 4;
		if (!Shell_NotifyIcon(4, ref data)) {
			Shell_NotifyIcon(2, ref data);
			throw new Win32Exception();
		}
	}
	public void SetTip(string tip) {
		if (_disposed || tip == _tip) return;
		_tip = tip;
		var data = Data();
		Shell_NotifyIcon(1, ref data);
	}
	private static uint TaskbarDpi() {
		var taskbar = FindWindow("Shell_TrayWnd", null);
		return taskbar == 0 ? 96 : GetDpiForWindow(taskbar);
	}
	private void ReloadIcon() {
		var old = _icon;
		var size = checked((int)(16 * TaskbarDpi() / 96));
		// Load a private branded icon at the taskbar monitor DPI.
		_icon = LoadImageFile(0, _iconPath, 1, size, size, 0x10);
		if (_icon == 0) { _icon = old; throw new Win32Exception(); }
		var data = Data();
		Shell_NotifyIcon(1, ref data);
		if (old != 0) DestroyIcon(old);
	}
	private nint ProcessMessage(nint hwnd, uint message, nuint wParam, nint lParam) {
		try {
			if (_disposed) return DefWindowProc(hwnd, message, wParam, lParam);
			if (message == _taskbarCreated) { ReloadIcon(); Add(); return 0; }
			if (message == 0x02E0 || message == 0x001A || message == 0x007E) { ReloadIcon(); return 0; }
			if (message == Callback) {
				var code = (uint)((long)lParam & 0xffff);
				if (code == 0x007B) {
					// v4 packs screen coordinates in wParam, including NIN_KEYSELECT.
					var x = unchecked((short)((ulong)wParam & 0xffff));
					var y = unchecked((short)(((ulong)wParam >> 16) & 0xffff));
					Menu(x, y);
				} else if (code == 0x0400 || code == 0x0401 || code == 0x0203) _command(1);
				return 0;
			}
		} catch (Exception) {
			// Never unwind a managed exception across WndProc.
			_record("The tray icon could not be updated. Quit and start Skillhold again to restore it.");
		}
		return DefWindowProc(hwnd, message, wParam, lParam);
	}
	private void Menu(int x, int y) {
		if (x == -1 && y == -1 && GetCursorPos(out var point)) { x = point.X; y = point.Y; }
		var menu = CreatePopupMenu();
		if (menu == 0) throw new Win32Exception();
		try {
			AppendMenu(menu, 0, 1, "&Open Skillhold");
			AppendMenu(menu, 0, 2, "Open &dashboard");
			AppendMenu(menu, 0, 3, "&Start sync");
			AppendMenu(menu, 0x0800, 0, null);
			AppendMenu(menu, 0, 4, "&Quit tray");
			SetForegroundWindow(_window);
			var selected = TrackPopupMenuEx(menu, 0x0100 | 0x0002, x, y, _window, 0);
			PostMessage(_window, 0, 0, 0);
			if (selected != 0) _command(selected);
		} finally { DestroyMenu(menu); }
	}
	public void Dispose() {
		if (_disposed) return;
		_disposed = true;
		var data = Data();
		Shell_NotifyIcon(2, ref data);
		if (_icon != 0) DestroyIcon(_icon);
		if (_window != 0) DestroyWindow(_window);
		UnregisterClass(_className, GetModuleHandle(null));
		_window = 0;
		_icon = 0;
		File.Delete(_iconPath);
		GC.KeepAlive(_procedure);
	}
	[UnmanagedFunctionPointer(CallingConvention.Winapi)]
	private delegate nint WindowProc(nint hwnd, uint message, nuint wParam, nint lParam);
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct WindowClass {
		public uint Size, Style;
		public WindowProc Procedure;
		public int ClassExtra, WindowExtra;
		public nint Instance, Icon, Cursor, Background;
		public string? MenuName;
		public string ClassName;
		public nint SmallIcon;
	}
	[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
	private struct NotifyIconData {
		public uint Size;
		public nint Window;
		public uint Id, Flags, CallbackMessage;
		public nint Icon;
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
		public uint State, StateMask;
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
		public uint Version;
		[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
		public uint InfoFlags;
		public Guid Guid;
		public nint BalloonIcon;
	}
	[DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	[return: MarshalAs(UnmanagedType.Bool)] private static extern bool Shell_NotifyIcon(uint operation, ref NotifyIconData data);
	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WindowClass type);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string name, nint instance);
	[DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint extended, string type, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
	[DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint DefWindowProc(nint hwnd, uint message, nuint wParam, nint lParam);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
	[DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
	[DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint LoadImageFile(nint instance, string name, uint type, int width, int height, uint flags);
	[DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string name, string? title);
	[DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint hwnd);
	[StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
	[DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
	[DllImport("user32.dll")] private static extern nint CreatePopupMenu();
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(nint menu, uint flags, nuint id, string? text);
	[DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
	[DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
	[DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
	[DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(nint hwnd, uint message, nuint wParam, nint lParam);
}