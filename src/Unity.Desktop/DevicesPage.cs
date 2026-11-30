using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

public sealed partial class MainWindow
{
    private StackPanel? pcDevicesPanel, phoneDevicesPanel;
    private JsonObject? latestPcPeripherals;

    private void BuildDevices()
    {
        PageHeading("Devices", "View and manage Bluetooth audio headsets, cameras, storage, and peripherals connected to Windows or your phone.");

        var pcGroup = Ui.Group(page, "This PC's peripherals", "Includes Windows Bluetooth devices, USB webcams, storage devices, and wired audio outputs.");
        var pcToolbar = Ui.Stack(8, true);
        pcToolbar.Children.Add(Ui.Button("Refresh", () => _ = RunAsync(() => RefreshPcPeripheralsAsync(scan: false)), true));
        pcToolbar.Children.Add(Ui.Button("Scan Bluetooth", () => _ = RunAsync(() => RefreshPcPeripheralsAsync(scan: true))));
        Ui.AddRow(pcGroup, Ui.Row("Windows peripherals", "Scan nearby Bluetooth devices or inspect connected hardware.", pcToolbar));
        pcDevicesPanel = Ui.Stack(8);
        pcGroup.Children.Add(pcDevicesPanel);

        var phoneGroup = Ui.Group(page, "Phone peripherals", "Requires Bluetooth and Nearby devices permission on Android.");
        if (selectedId != null)
        {
            var btControl = new ToggleSwitch
            {
                IsOn = host.Store.BluetoothControlEnabled(selectedId),
                IsEnabled = !demo,
                OnContent = "",
                OffContent = ""
            };
            btControl.Toggled += (_, _) => _ = RunAsync(() => { host.Store.SetBluetoothControl(selectedId!, btControl.IsOn); return Task.CompletedTask; });
            Ui.AddRow(phoneGroup, Ui.Row("Allow this phone to control Windows Bluetooth devices", "When enabled, Android Unity may connect, disconnect, or change headset mode on PC peripherals.", btControl));
        }

        var phoneToolbar = Ui.Stack(8, true);
        phoneToolbar.Children.Add(ActionButton("Refresh phone", "peripherals", "list", () => new JsonObject(), accent: true));
        phoneToolbar.Children.Add(ActionButton("Scan on phone", "peripherals", "bluetooth_scan", () => new JsonObject()));
        Ui.AddRow(phoneGroup, Ui.Row("Android peripherals", "Query or scan Bluetooth devices currently seen by your phone.", phoneToolbar));
        phoneDevicesPanel = Ui.Stack(8);
        phoneGroup.Children.Add(phoneDevicesPanel);

        RenderDevicesPage();
        if (!demo) _ = RunAsync(() => RefreshPcPeripheralsAsync(scan: false));
    }

    private async Task RefreshPcPeripheralsAsync(bool scan)
    {
        if (demo) return;
        latestPcPeripherals = scan
            ? await services.Peripherals.ScanBluetoothAsync()
            : await services.Peripherals.SnapshotAsync();
        if (selectedId != null) host.PublishLocalState(selectedId, "desktop_peripherals", latestPcPeripherals);
        DispatcherQueue.TryEnqueue(RenderDevicesPage);
    }

    private void RefreshPeripheralsPage()
    {
        if (currentPage == "Devices") RenderDevicesPage();
    }

