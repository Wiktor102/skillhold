using System.Runtime.InteropServices;

// Invoke only through invoke.ps1, which verifies current-user package ownership
// before COM can launch anything. There is deliberately no arbitrary CLSID option.
if (args.Length != 1 || !args[0].StartsWith("Skillhold.Development_", StringComparison.Ordinal)
	|| !args[0].EndsWith("!Skillhold", StringComparison.Ordinal)
	|| args[0].Any(char.IsWhiteSpace)) {
	Console.Error.WriteLine("Expected one explicit Skillhold Development package AUMID. Use invoke.ps1.");
	return 2;
}

int initialized = Native.CoInitializeEx(nint.Zero, 0); // COINIT_MULTITHREADED
Marshal.ThrowExceptionForHR(initialized);
object? callback = null;
try {
	Guid clsid = new("8e6154a1-9b42-4cf4-9c26-91f72d711c48");
	Guid iid = new("53e31837-6600-4a81-9395-75cffe746f94");
	Marshal.ThrowExceptionForHR(Native.CoCreateInstance(ref clsid, nint.Zero, 4, ref iid, out callback)); // CLSCTX_LOCAL_SERVER
	((INotificationActivationCallback)callback).Activate(args[0], "action=dashboard;kind=Conflict;sequence=4", nint.Zero, 0);
	Console.WriteLine("OS-registered COM launch/callback returned successfully; toast delivery/click was not exercised.");
	return 0;
} finally {
	if (callback is not null) { Marshal.FinalReleaseComObject(callback); }
	Native.CoUninitialize();
}

[ComImport, Guid("53e31837-6600-4a81-9395-75cffe746f94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface INotificationActivationCallback {
	void Activate([MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
		[MarshalAs(UnmanagedType.LPWStr)] string invokedArgs, nint data, uint count);
}

internal static class Native {
	[DllImport("ole32.dll", ExactSpelling = true)]
	internal static extern int CoInitializeEx(nint reserved, uint coInit);

	[DllImport("ole32.dll", ExactSpelling = true)]
	internal static extern void CoUninitialize();

	[DllImport("ole32.dll", ExactSpelling = true)]
	internal static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context,
		ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object instance);
}