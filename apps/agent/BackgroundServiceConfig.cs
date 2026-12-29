using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Skillhold.Agent;

public sealed record BackgroundServiceConfig(
	Uri ServerUri,
	Guid DeviceId,
	string DeviceName,
	string Credential,
	DateTimeOffset CredentialExpiresAt,
	int ProtocolVersion,
	bool AllowInsecureHttp = false,
	string? PendingCredential = null);

public static partial class BackgroundServiceConfigStore {
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) {
		WriteIndented = true,
		TypeInfoResolver = ConfigJson.Default,
	};

	[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
	[JsonSerializable(typeof(StoredBackgroundServiceConfig))]
	private sealed partial class ConfigJson : JsonSerializerContext;

	public static async Task<BackgroundServiceConfig?> LoadAsync(
		BackgroundServicePaths paths,
		CancellationToken cancellationToken) {
		if (!File.Exists(paths.ConfigPath)) {
			return null;
		}

		await using var input = new FileStream(
			paths.ConfigPath,
			FileMode.Open,
			FileAccess.Read,
			FileShare.Read | FileShare.Delete,
			16 * 1024,
			FileOptions.Asynchronous | FileOptions.SequentialScan);
		var stored = await JsonSerializer.DeserializeAsync<StoredBackgroundServiceConfig>(
			input,
			JsonOptions,
			cancellationToken);
		if (stored is null) {
			return null;
		}

		return new(
			stored.ServerUri,
			stored.DeviceId,
			stored.DeviceName,
			UnprotectCredential(stored.Credential),
			stored.CredentialExpiresAt,
			stored.ProtocolVersion,
			stored.AllowInsecureHttp,
			stored.PendingCredential is null ? null : UnprotectCredential(stored.PendingCredential));
	}

	public static async Task SaveAsync(
		BackgroundServicePaths paths,
		BackgroundServiceConfig config,
		CancellationToken cancellationToken,
		bool overwrite = true) {
		Directory.CreateDirectory(paths.ConfigRoot);
		RestrictDirectory(paths.ConfigRoot);
		var temporaryPath = $"{paths.ConfigPath}.tmp-{Guid.NewGuid():N}";
		try {
			await using (var output = new FileStream(
							 temporaryPath,
							 FileMode.CreateNew,
							 FileAccess.Write,
							 FileShare.None,
							 16 * 1024,
							 FileOptions.Asynchronous | FileOptions.WriteThrough)) {
				await JsonSerializer.SerializeAsync(
					output,
					new StoredBackgroundServiceConfig(
						config.ServerUri,
						config.DeviceId,
						config.DeviceName,
						ProtectCredential(config.Credential),
						config.CredentialExpiresAt,
						config.ProtocolVersion,
						config.AllowInsecureHttp,
						config.PendingCredential is null ? null : ProtectCredential(config.PendingCredential)),
					JsonOptions,
					cancellationToken);
				await output.FlushAsync(cancellationToken);
			}

			RestrictFile(temporaryPath);
			File.Move(temporaryPath, paths.ConfigPath, overwrite);
			RestrictFile(paths.ConfigPath);
		} finally {
			if (File.Exists(temporaryPath)) {
				File.Delete(temporaryPath);
			}
		}
	}

	internal static async Task<BackgroundServiceConfig> StageCredentialAsync(
		BackgroundServicePaths paths,
		BackgroundServiceConfig config,
		CancellationToken cancellationToken) {
		var staged = config with { PendingCredential = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)) };
		await SaveAsync(paths, staged, cancellationToken);
		return staged;
	}

	private static void RestrictDirectory(string path) {
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(
				path,
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		}
	}

	private static void RestrictFile(string path) {
		if (!OperatingSystem.IsWindows()) {
			File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
		}
	}

	private static string ProtectCredential(string credential) {
		if (!OperatingSystem.IsWindows()) {
			return credential;
		}

		var protectedBytes = ProtectedData.Protect(
			Encoding.UTF8.GetBytes(credential),
			Encoding.UTF8.GetBytes("Skillhold background service credential v1"),
			DataProtectionScope.CurrentUser);
		return "dpapi:" + Convert.ToBase64String(protectedBytes);
	}

	private static string UnprotectCredential(string credential) {
		if (!OperatingSystem.IsWindows()) {
			return credential;
		}

		if (!credential.StartsWith("dpapi:", StringComparison.Ordinal)) {
			throw new InvalidDataException("The stored Windows credential is not protected for the enrolled user.");
		}

		try {
			var clear = ProtectedData.Unprotect(
				Convert.FromBase64String(credential[6..]),
				Encoding.UTF8.GetBytes("Skillhold background service credential v1"),
				DataProtectionScope.CurrentUser);
			return Encoding.UTF8.GetString(clear);
		} catch (Exception exception) when (exception is CryptographicException or FormatException) {
			throw new InvalidDataException("The stored device credential cannot be decrypted by this Windows user.", exception);
		}
	}

	private sealed record StoredBackgroundServiceConfig(
		Uri ServerUri,
		Guid DeviceId,
		string DeviceName,
		string Credential,
		DateTimeOffset CredentialExpiresAt,
		int ProtocolVersion,
		bool AllowInsecureHttp,
		string? PendingCredential);
}