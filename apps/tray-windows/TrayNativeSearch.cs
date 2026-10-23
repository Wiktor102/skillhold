using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Skillhold.Tray;

internal static class TrayNativeSearch {
	// Application directory, System32 and explicitly registered directories only.
	internal const uint DefaultDirectories = 0x00001000;
	internal const uint ResourceLoadFlags = 0x00001100;
	private static (nint DirectoryCookie, nint ResourceModule) RetainedHandles { get; set; }

	public static void Initialize() => RetainedHandles = Configure(AppContext.BaseDirectory,
		SetDefaultDllDirectories, AddDllDirectory, LoadLibraryExW, Marshal.GetLastPInvokeError);

	internal static (nint DirectoryCookie, nint ResourceModule) Configure(string payloadDirectory,
		Func<uint, bool> setDefaultDirectories, Func<string, nint> addDirectory,
		Func<string, nint, uint, nint> loadLibrary, Func<int> getLastError) {
		if (!Path.IsPathFullyQualified(payloadDirectory))
			throw new ArgumentException("The tray payload directory must be absolute.", nameof(payloadDirectory));

		if (!setDefaultDirectories(DefaultDirectories))
			throw new Win32Exception(getLastError(), "Could not configure the tray native DLL search path.");
		// The root apphost runs tray/Skillhold.Tray.dll, so BaseDirectory names the
		// isolated UI payload, not the root executable or agent/updater payloads.
		var directoryCookie = addDirectory(payloadDirectory);
		if (directoryCookie == 0)
			throw new Win32Exception(getLastError(), "Could not register the tray native DLL directory.");

		// Load the payload's MrtCore before WinUI resolves application resources.
		// DLL_LOAD_DIR | DEFAULT_DIRS restricts dependency lookup as documented at
		// https://learn.microsoft.com/windows/win32/api/libloaderapi/nf-libloaderapi-loadlibraryexw
		var resourcePath = Path.Combine(payloadDirectory, "Microsoft.Windows.ApplicationModel.Resources.dll");
		var resourceModule = loadLibrary(resourcePath, 0, ResourceLoadFlags);
		if (resourceModule == 0)
			throw new Win32Exception(getLastError(), "Could not load the tray native resource library.");
		// Do not RemoveDllDirectory or FreeLibrary: XAML and notifications can use
		// these dependencies throughout the UI lifetime. The OS releases them at exit.
		return (directoryCookie, resourceModule);
	}

	[DllImport("kernel32.dll", SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool SetDefaultDllDirectories(uint directoryFlags);

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static extern nint AddDllDirectory(string newDirectory);

	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
	[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
	private static extern nint LoadLibraryExW(string fileName, nint file, uint flags);
}