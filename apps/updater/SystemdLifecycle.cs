using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Skillhold.Updater;

internal static partial class SystemdLifecycle {
	internal static bool IsSystemd(UpdateInstallation installation) => installation.Lifecycle is "systemd-user" or "systemd-system";

	internal static string Quote(string value) => "\"" + value.Replace("%", "%%", StringComparison.Ordinal)
		.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

	internal static void Validate(UpdateInstallation installation) {
		var system = installation.Lifecycle == "systemd-system";
		if (!OperatingSystem.IsLinux()) throw new InvalidDataException("Systemd requires Linux.");
		if (system && GetEffectiveUserId() != 0) throw new InvalidDataException("System companion requires the root account.");
		if (installation.UnitPath is null || Path.GetFileName(installation.UnitPath) != "skillhold-agent.service")
			throw new InvalidDataException("Owned agent systemd unit is required.");
		var updaterUnit = Path.Combine(Path.GetDirectoryName(installation.UnitPath)!, "skillhold-updater.service");
		foreach (var path in new[] { installation.UnitPath, updaterUnit }) ValidatePath(path, system);
		if (system) {
			if (installation.AccountHome is null) throw new InvalidDataException("Root companion account home is required.");
			foreach (var path in new[] { installation.AccountHome, installation.InstallRoot, installation.ConfigRoot,
				installation.DataRoot, installation.StateRoot, installation.PublicKeyPath, installation.HelperPath }) ValidatePath(path, true);
			var configuration = Path.Combine(installation.ConfigRoot, "update-config.json");
			if (File.Exists(configuration)) ValidatePath(configuration, true);
		}
		ValidateUnit(installation.UnitPath,
			$"ExecStart={Quote(installation.InstallRoot + "/current/bin/Skillhold.Agent")} run --config-root {Quote(installation.ConfigRoot)} --data-root {Quote(installation.DataRoot)}",
			installation);
		ValidateUnit(updaterUnit, $"ExecStart={Quote(installation.HelperPath)} --config-root {Quote(installation.ConfigRoot)}", installation);
	}

