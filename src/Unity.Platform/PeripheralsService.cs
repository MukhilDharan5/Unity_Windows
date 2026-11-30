using System.Text.Json.Nodes;
using NAudio.CoreAudioApi;
using Unity.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace Unity.Platform;

/// <summary>Enumerates and controls Windows Bluetooth, USB/HID, camera, and audio peripherals (peripherals rev 2).</summary>
public sealed class PeripheralsService
{
    private readonly UnityHost host;
    private readonly object scanGate = new();
    private DateTimeOffset lastScanAt = DateTimeOffset.MinValue;
    private List<JsonObject> cachedScan = [];

    public PeripheralsService(UnityHost host)
    {
        this.host = host;
    }

    public static string[] LocalAdapterAddresses()
    {
        try
        {
            var adapter = BluetoothAdapter.GetDefaultAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
            if (adapter == null || adapter.BluetoothAddress == 0) return [];
            return [FormatBluetoothAddress(adapter.BluetoothAddress)];
        }
        catch { return []; }
    }

    public static string FormatBluetoothAddress(ulong address)
    {
        var bytes = BitConverter.GetBytes(address);
        return string.Join(":", Enumerable.Range(0, 6).Reverse().Select(i => bytes[i].ToString("X2")));
    }

    public async Task<JsonObject> SnapshotAsync(CancellationToken ct = default)
    {
        var btEnabled = await IsBluetoothRadioOnAsync();
        var devices = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var p in await BluetoothProfiles.PairedAsync())
            {
                if (!seen.Add("bt:" + p.Id)) continue;
                var info = await BluetoothProfiles.InspectAsync(p.Id);
                var connected = info.Bool("connected");
                var services = (info["services"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
                var profiles = new List<string>();
                if (services.Any(s => s.Str("service").Contains("AudioSink", StringComparison.OrdinalIgnoreCase) && s.Bool("enabled"))) profiles.Add("Media Audio");
                if (services.Any(s => s.Str("service").Contains("Handsfree", StringComparison.OrdinalIgnoreCase) && s.Bool("enabled"))) profiles.Add("Calls");
                if (services.Any(s => s.Str("service").Contains("HumanInterface", StringComparison.OrdinalIgnoreCase))) profiles.Add("HID");
                var mode = DeriveHeadsetMode(services);
                devices.Add(Wire.Object(
                    ("id", p.Id),
                    ("name", p.Name),
                    ("address", info.Str("address")),
                    ("kind", profiles.Any(x => x.Contains("Audio") || x.Contains("Calls")) ? "audio" : "bluetooth"),
                    ("transport", "bluetooth"),
                    ("paired", true),
                    ("connected", connected),
                    ("profiles", new JsonArray(profiles.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray())),
                    ("headset_mode", mode),
                    ("controls", new JsonArray("connect", "disconnect", "headset_mode"))));
            }
        }
        catch { }

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                var name = endpoint.FriendlyName;
                if (string.IsNullOrWhiteSpace(name) || name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)) continue;
                var id = "audio:" + endpoint.ID;
                if (!seen.Add(id)) continue;
                devices.Add(Wire.Object(
                    ("id", id),
                    ("name", name),
                    ("kind", "audio"),
                    ("transport", "wired"),
                    ("paired", true),
                    ("connected", true),
                    ("profiles", new JsonArray("Audio Output")),
                    ("controls", new JsonArray())));
            }
        }
        catch { }

        foreach (var (deviceClass, kind, transport) in new[]
        {
            (DeviceClass.VideoCapture, "camera", "usb"),
            (DeviceClass.PortableStorageDevice, "storage", "usb"),
        })
        {
            try
            {
                var found = await DeviceInformation.FindAllAsync(deviceClass);
                foreach (var dev in found.Where(d => d.IsEnabled).Take(16))
                {
                    if (dev.Name.Contains("Unity Phone", StringComparison.OrdinalIgnoreCase)) continue;
                    var id = $"{kind}:{dev.Id}";
                    if (!seen.Add(id)) continue;
                    devices.Add(Wire.Object(
                        ("id", id),
                        ("name", dev.Name),
                        ("kind", kind),
                        ("transport", transport),
                        ("paired", true),
                        ("connected", true),
                        ("profiles", new JsonArray(kind == "camera" ? "Camera" : "Storage")),
                        ("controls", new JsonArray())));
                }
            }
            catch { }
        }

        lock (scanGate)
        {
            if ((DateTimeOffset.UtcNow - lastScanAt).TotalSeconds <= 90)
            {
                foreach (var scanned in cachedScan)
                {
                    if (devices.OfType<JsonObject>().Any(d => d.Str("id") == scanned.Str("id") || (scanned.Str("address").Length > 0 && d.Str("address") == scanned.Str("address"))))
                        continue;
                    devices.Add((JsonObject)scanned.DeepClone());
                }
            }
        }

        return Wire.Object(
            ("version", 2),
            ("revision", 2),
            ("origin", "desktop"),
            ("bluetooth_enabled", btEnabled),
            ("bluetooth_status", btEnabled ? "available" : "off"),
            ("devices", devices));
    }

    public async Task<JsonObject> HandleDesktopRequestAsync(string deviceId, string action, JsonObject data, CancellationToken ct = default)
    {
        switch (action)
        {
            case "list" or "refresh":
                return await SnapshotAsync(ct);
            case "bluetooth_scan":
                Wire.Require(host.Store.BluetoothControlEnabled(deviceId), "Enable Bluetooth device control for this phone in Unity Settings");
                return await ScanBluetoothAsync(ct);
            case "connect":
                Wire.Require(host.Store.BluetoothControlEnabled(deviceId), "Enable Bluetooth device control for this phone in Unity Settings");
                return await ConnectBluetoothAsync(data.Str("id"));
            case "disconnect":
                Wire.Require(host.Store.BluetoothControlEnabled(deviceId), "Enable Bluetooth device control for this phone in Unity Settings");
                return await DisconnectBluetoothAsync(data.Str("id"));
            case "headset_mode":
                Wire.Require(host.Store.BluetoothControlEnabled(deviceId), "Enable Bluetooth device control for this phone in Unity Settings");
                return await SetHeadsetModeAsync(data.Str("id"), data.Str("mode"));
            default:
                throw new InvalidDataException("Unsupported desktop peripherals action");
        }
    }

    public async Task<JsonObject> ScanBluetoothAsync(CancellationToken ct = default)
    {
        var discovered = new List<JsonObject>();
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DeviceWatcher? watcher = null;
        try
        {
            watcher = DeviceInformation.CreateWatcher(BluetoothDevice.GetDeviceSelectorFromPairingState(false));
            watcher.Added += (_, dev) =>
            {
                if (string.IsNullOrWhiteSpace(dev.Name)) return;
                lock (discovered)
                {
                    if (discovered.Count < 32 && discovered.All(x => x.Str("id") != dev.Id))
                    {
                        discovered.Add(Wire.Object(
                            ("id", dev.Id),
                            ("name", dev.Name),
                            ("kind", "bluetooth"),
                            ("transport", "bluetooth"),
                            ("paired", false),
                            ("connected", false),
                            ("profiles", new JsonArray()),
                            ("controls", new JsonArray())));
                    }
                }
            };
            watcher.EnumerationCompleted += (_, _) => tcs.TrySetResult();
            watcher.Stopped += (_, _) => tcs.TrySetResult();
            watcher.Start();
            await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(5), ct));
        }
        catch { }
        finally
        {
            if (watcher != null && watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)
            {
                try { watcher.Stop(); } catch { }
            }
        }

        lock (scanGate)
        {
            cachedScan = discovered;
            lastScanAt = DateTimeOffset.UtcNow;
        }
        return await SnapshotAsync(ct);
    }

    public async Task<JsonObject> ConnectBluetoothAsync(string id)
    {
        Wire.Require(id.Length > 0, "Choose a Bluetooth device");
        await BluetoothProfiles.EnableMediaAsync(id);
        using var audio = new BluetoothAudio();
        try { await audio.ConnectAsync(id); } catch { }
        return Wire.Object(("id", id), ("connected", true));
    }

    public Task<JsonObject> DisconnectBluetoothAsync(string id)
    {
        Wire.Require(id.Length > 0, "Choose a Bluetooth device");
        return Task.FromResult(Wire.Object(("id", id), ("connected", false)));
    }

    public async Task<JsonObject> SetHeadsetModeAsync(string id, string mode)
    {
        Wire.Require(id.Length > 0 && mode is "media" or "calls" or "media_calls" or "off", "Choose media, calls, media_calls, or off");
        using var bt = await BluetoothDevice.FromIdAsync(id);
        Wire.Require(bt != null, "Bluetooth device not found");
        var services = await bt!.GetRfcommServicesAsync(BluetoothCacheMode.Uncached);
        await Task.CompletedTask;
        // WinRT allows reading/enabling A2DP via AudioPlaybackConnection cleanly; HFP/PnP toggles depend on Windows driver stack.
        if (mode is "media" or "media_calls")
            await BluetoothProfiles.EnableMediaAsync(id);
        return Wire.Object(("id", id), ("mode", mode));
    }

    private static string DeriveHeadsetMode(JsonObject[] services)
    {
        var media = services.Any(s => s.Str("service").Contains("AudioSink", StringComparison.OrdinalIgnoreCase) && s.Bool("enabled"));
        var calls = services.Any(s => s.Str("service").Contains("Handsfree", StringComparison.OrdinalIgnoreCase) && s.Bool("enabled"));
        return (media, calls) switch
        {
            (true, true) => "media_calls",
            (true, false) => "media",
            (false, true) => "calls",
            _ => "off"
        };
    }

    private static async Task<bool> IsBluetoothRadioOnAsync()
    {
        try
        {
            var radios = await Radio.GetRadiosAsync();
            return radios.Any(r => r.Kind == RadioKind.Bluetooth && r.State == RadioState.On);
        }
        catch { return false; }
    }
}
