using Windows.Devices.Enumeration;
using Windows.Media.Audio;
using Unity.Core;

namespace Unity.Platform;

/// <summary>Windows' native A2DP sink supplies a real phone Bluetooth profile.</summary>
public sealed class BluetoothAudio : IDisposable
{
    private AudioPlaybackConnection? connection;
    private readonly SemaphoreSlim gate = new(1);
    public event Action? Changed;
    public string Status { get; private set; } = "Not connected";
    public static async Task<DeviceInformation[]> DevicesAsync() => (await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector())).ToArray();
    public async Task ConnectAsync(string deviceId)
    {
        await gate.WaitAsync();
        try
        {
            Disconnect();
            var next = AudioPlaybackConnection.TryCreateFromId(deviceId);
            Wire.Require(next != null, "This paired phone does not expose a Bluetooth audio source. Turn on Bluetooth and review the phone’s computer settings.");
            connection = next; next!.StateChanged += StateChanged;
            Status = "Connecting Bluetooth audio…"; Changed?.Invoke();
            await next.StartAsync();
            var result = await next.OpenAsync();
            Wire.Require(result.Status == AudioPlaybackConnectionOpenResultStatus.Success, "Windows could not open the Bluetooth audio profile: " + result.Status);
            Status = "Bluetooth phone audio connected"; Changed?.Invoke();
        }
        catch (Exception e) { Disconnect(); Status = e.Message; Changed?.Invoke(); throw; }
        finally { gate.Release(); }
    }
    private void StateChanged(AudioPlaybackConnection sender, object args)
    {
        if (sender != connection) return;
        Status = "Bluetooth audio: " + sender.State; Changed?.Invoke();
    }
    public void Disconnect()
    {
        var old = connection; connection = null;
        if (old != null) { old.StateChanged -= StateChanged; old.Dispose(); }
        Status = "Not connected"; Changed?.Invoke();
    }
    public void Dispose() => Disconnect();
}
