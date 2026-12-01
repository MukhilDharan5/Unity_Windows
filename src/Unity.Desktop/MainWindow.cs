using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Unity.Core;
using Unity.Platform;

namespace Unity.Desktop;

public sealed partial class MainWindow : ModernWindow
{
    private readonly UnityHost host;
    private readonly DesktopServices services;
    private readonly LocalTelemetryCollection localCollection;
    private readonly LocalApi localApi;
    private readonly bool demo;
    private readonly int listeningPort;
    private readonly bool bluetoothEnabled, startInBackground;
    private bool servicesStarted;
    private readonly Grid root = new();
    private readonly ListView navigation = new() { SelectionMode = SelectionMode.Single, Background = null, Margin = new(12, 14, 12, 8) };
    private readonly ComboBox devices = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(16, 8, 16, 0) };
    private readonly ComboBox compactDevices = new() { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(16, 10, 16, 0) };
    private readonly TextBlock pageTitle = Ui.Text("Overview", 20, true);
    private readonly InfoBar notice = new() { IsClosable = true, CornerRadius = new(Ui.CardRadius), Margin = new(20, 8, 20, 0) };
    private readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly StackPanel page = Ui.Stack(26);
    private Border? navigationSurface, contentSurface;
    private const double SidebarWidth = 260;
    private readonly Dictionary<string, TextBlock> labels = [];
    private readonly List<(Button Button, string Feature)> featureButtons = [];
    private StackPanel? livePanel;
    private DeviceView[] deviceViews = [];
    private string? selectedId;
    private string currentPage = "Overview", activity = "Transfers and actions will appear here.";
    private bool refreshingDevices, exiting, refreshQueued;
    private TrayIcon? tray;
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly HashSet<string> announced = [];
    private readonly Dictionary<string, JsonObject> pageCache = [];
    private Window? screenWindow;
    private string? screenDeviceId;
    private Image? screenImage;
    private byte[]? nextScreen;
    private bool renderingScreen;
    private PhoneWindow? phoneApp;
    private MessagesWindow? messagesApp;
    private DeviceView? Selected => deviceViews.FirstOrDefault(d => d.Id == selectedId);
    private JsonObject State => Selected?.State ?? new();
    private static readonly (string Title, string Glyph)[] Pages =
    [
        ("Overview", "\uE80A"),
        ("Notifications", "\uE7F4"),
        ("Files", "\uE8B7"),
        ("Photos", "\uEB9F"),
        ("Apps", "\uE71D"),
        ("Devices", "\uE772"),
        ("WellBeing", "\uE9D2"),
        ("Connectivity", "\uE701"),
        ("Media", "\uE8D6"),
        ("Remote Control", "\uE765"),
        ("Firefox", "\uE774"),
        ("Settings", "\uE713")
    ];
    public MainWindow(IdentityStore store, bool demo, bool background = false, int port = Wire.Port, bool enableBluetooth = true)
    {
        this.demo = demo; listeningPort = port; bluetoothEnabled = enableBluetooth; startInBackground = background;
        host = new(store); services = new(host); localCollection = new(store.Root);
        localApi = new(host) { Execute = ExecuteLocalAsync, SystemExecute = ExecuteSystemLocalAsync };
        services.Toasts.ShowFallbackBalloon = (t, b) => DispatcherQueue.TryEnqueue(() => tray?.Notify(t, b));
        services.Toasts.CopyVerificationCode = code => DispatcherQueue.TryEnqueue(() => CopyVerificationCodeWithoutEcho(code));
        services.Toasts.OpenFile = path => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); } catch { } };
        services.Toasts.OpenFolder = folder => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true }); } catch { } };
        services.Toasts.OpenSafeUrl = async url => { if (Wire.SafeUrl(url)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); await Task.CompletedTask; };
        services.Firefox.Changed += () => DispatcherQueue.TryEnqueue(RefreshFirefox);
        services.BluetoothAudio.Changed += () => DispatcherQueue.TryEnqueue(RefreshConnectivity);
        services.Bluetooth.Changed += QueueRefresh;
        var themeFile = Path.Combine(store.Root, "appearance.txt");
        if (File.Exists(themeFile) && int.TryParse(File.ReadAllText(themeFile), out var theme) && theme is >= 0 and <= 2) Ui.Palette = (Appearance)theme;
        Title = demo ? "Unity · Preview" : "Unity"; Width = 1180; Height = 820; MinWidth = 480; MinHeight = 480;
        root.RowDefinitions.Add(new() { Height = new(56) }); root.RowDefinitions.Add(new());
        root.ColumnDefinitions.Add(new() { Width = new(SidebarWidth) }); root.ColumnDefinitions.Add(new());
        navigationSurface = new Border { Background = Ui.Brush("UnitySidebar") }; Grid.SetRowSpan(navigationSurface, 2); root.Children.Add(navigationSurface);
        contentSurface = new Border { Background = Ui.Brush("UnityBackground") }; Grid.SetColumn(contentSurface, 1); Grid.SetRowSpan(contentSurface, 2); root.Children.Add(contentSurface);
        var header = new Grid();
        header.ColumnDefinitions.Add(new() { Width = new(SidebarWidth) }); header.ColumnDefinitions.Add(new());
        var brand = Ui.Text("Unity", 18, true); brand.Margin = new(24, 0, 0, 0); header.Children.Add(brand);
        pageTitle.FontSize = 17; pageTitle.Margin = new(28, 0, 0, 0); Grid.SetColumn(pageTitle, 1); header.Children.Add(pageTitle);
        Grid.SetColumnSpan(header, 2); root.Children.Add(header);
        var sidebar = new Grid(); sidebar.RowDefinitions.Add(new() { Height = GridLength.Auto }); sidebar.RowDefinitions.Add(new()); sidebar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        sidebar.Children.Add(devices); Grid.SetRow(navigation, 1); sidebar.Children.Add(navigation);
        navigation.BorderThickness = new(0); navigation.SetResourceReference(ForegroundProperty, "UnityForeground");
        navigation.ItemContainerStyle = (Style)Application.Current.Resources["SidebarItemStyle"];
        foreach (var (title, glyph) in Pages)
        {
            var row = Ui.Stack(14, true); row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16, Width = 20 }); row.Children.Add(Ui.Text(title, 14));
            navigation.Items.Add(new ListViewItem { Content = row, Tag = title });
        }
        var footer = Ui.Text(demo ? "Preview · sample data" : "Your devices, together", 12, dim: true);
        footer.Margin = new(18);
        Grid.SetRow(footer, 2); sidebar.Children.Add(footer); Grid.SetRow(sidebar, 1); root.Children.Add(sidebar);
        var main = new Grid(); main.RowDefinitions.Add(new() { Height = GridLength.Auto }); main.RowDefinitions.Add(new() { Height = GridLength.Auto }); main.RowDefinitions.Add(new());
        AutomationProperties.SetName(compactDevices, "Selected phone"); main.Children.Add(compactDevices);
        Grid.SetRow(notice, 1); main.Children.Add(notice); Grid.SetRow(scroll, 2); main.Children.Add(scroll); Grid.SetColumn(main, 1); Grid.SetRow(main, 1); root.Children.Add(main);
        page.Margin = new(28, 20, 28, 32); page.MaxWidth = 1104; page.HorizontalAlignment = HorizontalAlignment.Stretch; scroll.Content = page;
        Content = root; ApplyPalette();
        var section = Ui.Button("☰", () => { var menu = new ContextMenu(); foreach (var (title, _) in Pages) { var item = new MenuItem { Header = title }; item.Click += (_, _) => Navigate(title); menu.Items.Add(item); } menu.PlacementTarget = header; menu.IsOpen = true; });
        AutomationProperties.SetName(section, "Sections"); section.Margin = new(12, 4, 0, 4); section.HorizontalAlignment = HorizontalAlignment.Left; header.Children.Add(section);
        void Reflow()
        {
            var compact = root.ActualWidth < 760; root.ColumnDefinitions[0].Width = new(compact ? 0 : SidebarWidth);
            sidebar.Visibility = compact ? Visibility.Collapsed : Visibility.Visible; navigationSurface.Visibility = sidebar.Visibility;
            header.ColumnDefinitions[0].Width = new(compact ? 58 : SidebarWidth); brand.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            section.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            compactDevices.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            page.Margin = new(compact ? 16 : 28, 20, compact ? 16 : 28, 28);
        }
        root.SizeChanged += (_, _) => Reflow();
        navigation.SelectionChanged += (_, _) => { if (navigation.SelectedItem is ListViewItem item) Navigate((string)item.Tag); };
        devices.SelectionChanged += (_, _) => { if (refreshingDevices) return; refreshingDevices = true; compactDevices.SelectedIndex = devices.SelectedIndex; refreshingDevices = false; screenWindow?.Close(); selectedId = devices.SelectedIndex >= 0 && devices.SelectedIndex < deviceViews.Length ? deviceViews[devices.SelectedIndex].Id : null; pageCache.Clear(); BuildPage(); };
        compactDevices.SelectionChanged += (_, _) => { if (!refreshingDevices) devices.SelectedIndex = compactDevices.SelectedIndex; };
        host.Changed += QueueRefresh; host.Log += App.WriteLog; host.Received += OnReceived;
        services.ScreenFrame += (id, bytes) => { if (id != screenDeviceId) return; nextScreen = bytes; DispatcherQueue.TryEnqueue(RenderScreen); };
        services.ConfirmShare = ConfirmShareAsync;
        Closing += (_, e) =>
        {
            if (!exiting && tray != null) { e.Cancel = true; Hide(); return; }
            if (messagesApp?.HasPendingSubmission == true) { e.Cancel = true; ShowNotice("A message is still submitting", "Wait for the submission before quitting."); }
        };
        Closed += async (_, _) =>
        {
            if (!demo) StopClipboardSync(); clock.Stop(); tray?.Dispose(); phoneApp?.Close(); messagesApp?.Close(); screenWindow?.Close();
            await localApi.DisposeAsync(); await localCollection.DisposeAsync(); await services.DisposeAsync(); await host.DisposeAsync(); Application.Current.Shutdown();
        };
        clock.Tick += (_, _) => { if (currentPage == "Settings") { RefreshPairing(); RefreshLocalCollection(); } }; clock.Start();
        navigation.SelectedIndex = 0; RefreshDevices();
        Loaded += (_, _) =>
        {
            Reflow(); StartServices();
        };
        root.AllowDrop = true;
        root.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        root.Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) SelectFiles(paths.Where(File.Exists)); };
        Ui.Shortcut(this, Key.Q, ExitApp); Ui.Shortcut(this, Key.P, () => Navigate("Settings"));
    }
    internal void StartServices()
    {
        // Services belong to the application lifetime. Theme changes and
        // window hide/show can reload WPF content and must not restart them.
        if (servicesStarted) return;
        servicesStarted = true;
        if (!demo && bluetoothEnabled) _ = StartBluetoothAsync();
        try { tray = new TrayIcon(Ui.Handle(this), BringToFront, ExitApp) { Actions = TrayActions }; } catch (Exception error) { App.WriteLog(error.Message); }
        if (!demo)
        {
            StartClipboardSync();
            try { host.Start(listeningPort); }
            catch (Exception error) { App.WriteLog("LAN startup: " + error.Message); ShowNotice("Could not start Unity", error.Message, true); }
            localApi.Start(); localApi.UnityKeys.Start(); services.Firefox.Start();
            _ = RunAsync(localCollection.InitializeAsync);
            App.WriteLog("WPF services initialized · " + host.Status);
        }
        if (startInBackground && tray != null) Hide();
    }
    private async Task StartBluetoothAsync()
    {
        try { await services.StartBluetoothAsync(); }
        catch (Exception error) { App.WriteLog("Bluetooth startup: " + error.Message); }
        QueueRefresh();
    }
    private void QueueRefresh()
    {
        if (refreshQueued) return; refreshQueued = true;
        DispatcherQueue.TryEnqueue(() => { refreshQueued = false; RefreshDevices(); RefreshLive(); });
    }
    private void RefreshDevices()
    {
        var oldSelection = Selected;
        deviceViews = demo ? [PreviewDevice()] : host.Devices();
        var before = selectedId; selectedId = deviceViews.Any(d => d.Id == selectedId) ? selectedId : deviceViews.FirstOrDefault()?.Id;
        refreshingDevices = true;
        var signature = string.Join("|", deviceViews.Select(d => d.Id + d.Name));
        if ((devices.Tag as string) != signature) { var names = deviceViews.Length == 0 ? new[] { "No paired devices" } : deviceViews.Select(d => d.Name).ToArray(); devices.ItemsSource = names; compactDevices.ItemsSource = names; devices.Tag = signature; }
        devices.IsEnabled = compactDevices.IsEnabled = deviceViews.Length > 0;
        devices.SelectedIndex = compactDevices.SelectedIndex = deviceViews.Length == 0 ? 0 : Array.FindIndex(deviceViews, d => d.Id == selectedId); refreshingDevices = false;
        var capabilitiesChanged = oldSelection?.Capabilities.ToJsonString() != Selected?.Capabilities.ToJsonString();
        var disconnected = !demo && oldSelection?.Links.Length > 0 && (Selected?.Links.Length ?? 0) == 0;
        if (before != selectedId || capabilitiesChanged || disconnected)
        {
            pageCache.Clear();
            if (disconnected) { screenWindow?.Close(); nextScreen = null; }
            BuildPage();
        }
        foreach (var (button, feature) in featureButtons) button.IsEnabled = Can(feature) && (button.Tag as string) != "unsupported";
    }
    private bool Can(string feature) => !demo && Selected?.Links.Length > 0 && Selected.Capabilities.Any(c => c.Str("id") == feature && c.Str("status") is "available" or "user_action_required") && host.Store.Find(selectedId!)?.Disabled.Contains(feature) == false;
    private void Navigate(string title)
    {
        currentPage = title;
        var selected = navigation.Items.OfType<ListViewItem>().FirstOrDefault(item => item.Tag as string == title);
        if (selected != null && !ReferenceEquals(navigation.SelectedItem, selected)) { navigation.SelectedItem = selected; return; }
        scroll.ScrollToTop(); BuildPage();
    }
    private void PageHeading(string title, string description = "")
    {
        pageTitle.Text = title;
        if (title != "Overview") Ui.Heading(page, title, description);
    }
    private void BuildPage()
    {
        page.Children.Clear(); labels.Clear(); featureButtons.Clear(); livePanel = null;
        pageTitle.Text = currentPage;
        switch (currentPage)
        {
            case "Overview": BuildOverview(); break;
            case "Notifications": BuildNotifications(); break;
            case "Files": BuildFiles(); break;
            case "Photos": BuildPhotos(); break;
            case "Apps": BuildApps(); break;
            case "Devices": BuildDevices(); break;
            case "WellBeing": BuildWellBeing(); break;
            case "Media": BuildMedia(); break;
            case "Connectivity": BuildConnectivity(); break;
            case "Remote Control": BuildRemote(); break;
            case "Settings": BuildSettings(); break;
            case "Firefox": BuildFirefox(); break;
        }
        RefreshLive();
    }
    private void RefreshLive()
    {
        foreach (var (button, feature) in featureButtons) button.IsEnabled = Can(feature) && (button.Tag as string) != "unsupported";
        switch (currentPage)
        {
            case "Overview": RefreshOverview(); break;
            case "Notifications": RenderNotifications(); break;
            case "Apps": RefreshApps(); break;
            case "Devices": RefreshPeripheralsPage(); break;
            case "WellBeing": RefreshWellBeing(); break;
            case "Media": RefreshMediaStatus(); break;
            case "Connectivity": RefreshConnectivity(); break;
            case "Remote Control": RefreshScreenStatus(); break;
            case "Settings": RefreshPairing(); break;
        }
    }
    private Button ActionButton(string text, string feature, string action, Func<JsonObject>? data = null, bool accent = false, Action<JsonObject>? completed = null)
    {
        var button = Ui.Button(text, () => _ = RunAsync(async () => { var result = await CommandAsync(feature, action, data?.Invoke()); completed?.Invoke(result); }), accent);
        featureButtons.Add((button, feature)); button.IsEnabled = Can(feature); return button;
    }
    private async Task<JsonObject> CommandAsync(string feature, string action, JsonObject? data = null)
    {
        if (demo) throw new IOException("Preview uses sample data. Launch Unity normally to connect your phone.");
        var session = host.Select(selectedId ?? throw new IOException("Pair your phone in Settings first"), feature);
        var result = await session.CommandAsync(feature, action, data);
        activity = result.Str("reason", result.Str("state", "Completed")).Replace('_', ' '); RefreshLive(); return result;
    }
    private async Task RunAsync(Func<Task> work)
    {
        try { await work(); }
        catch (Exception e) { ShowNotice("Action could not finish", e is TimeoutException ? "The phone did not respond in time. Check the connection and phone permissions." : e.Message, true); }
    }
    private void ShowNotice(string title, string message, bool error = false)
    {
        notice.Title = title; notice.Message = message; notice.Severity = error ? InfoBarSeverity.Error : InfoBarSeverity.Informational; notice.IsOpen = true;
    }
    private async Task<bool> ConfirmShareAsync(string name, string message)
    {
        var source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                Show(); Activate(); var dialog = new ContentDialog { Owner = this, Title = "Share screen with " + name + "?", Content = message, PrimaryButtonText = "Share screen", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
                source.TrySetResult(await dialog.ShowAsync() == ContentDialogResult.Primary);
            }
            catch (Exception) { source.TrySetResult(false); }
        });
        return await source.Task.WaitAsync(TimeSpan.FromSeconds(90));
    }
    private void OnReceived(string id, string feature, JsonObject data)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (feature is "phone_connectivity" or "continuity" or "health" or "wellbeing" or "peripherals") return;
            if (feature == "call_control" && data["phone_state"] is JsonObject phoneState && (phoneState["calls"] as JsonArray ?? new()).Any(c => c.Bool("canAnswer")))
            {
                OpenPhone(id); phoneApp?.ShowCallWindow();
            }
            if (feature == "clipboard") { ApplyClipboard(id, data.Str("text")); return; }
            if (feature == "notifications")
            {
                services.Toasts.HandleNotificationEvent(id, data, host.Store);
                return;
            }
            if (feature == "files")
            {
                var path = data.Str("path");
                services.Toasts.ShowReceivedFileReceipt(path);
                activity = "File received: " + System.IO.Path.GetFileName(path);
                ShowNotice("File received", activity);
                return;
            }
            if (feature == "urls")
            {
                var url = data.Str("url");
                services.Toasts.ShowReceivedUrlReceipt(url);
                activity = "Web address received: " + url;
                ShowNotice("Web address received", url);
                return;
            }
            var title = feature switch { "sms" => "Phone message updated", "call_notifications" or "call_control" => "Phone call", _ => "Unity" };
            var incomingSms = feature == "sms" ? data["incoming"] as JsonObject : null;
            var text = incomingSms?.Str("body") ?? data.Str("name", data.Str("title", data.Str("body", data.Str("text", data.Str("url", data.Str("number"))))));
            var key = id + feature + data.ToJsonString();
            if (announced.Count > 512) announced.Clear();
            var shouldAlert = feature switch
            {
                "sms" => incomingSms != null,
                "call_control" => (data["calls"] as JsonArray ?? new()).Any(c => c.Str("state") is "incoming" or "ringing"),
                "call_notifications" => data.Str("state") == "ringing",
                _ => false
            };
            if (shouldAlert && !data.Bool("removed") && announced.Add(key)) tray?.Notify(title, text.Length > 180 ? text[..180] : text,
                feature == "sms" ? () => OpenMessages(id, incomingSms.Str("address")) : feature is "call_control" or "call_notifications" ? () => { OpenPhone(id); phoneApp?.ShowCallWindow(); } : null);
        });
    }
    private async void ExitApp()
    {
        if (exiting) return;
        try { if (messagesApp != null) await messagesApp.SaveBeforeExit(); exiting = true; Close(); }
        catch (Exception error) { ShowNotice("Save the message draft before quitting", error.Message, true); }
    }
    private async Task<JsonObject> ExecuteLocalAsync(string id, string feature, string action, JsonObject data)
    {
        if (feature is "screen" or "audio")
        {
            if (action == "stop") return await services.StopAsync(id, feature);
            Wire.Require(action == "start", "Use start or stop for streams");
            if (feature == "audio")
            {
                var transport = data.Str("transport");
                return await services.StartAudioAsync(id, data.Str("source", "desktop"), transport: transport.Length == 0 ? null : transport);
            }
            return await services.StartAsync(host.Select(id, feature), feature, data.Str("source", "phone"), data.Bool("control", true), blankDisplay: data.Bool("blank_display"));
        }
        if (feature == "camera")
        {
            if (action == "stop") return await services.PhoneInputs.StopCameraAsync(id);
            Wire.Require(action == "start", "Use start or stop for camera");
            return await services.PhoneInputs.StartCameraAsync(id, data.Str("lens", "back"));
        }
        if (feature == "microphone")
        {
            if (action == "stop") return await services.PhoneInputs.StopMicrophoneAsync(id);
            Wire.Require(action == "start", "Use start or stop for microphone");
            return await services.PhoneInputs.StartMicrophoneAsync(id);
        }
        var session = host.Select(id, feature);
        if (feature == "scrcpy")
        {
            if (action == "stop") { services.StopScrcpy(id, data.Str("session_id")); return Wire.Object(("state", "stopped")); }
            Wire.Require(action == "start", "Use start or stop for scrcpy");
            return await services.StartScrcpyAsync(session, new Unity.Platform.ScrcpySession.ScrcpyOptions(
                Control: data.Bool("control", true),
                App: data.Str("app"),
                Title: data.Str("title"),
                Desktop: data.Bool("desktop"),
                DesktopMode: data.Str("desktop_mode"),
                Resizable: data.Bool("resizable"),
                ScreenOff: data.Bool("screen_off")));
        }
        if (feature == "shell")
        {
            if (action == "cancel") return await session.CommandAsync("shell", "cancel", data);
            Wire.Require(action == "run", "Use run or cancel for shell scripts");
            var script = data.Str("script");
            Wire.Require(script.Length is > 0 and <= 8192, "Shell script must be 1 to 8192 characters");
            var priv = data.Str("privilege", "app");
            Wire.Require(priv is "app" or "shizuku", "Privilege must be app or shizuku");
            var timeoutSec = Math.Clamp((int)data.Num("timeout", 30), 1, 120);
            var reqId = Wire.IsHex(data.Str("request_id"), 32) ? data.Str("request_id") : Wire.Id();
            var payload = Wire.Object(("request_id", reqId), ("script", script), ("privilege", priv), ("timeout", timeoutSec));
            return await session.CommandAsync("shell", "run", payload, timeout: TimeSpan.FromSeconds(timeoutSec + 10));
        }
        if (feature == "unlock") { Wire.Require(action == "unlock", "Unsupported unlock action"); return await UnlockDeviceAsync(id); }
        return await session.CommandAsync(feature, action, data);
    }
    private Task<JsonObject> ExecuteSystemLocalAsync(string target, string action, JsonObject data)
    {
        switch (target)
        {
            case "unlock":
                var devId = data.Str("device");
                Wire.Require(Wire.IsHex(devId, 32) && host.Store.Find(devId) != null, "Select a paired device");
                if (action == "save") { host.Store.SaveUnlock(devId, data.Str("credential")); return Task.FromResult(Wire.Object(("saved", true))); }
                if (action == "forget") { host.Store.ForgetUnlock(devId); return Task.FromResult(Wire.Object(("removed", true))); }
                throw new InvalidDataException("Unsupported unlock action");
            case "firefox":
                if (action == "status") return Task.FromResult(services.Firefox.Status());
                if (action == "restore") { services.Firefox.Restore(data.Str("profile"), data.Str("context")); return Task.FromResult(Wire.Object(("restored", true))); }
                throw new InvalidDataException("Unsupported Firefox action");
            default:
                throw new InvalidDataException("Unsupported system automation target");
        }
    }
    private TrayAction[] TrayActions()
    {
        void OpenPage(string title) { Show(); Activate(); Navigate(title); }
        var statusLine = Selected != null
            ? $"{Selected.Name} · {(Selected.Links.Length > 0 ? (State["battery"] != null ? State["battery"]!.Num("level") + "%" : "Connected") : "Offline")}"
            : "No paired phone selected";
        return [
            new(statusLine, () => { }, false),
            new("Open Unity Phone", () => OpenPhone(selectedId)),
            new("Open Unity Messages", () => OpenMessages(selectedId)),
            new("Phone Apps & Desktop", () => OpenPage("Apps")),
            new("Photos & Gallery", () => OpenPage("Photos")),
            new("Health & WellBeing", () => OpenPage("WellBeing")),
            new("Open pairing (90 seconds)", () => { host.OpenPairing(); OpenPage("Settings"); }, !demo),
            new("Send files…", () => { OpenPage("Files"); _ = RunAsync(PickFilesAsync); }, !demo),
            new(State["find"].Str("state") == "ringing" ? "Stop ringing" : "Find phone", () => _ = RunAsync(() => CommandAsync("find", State["find"].Str("state") == "ringing" ? "stop" : "ring")), Can("find")),
            new("Phone screen (scrcpy)", () => _ = RunAsync(async () => { var id = selectedId ?? ""; if (Can("unlock")) await UnlockDeviceAsync(id); await services.StartScrcpyAsync(host.Select(id, "scrcpy"), true); }), Can("scrcpy")),
            new("Media and audio", () => OpenPage("Media")),
            new("Devices", () => OpenPage("Devices")),
            new("Connectivity", () => OpenPage("Connectivity")),
            new("Settings", () => OpenPage("Settings"))
        ];
    }
    private void ApplyPalette() { Ui.HighContrast = SystemParameters.HighContrast; Ui.ApplyColors(); }
    private async Task SendFileAsync(string path) { await TransferReceiver.SendAsync(host.Select(selectedId ?? "", "files"), path); activity = "Sent " + Path.GetFileName(path); ShowNotice("File sent", activity); }
    private Task PickFilesAsync()
    {
        var picker = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Send files to your phone", Filter = "All files|*.*" };
        if (picker.ShowDialog(this) == true) SelectFiles(picker.FileNames);
        return Task.CompletedTask;
    }
    private void OpenFolder() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", Path.Combine(host.Store.Root, "Received")) { UseShellExecute = true });
}




