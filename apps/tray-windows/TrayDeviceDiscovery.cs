namespace Skillhold.Tray;

// Pairing can finish after the scheduled tray has already started. Serialize
// discovery attempts so periodic status refreshes never start duplicate brokers.
internal sealed class TrayDeviceDiscovery(string configPath)
{
    private readonly object _gate = new();
    private bool _pending;
    private volatile bool _stopped;
    private bool _connected;

    public void Stop() => _stopped = true;

    public async Task TryConnectAsync(Func<TrayDeviceInfo, Task<bool>> connect)
    {
        lock (_gate)
        {
            if (_stopped || _connected || _pending) return;
            _pending = true;
        }
        try
        {

            var device = await TrayDeviceInfo.ReadAsync(configPath);
            if (device is not null && !_stopped)
            {
                _connected = await connect(device);
            }
        }
        finally
        {
            lock (_gate) { _pending = false; }
        }
    }
}
