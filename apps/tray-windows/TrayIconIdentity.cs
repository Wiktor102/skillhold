using System.Security.Cryptography;
using System.Text;

namespace Skillhold.Tray;

internal static class TrayIconIdentity {
	// Owner identity remains stable across packaged upgrades and isolated by user.
	public static string OwnerKey(string userSid, string? packageFamily, string executablePath) {
		var identity = userSid + "|" + (packageFamily ?? Path.GetFullPath(executablePath).ToUpperInvariant());
		return "Skillhold.Tray." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
	}

	public static Guid Create(string ownerKey, string executablePath) {
		// Shell binds a GUID to its executable path. MSIX signing alone does not
		// give our apphost the Authenticode exception for moving that GUID.
		var identity = ownerKey + "|" + Path.GetFullPath(executablePath).ToUpperInvariant();
		return new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(identity)).AsSpan(0, 16));
	}
}