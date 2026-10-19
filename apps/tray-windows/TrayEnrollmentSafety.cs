using System.Text.Json;

namespace Skillhold.Tray;

internal static class TrayEnrollmentSafety {
	public static Uri ValidateServer(string address, bool allowDevelopmentHttp) {
		if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var server) ||
			server.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(server.UserInfo) ||
			!string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment) || server.AbsolutePath != "/" ||
			server.Scheme == "http" && !allowDevelopmentHttp)
			throw new InvalidDataException("Enter an HTTPS server address without a path. HTTP requires the Development checkbox.");
		return server;
	}

	public static void EnsureNativeLifecycleCompatible(TrayPaths paths) {
		var configuration = Path.Combine(paths.ConfigRoot, "update-config.json");
		if (!File.Exists(configuration)) return;
		if (new FileInfo(configuration).Length > 64 * 1024) throw new InvalidDataException("The existing update configuration is too large. Repair the existing installation before starting the native package.");
		using var document = JsonDocument.Parse(File.ReadAllText(configuration));
		foreach (var property in document.RootElement.EnumerateObject()) {
			if (property.Name.Equals("lifecycle", StringComparison.OrdinalIgnoreCase) && property.Value.GetString() == "task-scheduler") {
				throw new InvalidDataException("An earlier script installation manages this computer. Use its advanced stop and remove-lifecycle commands before migrating to the native package, then remove its update-config.json. Keep device.json and the data folder to preserve enrollment and pending edits. Background sync was not started by this package.");
			}
		}
	}
}