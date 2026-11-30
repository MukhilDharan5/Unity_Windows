using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Unity.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Media.Audio;

namespace Unity.Platform;

/// <summary>Keeps Windows' native A2DP receiver enabled for a saved, bonded phone.</summary>
public sealed class BluetoothAudio : IDisposable
{
    private readonly object state = new();
    private readonly SemaphoreSlim gate = new(1), wake = new(0, 1);
    private readonly CancellationTokenSource life = new();
    private readonly string? settingsPath;
    private AudioPlaybackConnection? connection;
    private volatile string selectedPhone = "";
    private volatile bool keepConnected, connected;
    private bool receiverStarted, suspended;
    private long generation;
    private Task? recovery;

    public Func<bool> CanReconnect { get; set; } = () => true;
    public event Action? Changed;
    public event Action<string>? Log;
    public string Status { get; private set; } = "Not connected";
    public bool IsConnected => connected;
    public string SelectedPhone => selectedPhone;
    public bool KeepConnected
    {
        get => keepConnected;
        set
        {
            lock (state)
            {
                keepConnected = value;
                Save();
            }
            RetryNow();
            Changed?.Invoke();
        }
    }

    public BluetoothAudio(string? stateRoot = null)
    {
        settingsPath = stateRoot == null ? null : Path.Combine(stateRoot, "bluetooth-audio.json");
        if (settingsPath == null || !File.Exists(settingsPath)) return;
        try
        {
            var saved = JsonNode.Parse(File.ReadAllText(settingsPath));
            if (saved.Num("version") != 1) return;
            selectedPhone = saved.Str("phone");
            keepConnected = saved.Bool("reconnect");
        }
        catch { /* An invalid settings file does not prevent Unity from starting. */ }
    }

    private void Save()
    {
        if (settingsPath == null) return;
        File.WriteAllText(settingsPath + ".tmp", Wire.Object(("version", 1), ("phone", selectedPhone), ("reconnect", keepConnected)).ToJsonString());
        File.Move(settingsPath + ".tmp", settingsPath, true);
    }

    public void Start()
    {
        lock (state)
        {
            if (life.IsCancellationRequested || recovery != null) return;
            recovery = Task.Run(RecoverAsync);
        }
    }

    internal void RetryNow()
    {
        try { wake.Release(); }
        catch (SemaphoreFullException) { /* A retry is already queued. */ }
    }

    private async Task RecoverAsync()
    {
        var delay = 0;
        try
        {
            while (!life.IsCancellationRequested)
            {
                if (delay > 0) await wake.WaitAsync(TimeSpan.FromSeconds(delay), life.Token).ConfigureAwait(false);
                var phone = selectedPhone;
                if (!keepConnected || phone.Length == 0 || connected || !CanReconnect())
                {
                    delay = 3;
                    continue;
                }
                long version;
                lock (state)
                {
                    if (suspended) { delay = 3; continue; }
                    version = generation;
                }
                try
                {
                    await ConnectCoreAsync(phone, version, pairedId: true, remember: false).ConfigureAwait(false);
                    delay = connected ? 3 : 2;
                }
                catch (Exception e) when (e is not OutOfMemoryException && !life.IsCancellationRequested)
                {
                    delay = Math.Clamp(delay * 2, 2, 12);
                }
            }
        }
        catch (OperationCanceledException) when (life.IsCancellationRequested) { }
        catch (Exception error) { Log?.Invoke(error.Message); }
    }

    public static Task<DeviceInformation[]> DevicesAsync() => DevicesAsync(CancellationToken.None);
    private static async Task<DeviceInformation[]> DevicesAsync(CancellationToken ct) =>
        (await DeviceInformation.FindAllAsync(AudioPlaybackConnection.GetDeviceSelector()).AsTask(ct).ConfigureAwait(false)).ToArray();

    public Task ConnectPhoneAsync(string pairedPhoneId) => ConnectCoreAsync(pairedPhoneId, Interlocked.Increment(ref generation), pairedId: true, remember: true);
    public Task ConnectAsync(string deviceId) => ConnectCoreAsync(deviceId, Interlocked.Increment(ref generation), pairedId: false, remember: false);

