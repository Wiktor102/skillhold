namespace Skillhold.Tray;

internal static class TrayLaunchMode {
	public const string HelpText = "Skillhold tray\n\nThe tray runs independently of background sync. Closing a window keeps the tray running. Quit tray leaves background sync running.\n\nOptions: --help or -h, --startup, --config-root <directory>, --data-root <directory>, --agent-path <executable>.\n\nUse root and agent overrides only for an isolated advanced installation.";

	public static void Run(IReadOnlyList<string> args, Action showHelp, Action startApplication) {
		if (TrayArguments.Parse(args).ShowHelp) {
			showHelp();
			return;
		}
		startApplication();
	}
}