    private void RenderDevicesPage()
    {
        if (pcDevicesPanel == null || phoneDevicesPanel == null || currentPage != "Devices") return;

        pcDevicesPanel.Children.Clear();
        var pcState = demo
            ? Wire.Object(("bluetooth_enabled", true), ("devices", new JsonArray(
                Wire.Object(("id", "pc-headset"), ("name", "Sony WH-1000XM5"), ("address", "AA:BB:CC:11:22:33"), ("kind", "audio"), ("transport", "bluetooth"), ("connected", true), ("headset_mode", "media_calls"), ("controls", new JsonArray("connect", "disconnect", "headset_mode"))),
                Wire.Object(("id", "pc-cam"), ("name", "Integrated USB Camera"), ("kind", "camera"), ("transport", "usb"), ("connected", true), ("controls", new JsonArray())))))
            : (latestPcPeripherals ?? State["desktop_peripherals"] as JsonObject);

        var pcList = (pcState?["devices"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        if (pcList.Length == 0)
        {
            pcDevicesPanel.Children.Add(new Border { Padding = new(16), Child = Ui.Text("Click Refresh to enumerate Windows peripherals.", 13, dim: true) });
        }
        else
        {
            foreach (var dev in pcList)
            {
                var devId = dev.Str("id");
                var name = dev.Str("name", devId);
                var kind = dev.Str("kind");
                var transport = dev.Str("transport");
                var connected = dev.Bool("connected");
                var mode = dev.Str("headset_mode");
                var subtitle = $"{kind} · {transport}" + (connected ? " · Connected" : " · Disconnected") + (mode.Length > 0 ? $" · Mode: {mode}" : "");
                var actions = Ui.Stack(6, true);
                var controls = (dev["controls"] as JsonArray ?? []).Select(c => c?.GetValue<string>() ?? "").ToHashSet();
                if (controls.Contains("connect") && !demo)
                {
                    actions.Children.Add(Ui.Button(connected ? "Reconnect media" : "Connect", () => _ = RunAsync(async () =>
                    {
                        await services.Peripherals.ConnectBluetoothAsync(devId);
                        await RefreshPcPeripheralsAsync(false);
                    })));
                }
                if (controls.Contains("headset_mode") && !demo)
                {
                    actions.Children.Add(Ui.Button("Media + Calls", () => _ = RunAsync(async () =>
                    {
                        await services.Peripherals.SetHeadsetModeAsync(devId, "media_calls");
                        await RefreshPcPeripheralsAsync(false);
                    })));
                }
                pcDevicesPanel.Children.Add(Ui.Row(name, subtitle, actions.Children.Count > 0 ? actions : null));
            }
        }

        phoneDevicesPanel.Children.Clear();
        var phoneState = demo
            ? Wire.Object(("bluetooth_enabled", true), ("devices", new JsonArray(
                Wire.Object(("id", "ph-buds"), ("name", "Galaxy Buds2 Pro"), ("address", "11:22:33:44:55:66"), ("kind", "audio"), ("transport", "bluetooth"), ("connected", true), ("headset_mode", "media_calls"), ("controls", new JsonArray("connect", "disconnect", "headset_profile"))))))
            : (State["peripherals"] as JsonObject);
        var phoneList = (phoneState?["devices"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        if (phoneList.Length == 0)
        {
            phoneDevicesPanel.Children.Add(new Border { Padding = new(16), Child = Ui.Text(Can("peripherals") ? "No phone peripherals reported yet. Click Refresh phone." : "Enable Peripherals on both devices to view Android Bluetooth devices.", 13, dim: true) });
        }
        else
        {
            foreach (var dev in phoneList)
            {
                var devId = dev.Str("id");
                var address = dev.Str("address");
                var name = dev.Str("name", devId);
                var connected = dev.Bool("connected");
                var mode = dev.Str("headset_mode");
                var subtitle = $"{dev.Str("kind")} · {(address.Length > 0 ? address : dev.Str("transport"))} · {(connected ? "Connected" : "Disconnected")}" + (mode.Length > 0 ? $" · {mode}" : "");
                var actions = Ui.Stack(6, true);
                var toggleAction = connected ? "bluetooth_disconnect" : "bluetooth_connect";
                var toggleBtn = Ui.Button(connected ? "Disconnect" : "Connect", () => _ = RunAsync(() => CommandAsync("peripherals", toggleAction, Wire.Object(("id", devId), ("address", address)))));
                toggleBtn.IsEnabled = !demo && Can("peripherals");
                actions.Children.Add(toggleBtn);
                foreach (var (lbl, prof) in new[] { ("Media", "media"), ("Calls", "calls"), ("LE Audio", "le_audio") })
                {
                    var b = Ui.Button(lbl, () => _ = RunAsync(() => CommandAsync("peripherals", "headset_profile", Wire.Object(("id", devId), ("address", address), ("profile", prof)))));
                    b.IsEnabled = !demo && Can("peripherals");
                    actions.Children.Add(b);
                }
                phoneDevicesPanel.Children.Add(Ui.Row(name, subtitle, actions));
            }
        }
    }
}
