using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

public sealed partial class MainWindow
{
    private ToggleSwitch? phoneHotspot;
    private ToggleSwitch? reconnectAudio;
    private StackPanel? phoneBluetoothDevices;
    private bool refreshingConnectivity, hotspotTriggerPending;
    private readonly HashSet<string> bluetoothTriggersPending = [];

    private void BuildConnectivity()
    {
        PageHeading("Connectivity", "Mobile hotspot and connected Bluetooth devices are reported by your phone. Enable Phone connectivity and Nearby devices in Unity on Android.");
        var native = Ui.Group(page, "Windows Bluetooth phone connection", "Unity data, media audio and cellular call audio are separate connections. Android Bluetooth settings may show Paired while Unity data is connected.");
        var nativePhones = new ComboBox { PlaceholderText = "Choose paired phone", MinWidth = 180 };
        global::Windows.Devices.Enumeration.DeviceInformation[] audioDevices = [];
        async Task FindPhones()
        {
            audioDevices = await Unity.Platform.BluetoothProfiles.PairedAsync();
            nativePhones.ItemsSource = audioDevices.Select(d => d.Name).ToArray();
            var selected = Array.FindIndex(audioDevices, d => d.Id == services.BluetoothAudio.SelectedPhone);
            nativePhones.SelectedIndex = selected >= 0 ? selected : audioDevices.Length > 0 ? 0 : -1;
        }
        var nativeButtons = Ui.Stack(8, true);
        nativeButtons.Children.Add(Ui.Button("Refresh", () => _ = RunAsync(FindPhones)));
        nativeButtons.Children.Add(Ui.Button("Connect phone audio", () => _ = RunAsync(async () => { Wire.Require(nativePhones.SelectedIndex >= 0, "Choose a paired phone"); await services.BluetoothAudio.ConnectPhoneAsync(audioDevices[nativePhones.SelectedIndex].Id); RefreshConnectivity(); })));
        nativeButtons.Children.Add(Ui.Button("Disconnect audio", () => services.BluetoothAudio.Disconnect()));
        nativeButtons.Children.Add(Ui.Button("Check phone profile", () => _ = RunAsync(async () =>
        {
            Wire.Require(nativePhones.SelectedIndex >= 0, "Choose a paired phone"); var profile = await Unity.Platform.BluetoothProfiles.InspectAsync(audioDevices[nativePhones.SelectedIndex].Id);
            ShowNotice("Windows Bluetooth profile", profile.Bool("mediaProfileEnabled") ? "The phone's media profile is enabled. Connect phone audio opens the receiver. Cellular call audio requires a separate hands-free profile." : "The phone is paired, but its media profile is disabled. Connect phone audio enables the built-in Windows Audio Source driver for this phone and opens its receiver.");
        })));
        nativeButtons.Children.Add(Ui.Button("Restart Unity Bluetooth", () => _ = RunAsync(services.Bluetooth.RestartAsync)));
        Ui.AddRow(native, Ui.Row("Paired Bluetooth phone", "This native Windows connection can play phone media through the PC; it works independently of the Unity Android app.", nativePhones));
        Ui.AddRow(native, new Border { Child = nativeButtons, Padding = new(16, 12, 16, 12) });
        labels["nativeBluetooth"] = Ui.Text(services.BluetoothAudio.Status, 12, dim: true); labels["nativeBluetooth"].Margin = new(16, 0, 16, 12); native.Children.Add(labels["nativeBluetooth"]);
        reconnectAudio = new ToggleSwitch { IsOn = services.BluetoothAudio.KeepConnected, OnContent = "", OffContent = "" };
        reconnectAudio.Toggled += (_, _) => { if (!refreshingConnectivity) services.BluetoothAudio.KeepConnected = reconnectAudio.IsOn; };
        Ui.AddRow(native, Ui.Row("Reconnect Bluetooth audio", "Connect the saved phone on Unity startup and retry when it returns. Disconnect audio turns this off.", reconnectAudio));
        labels["unityLinks"] = Ui.Text("", 12, dim: true); labels["unityLinks"].Margin = new(16, 0, 16, 12); native.Children.Add(labels["unityLinks"]);
        Ui.AddRow(native, Ui.Row("Cellular call audio", "This unpackaged build controls Android calls through Unity Phone. A Windows hands-free call microphone is not implemented; media audio does not carry cellular calls."));
        if (!demo) _ = RunAsync(FindPhones);
        hotspotTriggerPending = false; bluetoothTriggersPending.Clear();
        var hotspot = Ui.Group(page, "Mobile Hotspot", "Mobile hotspot changes use your Samsung keyword routines. The switch follows the phone’s reported state.");
        phoneHotspot = new ToggleSwitch { OnContent = "On", OffContent = "Off" };
        phoneHotspot.Toggled += (_, _) =>
        {
            if (refreshingConnectivity) return;
            var desired = phoneHotspot.IsOn;
            if (!Can("phone_connectivity") || !Can("samsung_routines") ||
                State["phone_connectivity"] is not JsonObject observed ||
                observed["hotspot_enabled"] is not JsonValue hotspotState || !hotspotState.TryGetValue<bool>(out var actual) || desired == actual) return;
            _ = RunAsync(async () =>
            {
                hotspotTriggerPending = true; RefreshConnectivity();
                try { await CommandAsync("samsung_routines", desired ? "hotspot_on" : "hotspot_off"); }
                finally { hotspotTriggerPending = false; RefreshConnectivity(); }
            });
        };
        Ui.AddRow(hotspot, Ui.Row("Mobile Hotspot", "Reported state; use the explicit on/off buttons below when state is unavailable.", phoneHotspot));
        Ui.AddRow(hotspot, Ui.Row("Update phone connections", "", ActionButton("Refresh", "phone_connectivity", "refresh")));
        phoneBluetoothDevices = Ui.Group(page, "Bluetooth devices connected to your phone", "Turn a connected device off to request disconnection. Create its device-specific Samsung routine first.");
        labels["connectivityState"] = Ui.Text("", 12, dim: true); page.Children.Add(labels["connectivityState"]);
        var sharing = Ui.Group(page, "Phone internet sharing");
        Ui.AddRow(sharing, Ui.Row("Internet sharing settings", "Review tethering settings on your phone.", ActionButton("Review on phone", "hotspot", "request_settings")));
        foreach (var (title, action) in new[] { ("Mobile hotspot on", "hotspot_on"), ("Mobile hotspot off", "hotspot_off") })
            Ui.AddRow(sharing, Ui.Row(title, "Uses your configured Samsung routine; execution is unconfirmed.", ActionButton("Send trigger", "samsung_routines", action)));
    }