	private static void ValidatePath(string path, bool rootOwned) {
		if (!Path.IsPathFullyQualified(path) || (!File.Exists(path) && !Directory.Exists(path)))
			throw new InvalidDataException("Owned systemd installation path is missing.");
		for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current)) {
			if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
				throw new InvalidDataException("Systemd installation paths cannot contain links.");
			if (!rootOwned) continue;
			if (Statx(-100, current, 0x100, 0x7ff, out var status) != 0 || status.UserId != 0)
				throw new InvalidDataException("System companion installation must be root-owned.");
			// A sticky temporary parent permits isolated fixtures without granting writes to owned children.
			if ((status.Mode & 0x12) != 0 && !(current != Path.GetFullPath(path) &&
				(status.Mode & 0xf000) == 0x4000 && (status.Mode & 0x200) != 0))
				throw new InvalidDataException("System companion installation cannot be writable by other accounts.");
		}
	}

	private sealed record UnitDirective(string Section, string Name, string Value, string Line);

	private static UnitDirective[] ParseUnitDirectives(string text) {
		var directives = new List<UnitDirective>();
		var section = "";
		foreach (var line in text.Split('\n')) {
			if (line.StartsWith('[')) { section = line; continue; }
			var separator = line.IndexOf('=');
			directives.Add(separator >= 0 ? new(section, line[..separator].Trim(), line[(separator + 1)..], line) :
				new(section, line.Trim(), "", line));
		}
		return directives.ToArray();
	}

	private static void ValidateUnit(string path, string expected, UpdateInstallation installation) {
		var text = File.ReadAllText(path);
		var directives = ParseUnitDirectives(text);
		ValidateUnitOwnership(text, directives, expected);
		if (installation.Lifecycle == "systemd-system") ValidateRootUnitPolicy(directives, expected, installation.AccountHome!);
	}

	private static void ValidateUnitOwnership(string text, UnitDirective[] directives, string expected) {
		if (!text.StartsWith("# Managed by Skillhold installer v1\n", StringComparison.Ordinal) ||
			directives.Count(directive => directive.Name.StartsWith("ExecStart", StringComparison.Ordinal)) != 1 ||
			!directives.Any(directive => directive.Line == expected))
			throw new InvalidDataException("Systemd unit ownership differs from the installed configuration.");
	}

	private static void ValidateRootUnitPolicy(UnitDirective[] directives, string expected, string home) {
		var users = directives.Where(directive => directive.Name == "User").ToArray();
		var environment = directives.Where(directive => directive.Name == "Environment").ToArray();
		var homes = environment.Where(directive => directive.Line.StartsWith("Environment=\"HOME=", StringComparison.Ordinal)).ToArray();
		var preservesCommand = directives.Any(directive => directive.Section == "[Service]" && directive.Line == expected);
		var preservesAccount = users.Length == 1 && users[0].Section == "[Service]" && users[0].Line == "User=root";
		var preservesHome = homes.Length == 1 && homes[0].Section == "[Service]" && homes[0].Line == "Environment=" + Quote("HOME=" + home);
		var hasOnlyExplicitEnvironment = !directives.Any(directive => directive.Name is "EnvironmentFile" or "PassEnvironment" or "UnsetEnvironment") &&
			environment.All(directive => System.Text.RegularExpressions.Regex.IsMatch(directive.Line,
				"""^Environment="[A-Za-z_][A-Za-z0-9_]*=(?:[^"\\]|\\[\\"])*"$"""));
		var hasSystemTarget = directives.Any(directive => directive.Line == "WantedBy=multi-user.target");
		if (!preservesCommand || !preservesAccount || !preservesHome || !hasOnlyExplicitEnvironment || !hasSystemTarget)
			throw new InvalidDataException("System companion unit must preserve its root account and home.");
	}

	internal static ProcessStartInfo CreateStartInfo(UpdateInstallation installation, string action, bool updater = false) {
		installation.Validate();
		if (action is not ("start" or "stop" or "restart") || updater && action != "start")
			throw new InvalidDataException("Unsupported companion lifecycle operation.");
		var info = new ProcessStartInfo("/usr/bin/systemctl") { UseShellExecute = false };
		foreach (var argument in new[] { installation.Lifecycle == "systemd-system" ? "--system" : "--user", action,
			updater ? "skillhold-updater.service" : "skillhold-agent.service" }) info.ArgumentList.Add(argument);
		if (installation.Lifecycle == "systemd-system") info.Environment["HOME"] = installation.AccountHome;
		return info;
	}

	internal static Process? Start(UpdateInstallation installation, string action, bool updater = false, Func<ProcessStartInfo, Process?>? startProcess = null) {
		startProcess ??= Process.Start;
		var info = CreateStartInfo(installation, action, updater);
		if (installation.Lifecycle == "systemd-system") {
			var query = new ProcessStartInfo("/usr/bin/systemctl") { UseShellExecute = false, RedirectStandardOutput = true };
			query.Environment["HOME"] = installation.AccountHome;
			foreach (var argument in new[] { "--system", "show", "--property=FragmentPath,DropInPaths,User,ExecStart,Environment,EnvironmentFiles,PassEnvironment,UnsetEnvironment", "--all", info.ArgumentList[^1] }) query.ArgumentList.Add(argument);
			using var controller = startProcess(query) ?? throw new IOException("Cannot inspect owned system companion unit.");
			var output = controller.StandardOutput.ReadToEndAsync();
			if (!controller.WaitForExit(15000) || controller.ExitCode != 0 || !output.Wait(1000))
				throw new IOException("Cannot inspect owned system companion unit.");
			ValidateEffectiveUnit(installation, output.Result, updater);
		}
		return startProcess(info);
	}

	internal static void ValidateEffectiveUnit(UpdateInstallation installation, string output, bool updater) {
		var properties = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
			var separator = line.IndexOf('=');
			if (separator < 0 || !properties.TryAdd(line[..separator], line[(separator + 1)..]))
				throw new InvalidDataException("Cannot inspect effective system companion settings.");
		}
		string Property(string name) => properties.TryGetValue(name, out var value) ? value :
			throw new InvalidDataException("Missing effective system companion setting.");
		ValidateFragmentPath(installation, Property("FragmentPath"), updater);
		// Fail closed on drop-ins: even a currently harmless override can change launch policy.
		// Unlike string arrays, systemctl omits EnvironmentFiles entirely when it is empty.
		if (Property("DropInPaths") != "" || Property("User") != "root" ||
			(properties.TryGetValue("EnvironmentFiles", out var environmentFiles) && environmentFiles != "") || Property("PassEnvironment") != "" || Property("UnsetEnvironment") != "")
			throw new InvalidDataException("Effective system companion account or environment differs from its installation.");
		var executable = updater ? installation.HelperPath : installation.InstallRoot + "/current/bin/Skillhold.Agent";
		var arguments = executable + (updater ? "" : " run") + " --config-root " + installation.ConfigRoot +
			(updater ? "" : " --data-root " + installation.DataRoot);
		var command = Property("ExecStart");
		var prefix = "{ path=" + executable + " ; argv[]=" + arguments + " ; ignore_errors=no ; ";
		if (!command.StartsWith(prefix, StringComparison.Ordinal) || !command.EndsWith(" }", StringComparison.Ordinal) ||
			command[prefix.Length..].Contains('{') || command[prefix.Length..].Contains("argv[]=", StringComparison.Ordinal))
			throw new InvalidDataException("Effective system companion executable differs from its installation.");
		var environment = Property("Environment");
		var tokens = ParseEffectiveEnvironment(environment);
		var homes = tokens.Where(token => token.StartsWith("HOME=", StringComparison.Ordinal)).ToArray();
		if (homes.Length != 1 || homes[0] != "HOME=" + installation.AccountHome)
			throw new InvalidDataException("Effective system companion home differs from its installation.");
	}

	private static string[] ParseEffectiveEnvironment(string environment) {
		// systemctl uses shell_maybe_quote, not regex escaping, for string arrays.
		var tokens = new List<string>();
		for (var index = 0; index < environment.Length;) {
			if (environment[index] == ' ') { index++; continue; }
			var quoted = environment[index] == '"';
			if (quoted) index++;
			var token = new System.Text.StringBuilder();
			var closed = !quoted;
			while (index < environment.Length) {
				var character = environment[index++];
				if (quoted && character == '"') { closed = true; break; }
				if (!quoted && character == ' ') break;
				if (quoted && character == '\\') {
					if (index == environment.Length) throw new InvalidDataException("Invalid effective system companion environment.");
					character = environment[index++];
					if (character is >= '0' and <= '3' && index + 1 < environment.Length &&
						environment[index] is >= '0' and <= '7' && environment[index + 1] is >= '0' and <= '7') {
						character = (char)((character - '0') * 64 + (environment[index] - '0') * 8 + environment[index + 1] - '0');
						index += 2;
					} else character = character switch {
						'"' or '\\' or '`' or '$' => character,
						'a' => '\a',
						'b' => '\b',
						'f' => '\f',
						'n' => '\n',
						'r' => '\r',
						't' => '\t',
						'v' => '\v',
						_ => throw new InvalidDataException("Invalid effective system companion environment.")
					};
				}
				token.Append(character);
			}
			if (!closed || quoted && index < environment.Length && environment[index] != ' ')
				throw new InvalidDataException("Invalid effective system companion environment.");
			tokens.Add(token.ToString());
		}
		return tokens.ToArray();
	}

	internal static void ValidateFragmentPath(UpdateInstallation installation, string output, bool updater) {
		var expected = updater ? Path.Combine(Path.GetDirectoryName(installation.UnitPath!)!, "skillhold-updater.service") : installation.UnitPath;
		if (output.TrimEnd('\r', '\n') != expected)
			throw new InvalidDataException("Loaded system companion unit differs from its recorded installation.");
	}

	internal static void Run(UpdateInstallation installation, string action) {
		using var process = Start(installation, action) ?? throw new IOException("Cannot start lifecycle controller.");
		if (!process.WaitForExit(15000) || process.ExitCode != 0) throw new IOException("Lifecycle operation failed.");
	}

	[LibraryImport("libc", EntryPoint = "geteuid")]
	private static partial uint GetEffectiveUserId();
	[LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
	private static partial int Statx(int directory, string path, int flags, uint mask, out LinuxFileStatus status);
	[StructLayout(LayoutKind.Explicit, Size = 256)]
	private struct LinuxFileStatus {
		[FieldOffset(20)] public uint UserId;
		[FieldOffset(28)] public ushort Mode;
	}
}