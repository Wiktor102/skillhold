namespace Skillhold.Tray;

internal static class TrayUiContext {
	public static bool IsDashboardActivation(string argument) {
		if (argument.Length > 4096) return false;
		// AppNotificationBuilder serializes launch fields with semicolons.
		var actions = argument.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(part => part.StartsWith("action=", StringComparison.Ordinal)).ToArray();
		return actions.Length == 1 && actions[0] == "action=dashboard";
	}
	public static string[] NormalizeLaunchTokens(string[] tokens, string executable) =>
		tokens.Length > 0 && string.Equals(Path.GetFileName(tokens[0]), Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase)
			? tokens[1..] : tokens;

	public static bool Matches(TrayPaths owner, string? agent, TrayPaths incoming, string? incomingAgent) =>
		Same(owner.ConfigRoot, incoming.ConfigRoot) && Same(owner.DataRoot, incoming.DataRoot) &&
		(incomingAgent is null || agent is not null && Same(agent, incomingAgent));
	private static bool Same(string left, string right) => string.Equals(
		Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
		Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);
}