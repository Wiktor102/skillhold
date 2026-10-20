using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace Skillhold.Tray;

internal static class Program {
	[STAThread]
	private static void Main() {
		WinRT.ComWrappersSupport.InitializeComWrappers();
		Application.Start(parameters => {
			SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
			_ = new App();
		});
	}
}