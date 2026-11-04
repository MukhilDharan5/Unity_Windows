using System.Text.Json.Nodes;
using Unity.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;

namespace Unity.Platform;

public static class BluetoothDiagnostics
{
    public static async Task<JsonObject> InspectAsync(string phoneName)
    {
        var devices = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true));
        var matches = devices.Where(d => d.Name == phoneName).ToArray();
        Wire.Require(matches.Length == 1, "Choose the exact paired phone name; no unique match was found");
        using var phone = await BluetoothDevice.FromIdAsync(matches[0].Id);
        Wire.Require(phone != null, "Windows could not open the paired phone");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var result = await phone!.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask(deadline.Token);
        var report = Wire.Object(("phone", phone.Name), ("paired", phone.DeviceInformation.Pairing.IsPaired), ("connection", phone.ConnectionStatus.ToString()), ("service_discovery", result.Error.ToString()));
        var services = new JsonArray(); report["services"] = services;
        foreach (var service in result.Services)
        {
            using (service)
            {
                var entry = Wire.Object(("uuid", service.ServiceId.Uuid.ToString())); services.Add(entry);
                // An authenticated connection to Android's standard Object Push service
                // verifies the bond. Send no OBEX request, file or user data.
                if (service.ServiceId.Uuid != RfcommServiceId.ObexObjectPush.Uuid) continue;
                using var socket = new StreamSocket();
                try
                {
                    await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName, SocketProtectionLevel.BluetoothEncryptionWithAuthentication).AsTask(deadline.Token);
                    entry["authenticated_connection"] = true;
                }
                catch (Exception e) { entry["authenticated_connection"] = false; entry["error"] = e.GetType().Name + ": " + e.Message; }
            }
        }
        return report;
    }
}
