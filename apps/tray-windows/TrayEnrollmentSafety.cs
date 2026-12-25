namespace Skillhold.Tray;

internal static class TrayEnrollmentSafety {
	public static Uri ValidateServer(string address, bool allowDevelopmentHttp) {
		if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var server) ||
			server.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(server.UserInfo) ||
			!string.IsNullOrEmpty(server.Query) || !string.IsNullOrEmpty(server.Fragment) || server.AbsolutePath != "/")
			throw new InvalidDataException("Enter your server's HTTPS address without a path, such as https://skills.example.com.");
		if (server.Scheme == "http" && !allowDevelopmentHttp)
			throw new InvalidDataException("This address uses HTTP, which is not encrypted. Enter an HTTPS address, or allow HTTP below if this is a Development server.");
		return server;
	}
}