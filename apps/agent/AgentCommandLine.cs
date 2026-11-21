namespace Skillhold.Agent;

public enum AgentCommand {
	Run,
	Pair,
	Status,
	Diagnostics,
	Version,
	Help,
	Invalid,
}

public sealed record AgentCommandLineResult(
	AgentCommand Command,
	string? ConfigRoot = null,
	string? DataRoot = null,
	Uri? ServerUri = null,
	string? DeviceName = null,
	bool Once = false,
	bool AllowHttp = false,
	string? Error = null,
	bool Recover = false);

public static class AgentCommandLine {
	public static AgentCommandLineResult Parse(IReadOnlyList<string> args) {
		ArgumentNullException.ThrowIfNull(args);
		if (args.Count == 0) {
			return new(AgentCommand.Run);
		}

		if (args.Count == 1 && args[0] is "--version") {
			return new(AgentCommand.Version);
		}

		if (args.Count == 1 && args[0] is "--help" or "-h" or "help") {
			return new(AgentCommand.Help);
		}

		var command = args[0] switch {
			"run" => AgentCommand.Run,
			"pair" => AgentCommand.Pair,
			"status" => AgentCommand.Status,
			"diagnostics" => AgentCommand.Diagnostics,
			_ => AgentCommand.Invalid,
		};
		if (command == AgentCommand.Invalid) {
			return Invalid($"Unknown command: {args[0]}");
		}

		string? configRoot = null;
		string? dataRoot = null;
		Uri? serverUri = null;
		string? deviceName = null;
		var once = false;
		var allowHttp = false;
		var recover = false;
		for (var index = 1; index < args.Count; index++) {
			var option = args[index];
			if (option == "--once" && command == AgentCommand.Run) {
				once = true;
				continue;
			}

			if (option == "--allow-http" && command == AgentCommand.Pair) {
				allowHttp = true;
				continue;
			}

			if (option == "--recover" && command == AgentCommand.Pair) {
				recover = true;
				continue;
			}

			if (index + 1 >= args.Count) {
				return Invalid($"A value is required for {option}.");
			}

			var value = args[++index];
			switch (option) {
				case "--config-root":
					configRoot = value;
					break;
				case "--data-root":
					dataRoot = value;
					break;
				case "--server" when command == AgentCommand.Pair:
					if (value.Any(char.IsWhiteSpace) || value.Contains('\\') ||
						!Uri.TryCreate(value, UriKind.Absolute, out serverUri) ||
						serverUri.Scheme is not ("https" or "http") ||
						!string.IsNullOrEmpty(serverUri.UserInfo) || !string.IsNullOrEmpty(serverUri.Query) ||
						!string.IsNullOrEmpty(serverUri.Fragment) || string.IsNullOrEmpty(serverUri.Host)) {
						return Invalid("--server must be an absolute HTTP or HTTPS URL without credentials, query parameters or fragments.");
					}

					break;
				case "--name" when command == AgentCommand.Pair:
					deviceName = value.Trim();
					if (deviceName.Length is 0 or > 128) {
						return Invalid("--name must contain 1 to 128 characters.");
					}

					break;
				default:
					return Invalid($"Unknown option for {args[0]}: {option}");
			}
		}

		if (recover && (serverUri is not null || deviceName is not null || allowHttp)) {
			return Invalid("pair --recover uses the server, name and transport saved in the existing enrollment.");
		}

		if (command == AgentCommand.Pair && !recover && serverUri is null) {
			return Invalid("pair requires --server.");
		}

		return new(command, configRoot, dataRoot, serverUri, deviceName, once, allowHttp, Recover: recover);
	}

	private static AgentCommandLineResult Invalid(string error) =>
		new(AgentCommand.Invalid, Error: error);
}