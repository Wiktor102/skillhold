namespace Skillhold.Tray;

internal sealed record TrayArguments(
	string? ConfigRoot,
	string? DataRoot,
	string? AgentPath,
	bool ShowHelp,
	string? Error) {
	public bool Startup { get; init; }

	public static bool IsActivationMarker(string value) =>
		value.StartsWith("----AppNotificationActivated:", StringComparison.Ordinal);

	public static TrayArguments Parse(IReadOnlyList<string> args) {
		string? configRoot = null;
		string? dataRoot = null;
		string? agentPath = null;
		var startup = false;
		var hasNotificationActivation = args.Any(IsActivationMarker);
		for (var index = 0; index < args.Count; index++) {
			switch (args[index]) {
				case "--startup":
					startup = true;
					break;
				case "--help":
				case "-h":
					return new(null, null, null, true, null);
				case "--config-root" when index + 1 < args.Count:
					configRoot = args[++index];
					break;
				case "--data-root" when index + 1 < args.Count:
					dataRoot = args[++index];
					break;
				case "--agent-path" when index + 1 < args.Count:
					agentPath = args[++index];
					break;
				case string option when hasNotificationActivation &&
					option.Equals("-Embedding", StringComparison.OrdinalIgnoreCase):
					// COM appends this exact local-server flag. Accept it only
					// with the registered notification activation marker.
					break;
				case string option when IsActivationMarker(option):
					// Windows App SDK uses this narrow activation marker when
					// a toast cold-launches the process. The
					// registered NotificationInvoked handler receives the
					// validated notification argument after startup.
					break;
				case "--config-root":
				case "--data-root":
				case "--agent-path":
					return new(null, null, null, false, $"A value is required for {args[index]}.");
				default:
					return new(null, null, null, false, $"Unknown tray option: {args[index]}");
			}
		}

		return new(configRoot, dataRoot, agentPath, false, null) { Startup = startup };
	}
}