using System.Text.Json.Nodes;
using Unity.Core;
using Unity.Platform;

namespace Unity.Desktop;

public sealed partial class MainWindow
{
    private StackPanel? wellbeingPanel, healthPanel;

    private void BuildWellBeing()
    {
        PageHeading("WellBeing", "View combined Windows + Phone screen time (deduplicated for overlapping usage) and Unity Health records.");

        var wbGroup = Ui.Group(page, "Combined Digital Wellbeing", "Unity tracks active Windows intervals locally and subtracts overlapping time when you use both devices simultaneously.");
        var wbActions = Ui.Stack(8, true);
        wbActions.Children.Add(ActionButton("Refresh phone", "wellbeing", "read", () => new JsonObject(), accent: true));
        var pushBtn = Ui.Button("Sync summary to phone", () => _ = RunAsync(async () =>
        {
            var payload = services.WellBeing.BuildSummaryPayload(State["wellbeing"] as JsonObject);
            await CommandAsync("wellbeing", "summary", payload);
            ShowNotice("Summary synced", "Sent today's combined PC + Phone breakdown to Android.");
        }));
        featureButtons.Add((pushBtn, "wellbeing"));
        wbActions.Children.Add(pushBtn);
        Ui.AddRow(wbGroup, Ui.Row("Screen time controls", "Push your Windows usage summary so phone and PC show the same totals.", wbActions));
        wellbeingPanel = Ui.Stack(10);
        wbGroup.Children.Add(wellbeingPanel);

        var healthGroup = Ui.Group(page, "Unity Health", "Daily steps, heart rate, sleep, and activity records from Android Health Connect / Unity Health.");
        var healthActions = Ui.Stack(8, true);
        healthActions.Children.Add(ActionButton("Refresh health", "health", "status", () => new JsonObject(), accent: true));
        healthActions.Children.Add(ActionButton("Recent records", "health", "page", () => Wire.Object(("offset", 0), ("limit", 25))));
        Ui.AddRow(healthGroup, Ui.Row("Health metrics", "Read daily health summary and recent records from your paired phone.", healthActions));
        healthPanel = Ui.Stack(10);
        healthGroup.Children.Add(healthPanel);

        RenderWellBeing();
        if (!demo)
        {
            if (Can("wellbeing")) _ = RunAsync(() => CommandAsync("wellbeing", "read"));
            if (Can("health")) _ = RunAsync(() => CommandAsync("health", "status"));
        }
    }

    private void RefreshWellBeing()
    {
        if (currentPage == "WellBeing") RenderWellBeing();
    }

    private void RenderWellBeing()
    {
        if (wellbeingPanel == null || healthPanel == null || currentPage != "WellBeing") return;
        wellbeingPanel.Children.Clear();
        healthPanel.Children.Clear();

        var phoneWb = demo ? PreviewPhoneWellBeing() : State["wellbeing"] as JsonObject;
        var breakdown = services.WellBeing.ComputeCombined(phoneWb);
        var metrics = new Controls.AdaptiveGrid { MinimumColumnWidth = 170, Gap = 12, MaximumColumns = 4 };
        metrics.Margin = new(16, 4, 16, 8);
        foreach (var (label, value) in new[]
        {
            ("Combined today", FormatDurationMs(breakdown.CombinedMs)),
            ("Windows PC", FormatDurationMs(breakdown.DesktopTotalMs)),
            ("Phone", FormatDurationMs(breakdown.PhoneTotalMs)),
            ("Overlap deducted", FormatDurationMs(breakdown.OverlapMs))
        })
        {
            var card = Ui.Stack(4);
            card.Children.Add(Ui.Text(label, 12, dim: true));
            card.Children.Add(Ui.Text(value, 18, true));
            metrics.Children.Add(Ui.Card(card, 14));
        }
        wellbeingPanel.Children.Add(metrics);

        if (breakdown.PhoneApps.Length > 0)
        {
            wellbeingPanel.Children.Add(new Border { Padding = new(16, 4, 16, 0), Child = Ui.Text("Top phone apps today", 14, true) });
            foreach (var app in breakdown.PhoneApps.Take(8))
                wellbeingPanel.Children.Add(Ui.Row(app.Name, app.App, Ui.Text(FormatDurationMs(app.DurationMs), 13, true)));
        }
        if (breakdown.DesktopApps.Length > 0)
        {
            wellbeingPanel.Children.Add(new Border { Padding = new(16, 4, 16, 0), Child = Ui.Text("Top Windows apps today", 14, true) });
            foreach (var app in breakdown.DesktopApps.Take(8))
                wellbeingPanel.Children.Add(Ui.Row(app.Name, app.App, Ui.Text(FormatDurationMs(app.DurationMs), 13, true)));
        }

        var healthState = demo ? PreviewHealth() : State["health"] as JsonObject;
        if (healthState == null)
        {
            healthPanel.Children.Add(new Border { Padding = new(16), Child = Ui.Text(Can("health") ? "Click Refresh health to load metrics." : "Enable Health in Android Unity and Settings to view Health records.", 13, dim: true) });
            return;
        }

        var healthMetrics = new Controls.AdaptiveGrid { MinimumColumnWidth = 160, Gap = 12, MaximumColumns = 4 };
        healthMetrics.Margin = new(16, 4, 16, 8);
        foreach (var (title, key, suffix) in new[]
        {
            ("Steps", "steps", ""),
            ("Calories", "calories", " kcal"),
            ("Sleep", "sleep_minutes", " min"),
            ("Heart rate", "heart_rate_bpm", " bpm")
        })
        {
            var valText = healthState[key] != null ? healthState[key]!.ToString() + suffix : "Unavailable";
            var box = Ui.Stack(4);
            box.Children.Add(Ui.Text(title, 12, dim: true));
            box.Children.Add(Ui.Text(valText, 18, true));
            healthMetrics.Children.Add(Ui.Card(box, 14));
        }
        healthPanel.Children.Add(healthMetrics);

        foreach (var rec in (healthState["records"] as JsonArray ?? []).OfType<JsonObject>().Take(12))
        {
            var label = rec.Str("label", rec.Str("type", "Record"));
            var value = rec.Str("value", rec["amount"]?.ToString() ?? "");
            var detail = rec.Str("time", rec.Str("unit"));
            healthPanel.Children.Add(Ui.Row(label, detail, Ui.Text(value, 13, true)));
        }
    }

    private static string FormatDurationMs(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}h {ts.Minutes}m";
        if (ts.TotalMinutes >= 1) return $"{ts.Minutes}m";
        return $"{ts.Seconds}s";
    }

    private static JsonObject PreviewPhoneWellBeing() => Wire.Object(
        ("total_ms", 5_400_000L),
        ("apps", new JsonArray(
            Wire.Object(("package", "org.mozilla.firefox"), ("name", "Firefox"), ("screen_time_ms", 2_700_000L)),
            Wire.Object(("package", "com.whatsapp"), ("name", "WhatsApp"), ("screen_time_ms", 1_500_000L)),
            Wire.Object(("package", "com.spotify.music"), ("name", "Spotify"), ("screen_time_ms", 1_200_000L)))));

    private static JsonObject PreviewHealth() => Wire.Object(
        ("steps", 6420),
        ("calories", 380),
        ("sleep_minutes", 455),
        ("heart_rate_bpm", 68),
        ("records", new JsonArray(
            Wire.Object(("label", "Morning walk"), ("value", "3.2 km"), ("time", "07:45")),
            Wire.Object(("label", "Resting heart rate"), ("value", "62 bpm"), ("time", "06:30")))));
}
