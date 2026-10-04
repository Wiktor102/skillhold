using System.Text.Json;

namespace Skillhold.Tray;

internal sealed record TrayPreferences(
    bool NotificationsEnabled,
    string InstanceId)
{
    public static TrayPreferences Default { get; } = new(
        NotificationsEnabled: true,
        InstanceId: Guid.NewGuid().ToString("N"));
}

internal sealed class TrayPreferencesStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        AllowTrailingCommas = false,
    };

    private readonly string _path;

    public TrayPreferencesStore(string path)
    {
        _path = path;
    }

    public async Task<TrayPreferences> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
        {
            return TrayPreferences.Default;
        }

        try
        {
            await using var stream = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var stored = await JsonSerializer.DeserializeAsync<TrayPreferences>(stream, JsonOptions, cancellationToken);
            return Normalize(stored ?? TrayPreferences.Default);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // A damaged or inaccessible preference file should not prevent the tray from
            // starting. The next explicit preference change will repair it.
            return TrayPreferences.Default;
        }
    }

    public async Task SaveAsync(TrayPreferences preferences, CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(_path)
            ?? throw new InvalidOperationException("Tray preference path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporary = $"{_path}.tmp-{Guid.NewGuid():N}";
        try
        {
            await using (var stream = new FileStream(
                             temporary,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             4096,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, Normalize(preferences), JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporary, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private static TrayPreferences Normalize(TrayPreferences value) => value with
    {
        InstanceId = string.IsNullOrWhiteSpace(value.InstanceId) || value.InstanceId.Length > 64
            ? Guid.NewGuid().ToString("N")
            : value.InstanceId,
    };
}
