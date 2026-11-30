using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Unity.Core;

namespace Unity.Windows;

public sealed partial class MainWindow
{
    private static string FormatDate(long time) { try { return DateTimeOffset.FromUnixTimeMilliseconds(time).LocalDateTime.ToString("g"); } catch { return ""; } }
    private void BuildNotifications()
    {
        PageHeading("Notifications", "Respond to the notifications shared by your phone.");
        page.Children.Add(ActionButton("Refresh", "notifications", "list")); livePanel = Ui.Stack(14); page.Children.Add(livePanel); RenderNotifications();
    }
    private void RenderNotifications()
    {
        if (livePanel == null || currentPage != "Notifications") return;
        var data = State["notifications"] as JsonObject ?? new(); var signature = data.ToJsonString();
        if ((livePanel.Tag as string) == signature) return; livePanel.Tag = signature; livePanel.Children.Clear();
        if (data.Count == 0) { Ui.Empty(livePanel, "\uE7F4", "All caught up", "Notifications from your phone will appear here. Enable notification sharing and Android notification access first."); return; }
        foreach (var n in data.Select(x => x.Value).OfType<JsonObject>().OrderByDescending(x => x.Num("timestamp")))
        {
            var id = n.Str("id"); var body = Ui.Stack(10); body.Children.Add(Ui.Text(n.Str("app_name", n.Str("app")), 12, dim: true));
            body.Children.Add(Ui.Text(n.Str("title"), 17, true)); var text = Ui.Text(n.Str("text")); text.IsTextSelectionEnabled = true; body.Children.Add(text);
            var actions = Ui.Stack(8); var controls = Ui.Stack(8, true);
            controls.Children.Add(ActionButton("Dismiss", "notifications", "dismiss", () => Wire.Object(("id", id))));
            foreach (var action in (n["actions"] as JsonArray ?? new()).OfType<JsonObject>())
            {
                var index = action.Str("id");
                if (action.Bool("reply"))
                {
                    var reply = Ui.Entry("Reply to " + n.Str("app_name", "notification")); actions.Children.Add(EntryRow(reply,
                        ActionButton("Reply", "notification_actions", "reply", () => Wire.Object(("id", id), ("action", index), ("text", reply.Text)))));
                }
                else controls.Children.Add(ActionButton(action.Str("title", "Open"), "notification_actions", "invoke", () => Wire.Object(("id", id), ("action", index))));
            }
            body.Children.Add(controls); body.Children.Add(actions); livePanel.Children.Add(Ui.Card(body, 20));
        }
    }
}
