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
}