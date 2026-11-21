using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Skillhold.Tray;

internal static class Program {
	[STAThread]
	private static void Main(string[] args) => TrayLaunchMode.Run(args,
		() => { _ = MessageBox(0, TrayLaunchMode.HelpText, "Skillhold help", 0x40); }, StartApplication);

	// Configure native dependency search before JIT resolution can enter WinUI.
	private static void StartApplication() {
		TrayNativeSearch.Initialize();
		StartWinUi();
	}

	// Keep WinUI initialization outside the help entry path, including JIT resolution.
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void StartWinUi() {
		WinRT.ComWrappersSupport.InitializeComWrappers();
		Application.Start(parameters => {
			SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
			_ = new App();
		});
	}

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int MessageBox(nint window, string text, string caption, uint type);
}