    private void RefreshConnectivity()
    {
        if (currentPage != "Connectivity" || phoneHotspot is null || phoneBluetoothDevices is null) return;
        if (labels.TryGetValue("nativeBluetooth", out var nativeStatus)) nativeStatus.Text = services.BluetoothAudio.Status;
        if (labels.TryGetValue("unityLinks", out var linkStatus)) linkStatus.Text = "Unity data: " + (Selected?.Links.Length > 0 ? string.Join(" + ", Selected.Links) : "Disconnected") + " · Media audio: " + (services.BluetoothAudio.IsConnected ? "Connected" : "Disconnected") + " · Call audio: phone endpoints";
        refreshingConnectivity = true;
        try
        {
            if (reconnectAudio != null) reconnectAudio.IsOn = services.BluetoothAudio.KeepConnected;
            var state = Can("phone_connectivity") ? State["phone_connectivity"] as JsonObject ?? new() : new JsonObject();
            var hasHotspot = state["hotspot_enabled"] is JsonValue value && value.TryGetValue<bool>(out _);
            phoneHotspot.IsOn = hasHotspot && state.Bool("hotspot_enabled");
            phoneHotspot.OffContent = hasHotspot ? "Off" : "Unknown";
            phoneHotspot.IsEnabled = Can("phone_connectivity") && Can("samsung_routines") && hasHotspot && !hotspotTriggerPending;
            phoneBluetoothDevices.Children.Clear();
            var devices = state["devices"] as JsonArray ?? new();
            if (devices.Count == 0) Ui.AddRow(phoneBluetoothDevices, Ui.Row("No connected devices reported", state.Str("reason", "Enable Phone connectivity and allow Nearby devices on your phone.")));
            foreach (var device in devices)
            {
                var address = device.Str("address");
                var toggle = new ToggleSwitch { IsOn = true, OnContent = "Connected", OffContent = "Disconnected", IsEnabled = Can("samsung_routines") && !bluetoothTriggersPending.Contains(address) };
                toggle.Toggled += (_, _) =>
                {
                    if (refreshingConnectivity || toggle.IsOn) return;
                    _ = RunAsync(async () =>
                    {
                        bluetoothTriggersPending.Add(address); RefreshConnectivity();
                        try { await CommandAsync("samsung_routines", "disconnect_bluetooth_device", Wire.Object(("address", address))); }
                        finally { bluetoothTriggersPending.Remove(address); RefreshConnectivity(); }
                    });
                };
                ToolTipService.SetToolTip(toggle, "Samsung routine: UNITY_BLUETOOTH_DISCONNECT_" + address.Replace(":", ""));
                Ui.AddRow(phoneBluetoothDevices, Ui.Row(device.Str("name", "Bluetooth device"), address + (bluetoothTriggersPending.Contains(address) ? " · Trigger pending" : " · Reported connected"), toggle));
            }
            labels["connectivityState"].Text = state.Str("reason", "Connect and enable Phone connectivity on your phone.") + " " + activity;
        }
        finally { refreshingConnectivity = false; }
    }
}

