using System.Text.Json.Nodes;
using Unity.Core;
using Unity.Platform;

namespace Unity.Desktop;

public sealed partial class MainWindow
{
    private StackPanel? appsPanel;
    private string appsFilter = "";
    private bool appsScreenOff, appsResizable = true, appsUseDex;
    private JsonObject[] cachedPhoneApps = [];
    private string[] supportedDesktopModes = [];

    private void BuildApps()
    {
        PageHeading("Apps", "Launch Android apps in standalone windows, open Android Desktop or Samsung DeX, or pin phone apps to Windows.");
        var workspace = Ui.Group(page, "Desktop mode and window options", "Requires scrcpy and Shizuku authorization on Android.");
        var topActions = Ui.Stack(8, true);
        var openDesktop = Ui.Button("Open Android Desktop", () => _ = RunAsync(() => LaunchPhoneDisplayAsync(desktop: true, dex: false)), true);
        featureButtons.Add((openDesktop, "scrcpy"));
        topActions.Children.Add(openDesktop);

        var openDex = Ui.Button("Open Samsung DeX", () => _ = RunAsync(() => LaunchPhoneDisplayAsync(desktop: true, dex: true)));
        featureButtons.Add((openDex, "scrcpy"));
        topActions.Children.Add(openDex);

        var stopAll = Ui.Button("Stop all app windows", () =>
        {
            if (selectedId != null) services.StopScrcpy(selectedId);
            RefreshApps();
        });
        topActions.Children.Add(stopAll);
        Ui.AddRow(workspace, Ui.Row("Desktop workspace", "Open a virtual desktop window independently of your phone screen.", topActions));

        var keepOff = new ToggleSwitch { IsOn = appsScreenOff, IsEnabled = !demo, OnContent = "", OffContent = "" };
        keepOff.Toggled += (_, _) => appsScreenOff = keepOff.IsOn;
        Ui.AddRow(workspace, Ui.Row("Turn phone screen off while running", "Saves battery and keeps apps private on your phone desk.", keepOff));

        var resizable = new ToggleSwitch { IsOn = appsResizable, IsEnabled = !demo, OnContent = "", OffContent = "" };
        resizable.Toggled += (_, _) => appsResizable = resizable.IsOn;
        Ui.AddRow(workspace, Ui.Row("Resizable virtual display", "Allow scrcpy virtual windows to adapt cleanly on resize.", resizable));

        var dexDefault = new ToggleSwitch { IsOn = appsUseDex, IsEnabled = !demo, OnContent = "", OffContent = "" };
        dexDefault.Toggled += (_, _) => appsUseDex = dexDefault.IsOn;
        Ui.AddRow(workspace, Ui.Row("Launch apps into Samsung DeX when available", "Prefer Samsung DeX desktop mode over standard Android desktop.", dexDefault));

        var catalogBar = Ui.Group(page, "Phone applications");
        var search = Ui.Entry("Filter installed apps by name or package", 280);
        search.Text = appsFilter;
        search.TextChanged += (_, _) => { appsFilter = search.Text; RenderAppsGrid(); };
        var refreshBtn = Ui.Button("Refresh apps", () => _ = RunAsync(LoadPhoneAppsAsync), true);
        featureButtons.Add((refreshBtn, "apps"));
        Ui.AddRow(catalogBar, EntryRow(search, refreshBtn));

        appsPanel = Ui.Stack(12);
        page.Children.Add(appsPanel);

        if (demo)
        {
            cachedPhoneApps = PreviewPhoneApps();
            supportedDesktopModes = ["android", "samsung_dex"];
            RenderAppsGrid();
        }
        else if (Can("apps"))
        {
            RenderAppsGrid();
            _ = RunAsync(LoadPhoneAppsAsync);
        }
        else
        {
            Ui.Empty(appsPanel, "\uE71D", "Phone apps unavailable", "Connect your phone and enable Apps and scrcpy in Unity Settings.");
        }
    }

