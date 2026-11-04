using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Controls;
using Unity.Core;

namespace Unity.Windows;

public sealed partial class MainWindow
{
    private StackPanel? firefoxProfiles;
    private void BuildFirefox()
    {
        PageHeading("Firefox", "Continue saved pages, reading progress and media playback. Full checkpoints stay in Firefox.");
        firefoxProfiles = Ui.Stack(14); page.Children.Add(firefoxProfiles); RefreshFirefox();
    }
    private void RefreshFirefox()
    {
        if (currentPage != "Firefox" || firefoxProfiles == null) return;
        firefoxProfiles.Children.Clear(); var status = services.Firefox.Status();
        if (!status.Bool("enabled")) { Ui.Empty(firefoxProfiles, "\uE774", "Firefox continuity is off", "Enable it in Unity Settings and the Session Continuity extension."); return; }
        var profiles = status["profiles"] as JsonArray ?? new();
        if (profiles.Count == 0) { Ui.Empty(firefoxProfiles, "\uE774", "Waiting for Firefox", "Register the native host with scripts/register-firefox.ps1, open Firefox, then enable Connect to Unity in the extension."); return; }
        foreach (var profile in profiles)
        {
            var id = profile.Str("id"); var group = Ui.Group(firefoxProfiles, "Firefox profile " + id);
            Ui.AddRow(group, Ui.Row("Last active page", profile?["last_result"].Str("note") ?? "", Ui.Button("Restore last active", () => _ = RunAsync(() => { services.Firefox.Restore(id); return Task.CompletedTask; }))));
            foreach (var context in profile?["summary"]?["contexts"] as JsonArray ?? new())
            {
                var contextId = context.Str("id"); var restore = Ui.Button("Restore", () => _ = RunAsync(() => { services.Firefox.Restore(id, contextId); return Task.CompletedTask; }));
                restore.IsEnabled = !context.Bool("closed");
                var progress = context?["scrollProgress"]?.GetValue<double>();
                Ui.AddRow(group, Ui.Row(context.Str("url"), context.Bool("closed") ? "Closed in Firefox" : progress == null ? "Saved page" : $"Reading progress {progress:P0}", restore));
            }
        }
    }
}