    private async Task ConnectCoreAsync(string id, long version, bool pairedId, bool remember)
    {
        await gate.WaitAsync(life.Token).ConfigureAwait(false);
        try
        {
            lock (state)
            {
                if (!Current(version) || (!remember && pairedId && (!keepConnected || connected || id != selectedPhone))) return;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var ct = timeout.Token;
            var endpoint = id;
            if (pairedId)
            {
                using var phone = await BluetoothDevice.FromIdAsync(id).AsTask(ct).ConfigureAwait(false);
                Wire.Require(phone != null && phone.DeviceInformation.Pairing.IsPaired, "Choose a phone paired in Windows Settings");
                if (remember)
                {
                    lock (state)
                    {
                        if (!Current(version)) return;
                        selectedPhone = id; Save();
                    }
                }
                var address = phone!.BluetoothAddress.ToString("X12");
                DeviceInformation? match = (await DevicesAsync(ct).ConfigureAwait(false)).FirstOrDefault(Match);
                if (match == null)
                {
                    await BluetoothProfiles.EnableMediaAsync(id, ct).ConfigureAwait(false);
                    do
                    {
                        await Task.Delay(350, ct).ConfigureAwait(false);
                        match = (await DevicesAsync(ct).ConfigureAwait(false)).FirstOrDefault(Match);
                    } while (match == null);
                }
                endpoint = match.Id;
                bool Match(DeviceInformation item) => item.Id.Replace(":", "").Contains(address, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                Wire.Require((await DevicesAsync(ct).ConfigureAwait(false)).Any(item => item.Id == endpoint),
                    "Windows has not exposed this phone's Bluetooth audio profile");
            }

            AudioPlaybackConnection receiver;
            bool start;
            lock (state)
            {
                if (!Current(version)) return;
                if (connection?.DeviceId != endpoint)
                {
                    Release();
                    connection = AudioPlaybackConnection.TryCreateFromId(endpoint);
                    Wire.Require(connection != null, "Windows could not enable the phone's Bluetooth audio receiver");
                    connection!.StateChanged += StateChanged;
                    SetStatus("Connecting Bluetooth audio");
                }
                if (connected) return;
                receiver = connection!;
                start = !receiverStarted;
            }

            try
            {
                if (start)
                {
                    await receiver.StartAsync().AsTask(ct).ConfigureAwait(false);
                    lock (state)
                    {
                        if (!Current(version) || receiver != connection) return;
                        receiverStarted = true;
                    }
                }
                var result = await receiver.OpenAsync().AsTask(ct).ConfigureAwait(false);
                lock (state)
                {
                    if (!Current(version) || receiver != connection) return;
                    connected = result.Status == AudioPlaybackConnectionOpenResultStatus.Success || receiver.State == AudioPlaybackConnectionState.Opened;
                    if (!connected) throw new IOException("Waiting for phone Bluetooth audio: " + result.Status);
                    SetStatus("Bluetooth phone audio connected");
                }
            }
            catch (COMException)
            {
                // A failed Windows receiver object must be recreated. A normal
                // refused or timed-out open leaves the receiver available to the phone.
                lock (state) { if (Current(version) && receiver == connection) Release(); }
                throw;
            }
        }
        catch (Exception e)
        {
            lock (state)
                if (Current(version))
                    SetStatus(e is OperationCanceledException ? "Waiting for phone Bluetooth audio" : e.Message);
            throw;
        }
        finally { gate.Release(); }
    }

    private bool Current(long version) => version == Interlocked.Read(ref generation) && !life.IsCancellationRequested && !suspended;

    private void StateChanged(AudioPlaybackConnection sender, object args)
    {
        lock (state)
        {
            if (sender != connection || life.IsCancellationRequested) return;
            var wasConnected = connected;
            connected = sender.State == AudioPlaybackConnectionState.Opened;
            if (connected || wasConnected)
                SetStatus(connected ? "Bluetooth phone audio connected" : "Bluetooth audio disconnected; waiting for the phone");
            if (wasConnected && !connected) RetryNow();
        }
    }

    public void Disconnect()
    {
        lock (state)
        {
            keepConnected = false;
            Save();
            Interlocked.Increment(ref generation);
            Release();
            SetStatus("Bluetooth audio disconnected");
        }
    }

    internal void SetSuspended(bool value)
    {
        lock (state)
        {
            if (life.IsCancellationRequested) return;
            suspended = value;
            if (keepConnected)
            {
                Interlocked.Increment(ref generation);
                Release();
                if (!suspended) SetStatus("Reconnecting Bluetooth audio after sleep");
            }
        }
        RetryNow();
    }

    private void SetStatus(string value)
    {
        if (Status == value) return;
        Status = value;
        Log?.Invoke(value);
        Changed?.Invoke();
    }

    private void Release()
    {
        var old = connection;
        connection = null; connected = false; receiverStarted = false;
        if (old == null) return;
        old.StateChanged -= StateChanged;
        try { old.Dispose(); }
        catch (COMException error) { Log?.Invoke(error.Message); }
    }

    public void Dispose()
    {
        life.Cancel();
        lock (state)
        {
            Interlocked.Increment(ref generation);
            Release();
        }
    }
}