    private async Task LoadPhoneAppsAsync()
    {
        if (demo)
        {
            cachedPhoneApps = PreviewPhoneApps();
            RenderAppsGrid();
            return;
        }
        var device = selectedId;
        var res = await CommandAsync("apps", "list");
        if (device != selectedId || currentPage != "Apps") return;
        cachedPhoneApps = (res["apps"] as JsonArray ?? []).OfType<JsonObject>().OrderBy(a => a.Str("name")).ToArray();
        supportedDesktopModes = (res["desktop_modes"] as JsonArray ?? []).Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToArray();
        RenderAppsGrid();
        _ = FetchMissingAppIconsAsync(device!);
    }

    private async Task FetchMissingAppIconsAsync(string device)
    {
        foreach (var app in cachedPhoneApps.Take(48))
        {
            if (device != selectedId || currentPage != "Apps" || !Can("apps")) return;
            var pkg = app.Str("package");
            if (!PhoneAppShortcuts.IsSafePackage(pkg)) continue;
            if (services.AppShortcuts.GetCachedIcon(device, pkg) != null) continue;
            try
            {
                var session = host.Select(device, "apps");
                var iconRes = await session.CommandAsync("apps", "icon", Wire.Object(("package", pkg)), timeout: TimeSpan.FromSeconds(10));
                var b64 = iconRes.Str("png", iconRes.Str("icon"));
                if (b64.Length > 0)
                {
                    services.AppShortcuts.SaveIconBase64(device, pkg, b64);
                    if (device == selectedId && currentPage == "Apps") RenderAppsGrid();
                }
            }
            catch { }
        }
    }

    private void RefreshApps()
    {
        if (currentPage == "Apps") RenderAppsGrid();
    }

