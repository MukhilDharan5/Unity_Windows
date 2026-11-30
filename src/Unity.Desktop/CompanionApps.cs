using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

public sealed partial class MainWindow
{
    internal void OpenApplication(JsonObject request)
    {
        switch (request.Str("app"))
        {
            case "phone": OpenPhone(request.Str("device")); break;
            case "messages": OpenMessages(request.Str("device"), request.Str("recipient")); break;
            case "apps": Show(); Activate(); Navigate("Apps"); break;
            case "gallery": Show(); Activate(); Navigate("Photos"); break;
            case "wellbeing": Show(); Activate(); Navigate("WellBeing"); break;
            case "devices": Show(); Activate(); Navigate("Devices"); break;
            case "phone_app":
                Show(); Activate(); Navigate("Apps");
                var dev = request.Str("device");
                if (!string.IsNullOrEmpty(dev)) selectedId = dev;
                var pkg = request.Str("package");
                if (!string.IsNullOrEmpty(pkg))
                    _ = RunAsync(() => LaunchPhoneDisplayAsync(pkg, pkg, request.Bool("desktop", true), request.Str("desktop_mode") == "samsung_dex"));
                break;
            default: Show(); Activate(); break;
        }
    }
    private void OpenPhone(string? device)
    {
        if (phoneApp == null)
        {
            phoneApp = new(host, string.IsNullOrEmpty(device) ? selectedId : device, OpenMessages);
            phoneApp.Closed += (_, _) => phoneApp = null;
        }
        phoneApp.SelectDevice(device);
    }
    private void OpenMessages(string? device, string address = "")
    {
        if (messagesApp == null)
        {
            messagesApp = new(host, string.IsNullOrEmpty(device) ? selectedId : device, address, (id, number) => { OpenPhone(id); phoneApp?.StartCall(number); });
            messagesApp.Closed += (_, _) => messagesApp = null;
            messagesApp.SelectDevice(device);
        }
        else messagesApp.Compose(device, address);
    }
}

