using System.Text.Json;

namespace Skillhold.Tray;

internal sealed record TrayDeviceInfo(
    Uri ServerUri,
    Guid DeviceId,
    string DeviceName)
{
    public static async Task<TrayDeviceInfo?> ReadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (!root.TryGetProperty("serverUri", out var serverProperty) ||
                !Uri.TryCreate(serverProperty.GetString(), UriKind.Absolute, out var serverUri) ||
                !string.Equals(serverUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(serverUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
                serverUri.UserInfo.Length != 0 ||
                serverUri.Query.Length != 0 ||
                serverUri.Fragment.Length != 0 ||
                !root.TryGetProperty("deviceId", out var deviceProperty) ||
                !Guid.TryParse(deviceProperty.GetString(), out var deviceId) ||
                deviceId == Guid.Empty)
            {
                return null;
            }

            var deviceName = root.TryGetProperty("deviceName", out var nameProperty)
                ? nameProperty.GetString()
                : null;
            return new(serverUri, deviceId, string.IsNullOrWhiteSpace(deviceName) ? "This computer" : deviceName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
