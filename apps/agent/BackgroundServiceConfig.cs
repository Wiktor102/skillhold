using System.Text.Json;
using System.Security.Cryptography;
using System.Text;

namespace Skillhold.Agent;

public sealed record BackgroundServiceConfig(
    Uri ServerUri,
    Guid DeviceId,
    string DeviceName,
    string Credential,
    DateTimeOffset CredentialExpiresAt,
    int ProtocolVersion,
    bool AllowInsecureHttp = false);

public static class BackgroundServiceConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static async Task<BackgroundServiceConfig?> LoadAsync(
        BackgroundServicePaths paths,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(paths.ConfigPath))
        {
            return null;
        }

        await using var input = new FileStream(
            paths.ConfigPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var stored = await JsonSerializer.DeserializeAsync<StoredBackgroundServiceConfig>(
            input,
            JsonOptions,
            cancellationToken);
        if (stored is null)
        {
            return null;
        }

        return new(
            stored.ServerUri,
            stored.DeviceId,
            stored.DeviceName,
            UnprotectCredential(stored.Credential),
            stored.CredentialExpiresAt,
            stored.ProtocolVersion,
            stored.AllowInsecureHttp);
    }

    public static async Task SaveAsync(
        BackgroundServicePaths paths,
        BackgroundServiceConfig config,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.ConfigRoot);
        RestrictDirectory(paths.ConfigRoot);
        var temporaryPath = $"{paths.ConfigPath}.tmp-{Guid.NewGuid():N}";
        try
        {
            await using (var output = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             16 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(
                    output,
                    new StoredBackgroundServiceConfig(
                        config.ServerUri,
                        config.DeviceId,
                        config.DeviceName,
                        ProtectCredential(config.Credential),
                        config.CredentialExpiresAt,
                        config.ProtocolVersion,
                        config.AllowInsecureHttp),
                    JsonOptions,
                    cancellationToken);
                await output.FlushAsync(cancellationToken);
            }

            RestrictFile(temporaryPath);
            File.Move(temporaryPath, paths.ConfigPath, overwrite: true);
            RestrictFile(paths.ConfigPath);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void RestrictDirectory(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static string ProtectCredential(string credential)
    {
        if (!OperatingSystem.IsWindows())
        {
            return credential;
        }

        var protectedBytes = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(credential),
            Encoding.UTF8.GetBytes("Skillhold background service credential v1"),
            DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(protectedBytes);
    }

    private static string UnprotectCredential(string credential)
    {
        if (!OperatingSystem.IsWindows())
        {
            return credential;
        }

        if (!credential.StartsWith("dpapi:", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The stored Windows credential is not protected for the enrolled user.");
        }

        try
        {
            var clear = ProtectedData.Unprotect(
                Convert.FromBase64String(credential[6..]),
                Encoding.UTF8.GetBytes("Skillhold background service credential v1"),
                DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(clear);
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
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
        bool AllowInsecureHttp);
}
