using System.Text.Json;
using Skillhold.Tray;
namespace Skillhold.Tray.Tests;

public sealed class TrayRegressions
{
    [Fact]
    public async Task PairingAfterStartupConnectsOnceAndStopPreventsConnection()
    {
        var root = Path.Combine(Path.GetTempPath(), $"skillhold-tray-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var config = Path.Combine(root, "device.json");
            var discovery = new TrayDeviceDiscovery(config);
            var connected = 0;
            async Task<bool> Connect(TrayDeviceInfo device)
            {
                if (device.DeviceId != Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")) throw new InvalidOperationException("Wrong device.");
                await Task.Delay(10);
                Interlocked.Increment(ref connected);
                return true;
            }
            await discovery.TryConnectAsync(Connect);
            if (connected != 0) throw new InvalidOperationException("Unpaired tray connected.");
            await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new { serverUri = "https://fixture.invalid", deviceId = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" }));
            await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => discovery.TryConnectAsync(Connect)));
            if (connected != 1) throw new InvalidOperationException("Pairing retry did not create exactly one connection.");
            var stopped = new TrayDeviceDiscovery(config);
            stopped.Stop();
            await stopped.TryConnectAsync(Connect);
            if (connected != 1) throw new InvalidOperationException("Stopped tray connected.");
            Console.WriteLine("Tray pairing discovery regressions passed.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

    }
}