    private void RenderAppsGrid()
    {
        if (appsPanel == null || currentPage != "Apps") return;
        appsPanel.Children.Clear();
        var filtered = string.IsNullOrWhiteSpace(appsFilter)
            ? cachedPhoneApps
            : cachedPhoneApps.Where(a =>
                a.Str("name").Contains(appsFilter, StringComparison.OrdinalIgnoreCase) ||
                a.Str("package").Contains(appsFilter, StringComparison.OrdinalIgnoreCase)).ToArray();

        if (filtered.Length == 0)
        {
            Ui.Empty(appsPanel, "\uE71D", cachedPhoneApps.Length == 0 ? "No apps loaded yet" : "No matching apps",
                cachedPhoneApps.Length == 0 ? "Click Refresh apps to load applications from your phone." : "Clear the search box to see all apps.");
            return;
        }

        if (selectedId != null && !demo)
        {
            var running = services.ActiveMirrors(selectedId);
            if (running.Length > 0)
                appsPanel.Children.Add(Ui.Text($"Active scrcpy windows: {running.Length}", 13, true));
        }

        var grid = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Stretch };
        appsPanel.Children.Add(grid);
        foreach (var app in filtered.Take(120))
        {
            var pkg = app.Str("package");
            var name = app.Str("name", pkg);
            var cardContent = Ui.Stack(10);
            cardContent.Width = 228;

            var top = Ui.Stack(10, true);
            var iconFrame = new Border { Width = 36, Height = 36, CornerRadius = new(8), Background = Ui.Brush("UnityInset") };
            var cachedIcon = selectedId != null ? services.AppShortcuts.GetCachedIcon(selectedId, pkg) : null;
            if (cachedIcon != null)
            {
                try
                {
                    var img = new Image { Width = 32, Height = 32, Stretch = Stretch.Uniform };
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(cachedIcon);
                    bmp.EndInit();
                    bmp.Freeze();
                    img.Source = bmp;
                    iconFrame.Child = img;
                }
                catch { iconFrame.Child = new FontIcon { Glyph = "\uE71D", FontSize = 18 }; }
            }
            else
            {
                iconFrame.Child = new FontIcon { Glyph = "\uE71D", FontSize = 18 };
            }
            top.Children.Add(iconFrame);

            var titles = Ui.Stack(2);
            var label = Ui.Text(name, 14, true);
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.TextWrapping = TextWrapping.NoWrap;
            label.MaxWidth = 170;
            var sub = Ui.Text(pkg, 11, dim: true);
            sub.TextTrimming = TextTrimming.CharacterEllipsis;
            sub.TextWrapping = TextWrapping.NoWrap;
            sub.MaxWidth = 170;
            titles.Children.Add(label);
            titles.Children.Add(sub);
            top.Children.Add(titles);
            cardContent.Children.Add(top);

            var rowBtns = Ui.Stack(8, true);
            var openBtn = Ui.Button("Open", () => _ = RunAsync(() => LaunchPhoneDisplayAsync(pkg, name, desktop: true, dex: appsUseDex)), true);
            featureButtons.Add((openBtn, "scrcpy"));
            openBtn.IsEnabled = demo || Can("scrcpy");
            rowBtns.Children.Add(openBtn);

            var pinned = PhoneAppShortcuts.IsPinned(name, pkg);
            var pinBtn = Ui.Button(pinned ? "Unpin" : "Pin", () =>
            {
                if (demo)
                {
                    ShowNotice("Preview", "Pinning creates a Windows Start Menu shortcut when running normally.");
                    return;
                }
                Wire.Require(selectedId != null, "Select a paired phone first");
                if (PhoneAppShortcuts.IsPinned(name, pkg))
                {
                    PhoneAppShortcuts.Unpin(name, pkg);
                    ShowNotice("Shortcut removed", $"{name} was unpinned from Windows Start Menu.");
                }
                else
                {
                    var icon = services.AppShortcuts.GetCachedIcon(selectedId!, pkg);
                    var path = PhoneAppShortcuts.Pin(selectedId!, pkg, name, desktopMode: true, samsungDex: appsUseDex, iconPngPath: icon);
                    ShowNotice("Pinned to Start Menu", $"Created {System.IO.Path.GetFileName(path)}");
                }
                RenderAppsGrid();
            });
            rowBtns.Children.Add(pinBtn);
            cardContent.Children.Add(rowBtns);

            var card = Ui.Card(cardContent, 12);
            card.Margin = new(0, 0, 12, 12);
            grid.Children.Add(card);
        }
    }

    private async Task LaunchPhoneDisplayAsync(string package = "", string appName = "", bool desktop = true, bool dex = false)
    {
        if (demo)
        {
            ShowNotice("Preview mode", "Launching Android windows uses scrcpy on a real paired Android device.");
            return;
        }
        var id = selectedId ?? throw new IOException("Pair your phone first");
        if (Can("unlock"))
        {
            try { await UnlockDeviceAsync(id); } catch { }
        }
        var opts = new ScrcpySession.ScrcpyOptions(
            Control: true,
            App: package,
            Title: appName.Length > 0 ? $"Unity · {appName}" : "",
            Desktop: desktop,
            DesktopMode: dex ? "samsung_dex" : (desktop ? "android" : ""),
            Resizable: appsResizable,
            ScreenOff: appsScreenOff);
        await services.StartScrcpyAsync(host.Select(id, "scrcpy"), opts);
        activity = package.Length > 0 ? $"Opened {appName}" : (dex ? "Opened Samsung DeX" : "Opened Android Desktop");
        RefreshApps();
    }

    private static JsonObject[] PreviewPhoneApps() =>
    [
        Wire.Object(("package", "org.mozilla.firefox"), ("name", "Firefox")),
        Wire.Object(("package", "com.spotify.music"), ("name", "Spotify")),
        Wire.Object(("package", "com.whatsapp"), ("name", "WhatsApp")),
        Wire.Object(("package", "com.google.android.apps.maps"), ("name", "Maps")),
        Wire.Object(("package", "md.obsidian"), ("name", "Obsidian")),
        Wire.Object(("package", "org.videolan.vlc"), ("name", "VLC")),
    ];
}
