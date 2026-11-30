using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Windows;

public sealed partial class MainWindow
{
    internal void OpenApplication(JsonObject request)
    {
        switch (request.Str("app"))
        {
            case "phone": OpenPhone(request.Str("device")); break;
            case "messages": OpenMessages(request.Str("device"), request.Str("recipient")); break;
            default: AppWindow.Show(); Activate(); break;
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
