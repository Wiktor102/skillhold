using System.Text.Json;

namespace Skillhold.Tray.Tests;

public sealed class PreferencesTests
{
    [Fact]
    public async Task LegacyCursorAndStartupFieldsDoNotAffectRetainedPreferences()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-preferences-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "preferences.json");
            await File.WriteAllTextAsync(path,
                """{"notificationsEnabled":false,"startWithWindows":false,"notificationCursor":923,"instanceId":"fixture-tray"}""");
            var store = new TrayPreferencesStore(path);
            var preferences = await store.LoadAsync();
            Assert.False(preferences.NotificationsEnabled);
            Assert.Equal("fixture-tray", preferences.InstanceId);
            await store.SaveAsync(preferences);
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
            Assert.False(document.RootElement.TryGetProperty("notificationCursor", out _));
            Assert.False(document.RootElement.TryGetProperty("startWithWindows", out _));
            Assert.Equal(preferences, await store.LoadAsync());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
