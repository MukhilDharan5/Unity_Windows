using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Unity.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace Unity.Platform;

/// <summary>Inspect or enable the existing Windows audio-source service for one bonded phone.</summary>
public static class BluetoothProfiles
{
    public static readonly Guid AudioSource = new("0000110a-0000-1000-8000-00805f9b34fb");
    [StructLayout(LayoutKind.Sequential)] private struct SystemTime { public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DeviceInfo
    {
        public uint Size; public ulong Address; public uint Class;
        [MarshalAs(UnmanagedType.Bool)] public bool Connected;
        [MarshalAs(UnmanagedType.Bool)] public bool Remembered;
        [MarshalAs(UnmanagedType.Bool)] public bool Authenticated;
        public SystemTime LastSeen, LastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string Name;
    }
    public static async Task<DeviceInformation[]> PairedAsync() => (await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true))).ToArray();
    private static async Task<DeviceInfo> InfoAsync(string deviceId, CancellationToken ct = default)
    {
        using var phone = await BluetoothDevice.FromIdAsync(deviceId).AsTask(ct).ConfigureAwait(false);
        Wire.Require(phone != null && phone.DeviceInformation.Pairing.IsPaired, "Choose a phone already paired in Windows");
        var info = new DeviceInfo { Size = (uint)Marshal.SizeOf<DeviceInfo>(), Address = phone!.BluetoothAddress, Name = "" };
        var result = BluetoothGetDeviceInfo(IntPtr.Zero, ref info); if (result != 0) throw new Win32Exception((int)result);
        Wire.Require(info.Authenticated, "Pair this phone in Windows Bluetooth settings first"); return info;
    }
    private static Guid[] Installed(ref DeviceInfo info)
    {
        uint count = 64; var values = new Guid[count]; var result = BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref count, values);
        if (result != 0) throw new Win32Exception((int)result); return values.Take((int)count).ToArray();
    }
    public static async Task<JsonObject> InspectAsync(string deviceId)
    {
        var info = await InfoAsync(deviceId); var services = Installed(ref info);
        return Wire.Object(("phone", info.Name), ("paired", info.Authenticated), ("connected", info.Connected), ("mediaProfileEnabled", services.Contains(AudioSource)), ("services", new JsonArray(services.Select(g => (JsonNode)JsonValue.Create(g.ToString())!).ToArray())));
    }
    public static async Task EnableMediaAsync(string deviceId, CancellationToken ct = default)
    {
        var info = await InfoAsync(deviceId, ct).ConfigureAwait(false); if (Installed(ref info).Contains(AudioSource)) return;
        ct.ThrowIfCancellationRequested();
        var service = AudioSource; var result = BluetoothSetServiceState(IntPtr.Zero, ref info, ref service, 1);
        if (result != 0) throw new Win32Exception((int)result, result == 5 ? "Windows requires administrator approval to enable this phone's media profile. Open its Bluetooth device properties and enable Audio Source." : "Windows could not enable this phone's Audio Source service: " + new Win32Exception((int)result).Message);
    }
    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode)] private static extern uint BluetoothGetDeviceInfo(IntPtr radio, ref DeviceInfo info);
    [DllImport("bthprops.cpl")] private static extern uint BluetoothEnumerateInstalledServices(IntPtr radio, ref DeviceInfo info, ref uint count, [Out] Guid[] services);
    [DllImport("bthprops.cpl")] private static extern uint BluetoothSetServiceState(IntPtr radio, ref DeviceInfo info, ref Guid service, uint flags);
}
