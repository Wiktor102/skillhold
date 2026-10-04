using System.Text.Json;

namespace Skillhold.Tray.Tests;

public sealed class ActivationTests
{
    [Fact]
    public void ColdActivationRestoresExecutableInstallationAndRejectsUnknownOrCorruptSettings()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-activation-tests-{Guid.NewGuid():N}");
        try
        {
            var directory = Path.Combine(root, "activation");
            var executable = Path.Combine(root, "custom", "Skillhold.Tray.exe");
            var store = new TrayActivationStore(directory, executable);
            var custom = TrayPaths.Resolve(Path.Combine(root, "custom-config"), Path.Combine(root, "custom-data"));
            var agent = Path.Combine(root, "custom-agent.exe");
            store.Save(custom, agent);
            var marker = new[] { "----AppNotificationActivated:fixture" };
            Assert.Null(TrayArguments.Parse(marker).Error);
            Assert.True(TrayArguments.IsActivationMarker(marker[0]));
            var restored = store.Restore();
            Assert.Equal(custom, TrayPaths.Resolve(restored.ConfigRoot, restored.DataRoot));
            Assert.Equal(agent, restored.AgentPath);
            var other = new TrayActivationStore(directory, Path.Combine(root, "other", "Skillhold.Tray.exe"));
            Assert.Throws<InvalidOperationException>(() => other.Restore());
            var file = Directory.GetFiles(directory).Single();
            // A valid JSON record with another executable must also fail closed.
            File.WriteAllText(file, JsonSerializer.Serialize(new { Executable = "other", ConfigRoot = custom.ConfigRoot, DataRoot = custom.DataRoot, AgentPath = agent }));
            Assert.Throws<InvalidOperationException>(() => store.Restore());
            File.WriteAllText(file, "{");
            Assert.Throws<JsonException>(() => store.Restore());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
