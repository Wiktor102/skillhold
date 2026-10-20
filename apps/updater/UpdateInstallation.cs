using System.Text.Json;
using Skillhold.ReleaseTrust;

namespace Skillhold.Updater;

public sealed record UpdateInstallation(string InstallRoot, string ConfigRoot, string DataRoot, string StateRoot,
	string ReleaseOrigin, string PublicKeyPath, string HelperPath, string CurrentVersion, string Lifecycle,
	string? UnitPath = null, bool FixtureMode = false, int HealthTimeoutSeconds = 60, string? FixturePauseState = null, string? AccountHome = null,
	string? PackageName = null, string? PackagePublisher = null, bool DevelopmentPackage = false) {
	public static UpdateInstallation? Load(string configRoot) => Load(configRoot, allowNativeHelperRepair: false);

	internal static UpdateInstallation? LoadForNativeRegistration(string configRoot) => Load(configRoot, allowNativeHelperRepair: true);

	private static UpdateInstallation? Load(string configRoot, bool allowNativeHelperRepair) {
		var path = Path.Combine(configRoot, "update-config.json");
		if (!File.Exists(path)) return null;
		var result = JsonSerializer.Deserialize<UpdateInstallation>(File.ReadAllText(path), ReleaseVerifier.JsonOptions)
			?? throw new InvalidDataException("Missing update installation.");
		result.Validate(allowNativeHelperRepair);
		return result;
	}

	public void Validate() => Validate(allowNativeHelperRepair: false);

	private void Validate(bool allowNativeHelperRepair) {
		if (Lifecycle is not ("systemd-user" or "systemd-system" or "task-scheduler" or "msix") && !(FixtureMode && Lifecycle == "process"))
			throw new InvalidDataException("Unsupported update lifecycle.");
		if (FixturePauseState is not null && !FixtureMode) throw new InvalidDataException("Fixture hooks require fixture mode.");
		if (HealthTimeoutSeconds is < 1 or > 300) throw new InvalidDataException("Invalid health deadline.");
		foreach (var path in new[] { InstallRoot, ConfigRoot, DataRoot, StateRoot, PublicKeyPath, HelperPath }) {
			if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Installation paths must be absolute.");
			for (var current = new FileInfo(path).FullName; current is not null; current = Path.GetDirectoryName(current))
				if ((File.Exists(current) || Directory.Exists(current)) &&
					File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
					throw new InvalidDataException("Installation paths cannot contain links.");
		}
		var repairingNativeHelper = allowNativeHelperRepair && Lifecycle == "msix";
		if (!File.Exists(PublicKeyPath) || (!repairingNativeHelper && !File.Exists(HelperPath))) throw new InvalidDataException("Update trust or helper is missing.");
		using var rsa = System.Security.Cryptography.RSA.Create();
		rsa.ImportFromPem(File.ReadAllText(PublicKeyPath));
		if (rsa.KeySize < 3072) throw new InvalidDataException("Release key is too small.");
		var origin = new Uri(ReleaseOrigin);
		if (origin.Scheme == "https") _ = ReleaseTrustPolicy.EnsureOrigin(ReleaseOrigin);
		if (origin.Scheme != "https" && !(FixtureMode && origin.IsLoopback && origin.Scheme == "http"))
			throw new InvalidDataException("Release origin requires HTTPS.");
		if (!string.IsNullOrEmpty(origin.UserInfo) || !string.IsNullOrEmpty(origin.Query) || !string.IsNullOrEmpty(origin.Fragment))
			throw new InvalidDataException("Release origin must not contain credentials or query strings.");
		if (SystemdLifecycle.IsSystemd(this)) SystemdLifecycle.Validate(this);
		if (Lifecycle == "msix" && (PackageName != (DevelopmentPackage ? "Skillhold.Development" : "Skillhold") ||
			string.IsNullOrWhiteSpace(PackagePublisher) || PackagePublisher.Any(char.IsControl) ||
			(!repairingNativeHelper && !File.Exists(Path.Combine(Path.GetDirectoryName(HelperPath)!, "MsixDeployment.ps1")))))
			throw new InvalidDataException("Native package identity or deployment helper is missing.");
	}
}

public sealed record LocalUpdateHealth(Guid JobId, string Version, int ProcessId, string Nonce);
public sealed record UpdateJournal(Guid JobId, string OldVersion, string Version, string State, long Checkpoint,
	Skillhold.Contracts.Transport.UpdateCommandResponse Command, string? ErrorCode = null, string? HealthNonce = null, int RollbackAttempts = 0,
	string? ObservedVersion = null);

public static class UpdateFiles {
	public static void Write<T>(string path, T value) {
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		var temporary = path + ".tmp";
		using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None)) {
			JsonSerializer.Serialize(file, value, ReleaseVerifier.JsonOptions);
			file.Flush(true);
		}
		File.Move(temporary, path, true);
	}
	public static T Read<T>(string path) => JsonSerializer.Deserialize<T>(File.ReadAllText(path), ReleaseVerifier.JsonOptions)
		?? throw new InvalidDataException("Invalid update state.");
}