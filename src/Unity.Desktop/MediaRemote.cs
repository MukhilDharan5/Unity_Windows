using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

public sealed partial class MainWindow
{
    private ComboBox? playerPicker;
    private StackPanel? playerCard;
    private JsonObject[] players = [];
    private readonly Dictionary<string, (Slider Slider, TextBlock Label, Button Mute)> volumes = [];
    private bool updatingVolume;
    private readonly HashSet<string> editingVolumes = [];
    private string? mediaSignature;
    private JsonObject desktopPlayers = new();
    private bool blankLaptopDisplay;
    private Button? displayToggle;
    private Slider? seekGesture, pendingSeek;
    private bool updatingPlayerChoices;
    private ComboBox? phoneOutputPicker;
    private Button? usePhoneOutput;
    private TextBlock? phoneOutputStatus;
    private JsonObject[] phoneOutputs = [];
    private string phoneOutputSignature = "";
    private string audioTransportChoice = "auto";
    private Image? phoneCameraPreview;
    private ProgressBar? phoneMicMeter;
    private bool subscribedPhoneInputs;
    private byte[]? nextPhoneCamFrame;
    private bool renderingPhoneCam;
    private string? activeShellRequestId;
    private void BuildMedia()
    {
        PageHeading("Media", "Listen, watch, and control playback on either device.");
        var audio = Ui.Group(page, "Audio routing");
        var transportChoice = new ComboBox { ItemsSource = new[] { "Automatic", "Wi-Fi / LAN (48 kHz stereo)", "Bluetooth (16 kHz mono)" }, SelectedIndex = audioTransportChoice switch { "lan" => 1, "bluetooth" => 2, _ => 0 }, MinWidth = 220 };
        transportChoice.SelectionChanged += (_, _) => audioTransportChoice = transportChoice.SelectedIndex switch { 1 => "lan", 2 => "bluetooth", _ => "auto" };
        Ui.AddRow(audio, Ui.Row("Audio connection", "Wi-Fi / LAN carries 48 kHz stereo PCM; Bluetooth carries 16 kHz mono PCM in either direction.", transportChoice));
        var controls = Ui.Stack(8, true);
        var start = Ui.Button("Play on phone", () => _ = RunAsync(() => services.StartAudioAsync(selectedId ?? "", "desktop", transport: audioTransportChoice))); featureButtons.Add((start, "audio")); controls.Children.Add(start);
        var receive = Ui.Button("Play phone on Windows", () => _ = RunAsync(() => services.StartAudioAsync(selectedId ?? "", "phone", transport: audioTransportChoice))); featureButtons.Add((receive, "audio")); controls.Children.Add(receive);
        controls.Children.Add(Ui.Button("Stop", () => _ = RunAsync(async () => { await services.StopAsync(selectedId ?? "", "audio"); })));
        Ui.AddRow(audio, Ui.Row("Audio in either direction", "Windows audio captures system playback and mutes PC speakers. Phone audio requires Android capture approval.", controls));
        labels["audioState"] = Ui.Text("No audio stream", 12, dim: true); labels["audioState"].Margin = new(16, 0, 16, 14); audio.Children.Add(labels["audioState"]);

        BuildPhoneInputsSection();
        var volume = Ui.Group(page, "Device volume"); volumes.Clear();
        foreach (var source in new[] { "desktop", "phone" })
        {
            var body = Ui.Stack(6); var label = Ui.Text("Unavailable", 12, dim: true);
            var mute = Ui.Button("Mute", () => _ = RunAsync(async () =>
            {
                var snapshot = source == "desktop" ? services.Media.Volume() : State["sound"] as JsonObject ?? new();
                var request = Wire.Object(("source", source), ("muted", !snapshot.Bool("muted")), ("output", snapshot.Str("output")));
                if (source == "desktop") services.Media.Volume("mute", request); else await CommandAsync("sound", "mute", request); RefreshMediaStatus();
            }));
            body.Children.Add(ContentRow(Ui.Text(source == "desktop" ? "Windows output volume" : "Phone media volume"), mute));
            var slider = new Slider { Minimum = 0, Maximum = 100, TickFrequency = 1, Margin = new(16, 0, 16, 0) };
            slider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => editingVolumes.Add(source)), true);
            slider.ValueChanged += (_, e) => { if (!updatingVolume) label.Text = $"{e.NewValue:0}%"; };
            async void Commit(object sender, object args)
            {
                if (updatingVolume) return;
                var volumeValue = (int)Math.Round(slider.Value); editingVolumes.Remove(source);
                await RunAsync(async () =>
                {
                    var request = Wire.Object(("source", source), ("volume", volumeValue));
                    if (source == "desktop") { request["output"] = services.Media.Volume().Str("output"); services.Media.Volume("volume", request); }
                    else await CommandAsync("sound", "volume", request);
                });
            }
            slider.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(Commit), true);
            slider.LostMouseCapture += (_, _) => editingVolumes.Remove(source);
            slider.KeyUp += Commit; body.Children.Add(slider); label.Margin = new(16, 0, 16, 12); body.Children.Add(label); Ui.AddRow(volume, body);
            volumes[source] = (slider, label, mute);
        }
        var outputGroup = Ui.Group(page, "Phone media output", "Requires phone-side Shizuku authorization. Phone call audio uses its own Android routes.");
        phoneOutputPicker = new ComboBox { MinWidth = 220 }; phoneOutputSignature = "";
        Ui.AddRow(outputGroup, Ui.Row("Available outputs", "Selecting an entry alone does not change playback.", phoneOutputPicker));
        var outputActions = Ui.Stack(8, true);
        outputActions.Children.Add(ActionButton("Refresh outputs", "sound", "outputs", () => Wire.Object(("source", "phone"))));
        usePhoneOutput = Ui.Button("Use output", () => _ = RunAsync(async () =>
        {
            var index = phoneOutputPicker.SelectedIndex; Wire.Require(index >= 0 && index < phoneOutputs.Length, "Choose a phone output first");
            var output = phoneOutputs[index].Str("id"); Wire.Require(Wire.IsHex(output, 32), "Invalid output selection");
            await CommandAsync("sound", "media_output", Wire.Object(("source", "phone"), ("output", output)));
        })); outputActions.Children.Add(usePhoneOutput);
        Ui.AddRow(outputGroup, Ui.Row("Change phone media route", "One change is requested only when you click Use output.", outputActions));
        phoneOutputStatus = Ui.Text("Refresh outputs to query the phone", 12, dim: true); phoneOutputStatus.Margin = new(16, 0, 16, 12); outputGroup.Children.Add(phoneOutputStatus);
        Ui.Heading(page, "Now playing", "Choose a player on your computer or phone.");
        var pick = Ui.Group(page, "Players"); playerPicker = new ComboBox { MinWidth = 230, HorizontalAlignment = HorizontalAlignment.Stretch };
        seekGesture = pendingSeek = null;
        playerPicker.SelectionChanged += (_, _) => { if (!updatingPlayerChoices) RenderPlayer(); };
        Ui.AddRow(pick, ContentRow(Ui.Text("Player"), playerPicker));
        var refresh = Ui.Button("Refresh players", () => _ = RunAsync(() => LoadPlayersAsync())); page.Children.Add(refresh);
        playerCard = Ui.Stack(18); var card = Ui.Card(playerCard, 24); card.MaxWidth = 680; card.HorizontalAlignment = HorizontalAlignment.Stretch; page.Children.Add(card);
        _ = RunAsync(() => LoadPlayersAsync()); RefreshMediaStatus();
    }
    private async Task LoadPlayersAsync(bool refreshPhone = true)
    {
        var device = selectedId;
        var picker = playerPicker;
        var desktop = demo ? new JsonObject() : await services.Media.PlayersAsync();
        if (device != selectedId || currentPage != "Media" || picker != playerPicker) return;
        if (device != null && !demo) host.PublishLocalState(device, "desktop_media", desktop);
        desktopPlayers = desktop; UpdatePlayerChoices();
        if (refreshPhone && Can("media")) await CommandAsync("media", "refresh");
    }
    private void UpdatePlayerChoices()
    {
        if (playerPicker == null || currentPage != "Media" || seekGesture != null || pendingSeek != null) return;
        static (string Origin, string Session) Identity(JsonObject player) => (player.Str("origin"), player.Str("session"));
        var previous = playerPicker.SelectedIndex >= 0 && playerPicker.SelectedIndex < players.Length ? Identity(players[playerPicker.SelectedIndex]) : default;
        var phone = State["media"] as JsonObject ?? new();
        var desktop = State["desktop_media"] as JsonObject ?? desktopPlayers;
        var signature = phone.ToJsonString() + desktop.ToJsonString(); if (signature == mediaSignature && playerPicker.Items.Count > 0) return; mediaSignature = signature;
        players = (phone["players"] as JsonArray ?? new()).OfType<JsonObject>().Concat((desktop["players"] as JsonArray ?? new()).OfType<JsonObject>()).ToArray();
        if (players.Length == 0 && phone.Str("title").Length > 0) { var legacy = (JsonObject)phone.DeepClone(); legacy["origin"] = "phone"; players = [legacy]; }
        var choices = players.Select(p => (p.Str("origin") == "desktop" ? "Windows · " : "Phone · ") + p.Str("app_name", p.Str("title", "Media"))).ToArray();
        updatingPlayerChoices = true;
        try
        {
            if (!playerPicker.Items.Cast<string>().SequenceEqual(choices)) playerPicker.ItemsSource = choices;
            var selected = Array.FindIndex(players, p => Identity(p) == previous);
            playerPicker.SelectedIndex = selected >= 0 ? selected : choices.Length > 0 ? 0 : -1;
        }
        finally { updatingPlayerChoices = false; }
        RenderPlayer();
    }
    private void RenderPlayer()
    {
        if (playerCard == null || currentPage != "Media") return; seekGesture = null; playerCard.Children.Clear();
        var index = playerPicker?.SelectedIndex ?? -1;
        if (index < 0 || index >= players.Length) { Ui.Empty(playerCard, "\uE8D6", "Nothing playing", "Start playback on your computer or phone, then refresh players."); return; }
        var player = players[index]; var desktop = player.Str("origin") == "desktop";
        var origin = Ui.Text(desktop ? "Windows media" : "Phone media", 12, dim: true); playerCard.Children.Add(origin);
        var image = new Image { Width = 220, Height = 220, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
        if (player["artwork"] is JsonObject artwork) _ = RunAsync(async () => image.Source = await BitmapAsync(MediaArtwork.Decode(artwork)));
        else playerCard.Children.Add(new FontIcon { Glyph = "\uE8D6", FontSize = 72, Height = 140, Foreground = Ui.Brush("UnitySecondary"), HorizontalAlignment = HorizontalAlignment.Center });
        if (player["artwork"] != null)
        {
            var artworkFrame = Ui.MediaFrame(image); artworkFrame.Width = artworkFrame.Height = 220; artworkFrame.HorizontalAlignment = HorizontalAlignment.Center; playerCard.Children.Add(artworkFrame);
        }
        foreach (var (text, size, bold) in new[] { (player.Str("title", "Nothing playing"), 28, true), (player.Str("artist"), 16, false), (player.Str("album"), 13, false) })
        { var label = Ui.Text(text, size, bold, !bold); label.TextAlignment = TextAlignment.Center; label.HorizontalAlignment = HorizontalAlignment.Center; playerCard.Children.Add(label); }
        var actions = (player["actions"] as JsonArray)?.Select(x => x!.GetValue<string>()).ToHashSet() ?? new HashSet<string> { "play", "pause", "next", "previous", "seek" };
        var seek = new Slider { Minimum = 0, Maximum = Math.Max(1, player.Num("duration")), Value = Math.Min(player.Num("position"), Math.Max(1, player.Num("duration"))), IsMoveToPointEnabled = true, IsEnabled = player.Num("duration") > 0 && actions.Contains("seek") && !demo && (desktop || Can("media")) };
        var time = Ui.Text(FormatTime(player.Num("position")) + " / " + FormatTime(player.Num("duration")), 12, dim: true);
        var targetDevice = selectedId;
        async Task Control(string action, JsonObject? extras = null)
        {
            var currentIndex = playerPicker?.SelectedIndex ?? -1;
            Wire.Require(targetDevice == selectedId && currentPage == "Media" && currentIndex >= 0 && currentIndex < players.Length &&
                players[currentIndex].Str("origin") == player.Str("origin") && players[currentIndex].Str("session") == player.Str("session") &&
                players[currentIndex].Str("track_id") == player.Str("track_id"), "The selected player or track changed");
            if (!desktop && action == "seek" && player.Str("session").Length > 0)
            {
                var latest = (State["media"]?["players"] as JsonArray)?.FirstOrDefault(p => p.Str("session") == player.Str("session"));
                Wire.Require(latest != null && latest.Str("track_id") == player.Str("track_id"), "The phone track changed before seeking");
            }
            var data = extras ?? new(); if (player.Str("session").Length > 0) data["session"] = player.Str("session");
            if (player.Str("track_id").Length > 0) data["track_id"] = player.Str("track_id");
            if (desktop) { await services.Media.ControlAsync(action, data); }
            else await CommandAsync("media", action, data);
            await Task.Delay(350);
            if (targetDevice == selectedId && currentPage == "Media") await LoadPlayersAsync(refreshPhone: !desktop);
        }
        void CancelSeek()
        {
            if (seekGesture != seek) return;
            seekGesture = null;
            UpdatePlayerChoices();
        }
        async void CommitSeek()
        {
            if (seekGesture != seek) return;
            seekGesture = null;
            if (pendingSeek != null) return;
            pendingSeek = seek;
            seek.IsEnabled = false;
            try { await RunAsync(() => Control("seek", Wire.Object(("position", (long)seek.Value)))); }
            finally
            {
                if (pendingSeek == seek)
                {
                    pendingSeek = null;
                    mediaSignature = null;
                    UpdatePlayerChoices();
                }
            }
        }
        static bool SeekKey(Key key) => key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown;
        seek.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) => seekGesture = seek), true);
        seek.AddHandler(UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => CommitSeek()), true);
        seek.LostMouseCapture += (_, _) => CancelSeek();
        seek.PreviewKeyDown += (_, e) => { if (SeekKey(e.Key)) seekGesture = seek; };
        seek.PreviewKeyUp += (_, e) => { if (SeekKey(e.Key)) CommitSeek(); };
        seek.LostKeyboardFocus += (_, _) => CancelSeek();
        seek.ValueChanged += (_, e) => time.Text = FormatTime((long)e.NewValue) + " / " + FormatTime(player.Num("duration"));
        playerCard.Children.Add(seek); playerCard.Children.Add(time);
        var transport = Ui.Stack(14, true); transport.HorizontalAlignment = HorizontalAlignment.Center;
        foreach (var (title, action) in new[] { ("Previous", "previous"), (player.Bool("playing") ? "Pause" : "Play", player.Bool("playing") ? "pause" : "play"), ("Next", "next") })
        { var button = Ui.Button(title, () => _ = RunAsync(() => Control(action)), action is "play" or "pause"); button.IsEnabled = actions.Contains(action) && !demo && (desktop || Can("media")); transport.Children.Add(button); }
        playerCard.Children.Add(transport);
    }
    private void RefreshMediaStatus()
    {
        if (currentPage != "Media") return;
        UpdatePlayerChoices();
        if (phoneOutputPicker != null && usePhoneOutput != null && phoneOutputStatus != null)
        {
            var output = State["sound"]?["media_output"] as JsonObject;
            var signature = output?.ToJsonString() ?? "";
            if (phoneOutputSignature != signature)
            {
                var before = phoneOutputPicker.SelectedIndex >= 0 && phoneOutputPicker.SelectedIndex < phoneOutputs.Length ? phoneOutputs[phoneOutputPicker.SelectedIndex].Str("id") : "";
                phoneOutputSignature = signature; phoneOutputs = (output?["routes"] as JsonArray ?? new()).OfType<JsonObject>().ToArray();
                phoneOutputPicker.ItemsSource = phoneOutputs.Select(r => r.Str("name") + (r.Bool("selected") ? " · Current" : "")).ToArray();
                phoneOutputPicker.SelectedIndex = Math.Max(0, Array.FindIndex(phoneOutputs, r => r.Str("id") == before));
            }
            phoneOutputPicker.IsEnabled = usePhoneOutput.IsEnabled = Can("sound") && output?.Bool("available") == true && phoneOutputs.Length > 0;
            phoneOutputStatus.Text = output == null ? "Refresh outputs to query the phone" : output.Bool("available") ? "Choose an output, then click Use output" : output.Str("error", "Phone media output is unavailable");
        }
        if (labels.TryGetValue("audioState", out var audio))
        {
            audio.Text = State["audio"].Str("state", "No audio stream").Replace('_', ' ') + " " + State["audio"].Str("error");
            if (State["audio"].Str("state") == "streaming" && State["audio"].Str("source") == "desktop" && State["sound"].Bool("available") && (State["sound"].Bool("muted") || State["sound"].Num("volume") == 0))
                audio.Text += " · Raise Phone media volume or unmute it to hear playback.";
        }
        if (labels.TryGetValue("cameraState", out var camLbl))
            camLbl.Text = State["camera"].Str("state", "Stopped").Replace('_', ' ') + (State["camera"].Str("lens").Length > 0 ? " · " + State["camera"].Str("lens") : "");
        if (labels.TryGetValue("micState", out var micLbl))
            micLbl.Text = State["microphone"].Str("state", "Stopped").Replace('_', ' ');
        updatingVolume = true;
        try
        {
            foreach (var (source, widgets) in volumes)
            {
                var value = source == "desktop" ? services.Media.Volume() : State["sound"] as JsonObject ?? new();
                var available = value.Bool("available") && !demo && (source == "desktop" || Can("sound"));
                widgets.Slider.IsEnabled = available;
                widgets.Mute.IsEnabled = available && (source != "desktop" || !Unity.Platform.AudioStream.IsRouting);
                if (!editingVolumes.Contains(source))
                {
                    widgets.Slider.Value = value.Num("volume");
                    widgets.Label.Text = value.Bool("available") ? $"{value.Num("volume")}% · {value.Str("name")}" : "Unavailable · " + value.Str("error", "Enable Media and sound on your phone");
                }
                widgets.Mute.Content = value.Bool("muted") ? "Unmute" : "Mute";
            }
        }
        finally { updatingVolume = false; }
    }
    private static string FormatTime(long ms) => TimeSpan.FromMilliseconds(Math.Max(0, ms)).ToString(@"m\:ss");
    private void BuildRemote()
    {
        PageHeading("Remote Control", "Share a screen, type on your phone, or lock either device.");
        var mirror = Ui.Group(page, "Phone screen and control (scrcpy)", "Enable scrcpy and allow Unity in Shizuku on Android. The viewer supports keyboard, mouse and touchpad input.");
        var mirrorControls = Ui.Stack(8, true);
        foreach (var (title, control) in new[] { ("Open scrcpy", true), ("View only", false) })
        {
            var open = Ui.Button(title, () => _ = RunAsync(async () =>
            {
                if (Can("unlock")) await UnlockPhoneAsync();
                await services.StartScrcpyAsync(host.Select(selectedId ?? "", "scrcpy"), control);
            })); featureButtons.Add((open, "scrcpy")); mirrorControls.Children.Add(open);
        }
        mirrorControls.Children.Add(Ui.Button("Stop", () => services.StopScrcpy(selectedId ?? "")));
        Ui.AddRow(mirror, Ui.Row("View and control phone", "Uses the existing encrypted connection; no ADB pairing is required.", mirrorControls));
        var unlocking = Ui.Group(page, "Wake and unlock phone", "Your existing PIN or password is encrypted for your Windows account and this paired phone. Android attempts it once, only while locked.");
        var unlockControls = Ui.Stack(8, true);
        var unlock = Ui.Button("Unlock", () => _ = RunAsync(UnlockPhoneAsync)); featureButtons.Add((unlock, "unlock")); unlockControls.Children.Add(unlock);
        unlockControls.Children.Add(Ui.Button("Set up", () => _ = RunAsync(ConfigureUnlockAsync)));
        unlockControls.Children.Add(Ui.Button("Forget credential", () => { if (selectedId != null) host.Store.ForgetUnlock(selectedId); }));
        Ui.AddRow(unlocking, Ui.Row("Automatic phone unlock", "Enable Wake and unlock phone on Android. Patterns require manual entry.", unlockControls));
        var screen = Ui.Group(page, "Screen sharing", "Choose a connected display. Windows asks for approval unless you enable phone-initiated access in Settings.");
        var monitors = Unity.Platform.DisplayTargets.All();
        var monitorPicker = new ComboBox { ItemsSource = monitors.Select(m => m.Name + (m.Primary ? " · Primary" : "") + $" · {m.Width}×{m.Height}").ToArray(), SelectedIndex = Math.Max(0, Array.FindIndex(monitors, m => m.Name == services.SharedDisplayName)) };
        monitorPicker.SelectionChanged += (_, _) => { if (monitorPicker.SelectedIndex >= 0 && monitorPicker.SelectedIndex < monitors.Length) services.SharedDisplayName = monitors[monitorPicker.SelectedIndex].Name; };
        Ui.AddRow(screen, Ui.Row("Windows display", "An active virtual monitor supplied by an installed display driver can also be selected.", monitorPicker));
        var controls = Ui.Stack(8, true);
        var phone = Ui.Button("View phone", () => _ = RunAsync(async () => { OpenScreenViewer(); await services.StartAsync(host.Select(selectedId ?? "", "screen"), "screen", "phone"); })); featureButtons.Add((phone, "screen")); controls.Children.Add(phone);
        var desktop = Ui.Button("Share Windows", () => _ = RunAsync(async () => await services.StartAsync(host.Select(selectedId ?? "", "screen"), "screen", "desktop", true, blankDisplay: blankLaptopDisplay))); featureButtons.Add((desktop, "screen")); controls.Children.Add(desktop);
        controls.Children.Add(Ui.Button("Stop", () => _ = RunAsync(async () => { await services.StopAsync(selectedId ?? "", "screen"); screenWindow?.Close(); })));
        Ui.AddRow(screen, Ui.Row("Screens", "Enable Screen sharing in both apps. Approve a phone capture on Android.", controls));
        var blank = new CheckBox { Content = "Blank laptop display while sharing", IsChecked = blankLaptopDisplay, IsEnabled = !demo };
        blank.Checked += (_, _) => blankLaptopDisplay = true; blank.Unchecked += (_, _) => blankLaptopDisplay = false;
        Ui.AddRow(screen, Ui.Row("Use your phone with a black laptop screen", "Open the live phone viewer first. Local displays are covered in black while the phone view stays live. This keeps the panel powered on.", blank));
        displayToggle = Ui.Button("Blank display", () => _ = RunAsync(async () => await services.SetDisplayAsync(selectedId ?? "", !State["screen"].Bool("display_on", true))));
        Ui.AddRow(screen, Ui.Row("Laptop display", "Restore with the phone’s display button or Ctrl+Alt+Shift+U on the laptop. Stopping or disconnecting also restores every display.", displayToggle));
        labels["screenState"] = Ui.Text("No screen share", 12, dim: true); labels["screenState"].Margin = new(16, 0, 16, 12); screen.Children.Add(labels["screenState"]);
        var locking = Ui.Group(page, "Device locking"); Ui.AddRow(locking, Ui.Row("Lock phone", "Requires Android’s device administrator permission.", ActionButton("Lock", "lock", "lock")));
        Ui.AddRow(locking, Ui.Row("Lock this computer from phone", "Allow Remote locking in Unity Settings to let your paired phone lock Windows."));
        var input = Ui.Group(page, "Keyboard and touch", "Select Unity keyboard on Android for typing. Enable Unity accessibility for touch.");
        var text = Ui.Entry("Type on your phone"); Ui.AddRow(input, EntryRow(text, ActionButton("Send text", "remote_input", "text", () => Wire.Object(("text", text.Text)))));
        var pad = new Border { Height = 220, Background = Ui.Brush("UnityInset"), CornerRadius = new(Ui.CardRadius), Margin = new(14), Child = Ui.Text("Tap or drag to control your phone", 14, dim: true) };
        ((TextBlock)pad.Child).HorizontalAlignment = HorizontalAlignment.Center;
        Point? origin = null;
        pad.MouseLeftButtonDown += (_, e) => { origin = e.GetPosition(pad); pad.CaptureMouse(); };
        pad.MouseLeftButtonUp += (_, e) =>
        {
            var end = e.GetPosition(pad); pad.ReleaseMouseCapture(); if (origin is not { } start) return; origin = null;
            var swipe = Math.Abs(start.X - end.X) + Math.Abs(start.Y - end.Y) > 8;
            _ = RunAsync(async () => await CommandAsync("remote_input", swipe ? "swipe" : "tap", Wire.Object(("x", Math.Clamp(start.X / pad.ActualWidth, 0, 1)), ("y", Math.Clamp(start.Y / pad.ActualHeight, 0, 1)), ("end_x", Math.Clamp(end.X / pad.ActualWidth, 0, 1)), ("end_y", Math.Clamp(end.Y / pad.ActualHeight, 0, 1)))));
        };
        Ui.AddRow(input, pad);
        var phoneSettings = Ui.Group(page, "Phone sound and internet sharing");
        foreach (var (title, mode) in new[] { ("Normal", "normal"), ("Vibrate", "vibrate"), ("Silent", "silent"), ("Do not disturb", "dnd"), ("DND off", "off") })
            Ui.AddRow(phoneSettings, Ui.Row(title, "", ActionButton("Set", "ringer", "set", () => Wire.Object(("mode", mode)))));

        var shellGroup = Ui.Group(page, "Custom shell scripts", "Runs bounded user commands on Android when Shell is enabled in phone settings.");
        var scriptBox = new TextBox { PlaceholderText = "getprop ro.product.model", AcceptsReturn = true, MinHeight = 76, TextWrapping = TextWrapping.Wrap, FontFamily = new("Consolas"), Margin = new(16, 8, 16, 4) };
        var privBox = new ComboBox { ItemsSource = new[] { "App sandbox", "Shizuku" }, SelectedIndex = 0, MinWidth = 140 };
        var timeoutBox = new TextBox { Text = "30", Width = 64, ToolTip = "Timeout in seconds (1-120)" };
        var shellOut = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new(0), Background = Ui.Brush("UnityInset"), FontFamily = new("Consolas"), Margin = new(16, 4, 16, 12), Padding = new(10), MinHeight = 52 };
        var shellBtns = Ui.Stack(8, true);
        var runShell = Ui.Button("Run script", () => _ = RunAsync(async () =>
        {
            var script = scriptBox.Text;
            Wire.Require(script.Length is > 0 and <= 8192, "Enter a shell script up to 8192 characters");
            var tSec = int.TryParse(timeoutBox.Text, out var parsed) ? Math.Clamp(parsed, 1, 120) : 30;
            activeShellRequestId = Wire.Id();
            var res = await host.Select(selectedId ?? "", "shell").CommandAsync("shell", "run",
                Wire.Object(("request_id", activeShellRequestId), ("script", script), ("privilege", privBox.SelectedIndex == 1 ? "shizuku" : "app"), ("timeout", tSec)),
                timeout: TimeSpan.FromSeconds(tSec + 10));
            shellOut.Text = $"exit={res.Num("exit_code")}\n{res.Str("stdout")}{(res.Str("stderr").Length > 0 ? "\n[stderr] " + res.Str("stderr") : "")}".Trim();
        }), true);
        featureButtons.Add((runShell, "shell"));
        var cancelShell = Ui.Button("Cancel", () => _ = RunAsync(async () =>
        {
            if (activeShellRequestId != null) await CommandAsync("shell", "cancel", Wire.Object(("request_id", activeShellRequestId)));
        }));
        featureButtons.Add((cancelShell, "shell"));
        shellBtns.Children.Add(privBox); shellBtns.Children.Add(timeoutBox); shellBtns.Children.Add(runShell); shellBtns.Children.Add(cancelShell);
        Ui.AddRow(shellGroup, Ui.Row("Run on phone", "Up to 8192 chars, timeout 1–120 s.", shellBtns));
        shellGroup.Children.Add(scriptBox);
        shellGroup.Children.Add(shellOut);
    }
    private void BuildPhoneInputsSection()
    {
        var inputs = Ui.Group(page, "Phone camera and microphone (LAN)", "Expose your phone's camera and microphone as DirectShow virtual devices on Windows.");
        if (!subscribedPhoneInputs)
        {
            subscribedPhoneInputs = true;
            services.PhoneInputs.CameraFrameReceived += jpeg => { nextPhoneCamFrame = jpeg; DispatcherQueue.TryEnqueue(RenderPhoneCameraPreview); };
            services.PhoneInputs.MicLevelUpdated += level => DispatcherQueue.TryEnqueue(() => { if (phoneMicMeter != null) phoneMicMeter.Value = level * 100.0; });
        }

        var vdevStatus = Unity.Platform.PhoneInputService.IsVirtualDevicesRegistered()
            ? "DirectShow devices registered: Unity Phone Camera · Unity Phone Microphone"
            : "Virtual DirectShow devices not registered in HKCU yet";
        var regBtn = Ui.Button(Unity.Platform.PhoneInputService.IsVirtualDevicesRegistered() ? "Re-register virtual devices" : "Register virtual devices", () =>
        {
            var ok = Unity.Platform.PhoneInputService.TryAutoRegisterVirtualDevices();
            ShowNotice(ok ? "Virtual devices registered" : "Virtual device registration",
                ok ? "Unity Phone Camera and Unity Phone Microphone are registered for apps under your Windows user." : "Ensure UnityVirtualDevices.dll is alongside Unity.exe.", !ok);
            BuildPage();
        });
        Ui.AddRow(inputs, Ui.Row("Windows virtual DirectShow devices", vdevStatus, regBtn));

        var lensBox = new ComboBox { ItemsSource = new[] { "Back camera", "Front camera" }, SelectedIndex = 0, MinWidth = 140 };
        var camBtns = Ui.Stack(8, true);
        camBtns.Children.Add(lensBox);
        var camStart = Ui.Button("Start camera", () => _ = RunAsync(() => services.PhoneInputs.StartCameraAsync(selectedId ?? "", lensBox.SelectedIndex == 1 ? "front" : "back")), true);
        featureButtons.Add((camStart, "camera")); camBtns.Children.Add(camStart);
        camBtns.Children.Add(Ui.Button("Stop", () => _ = RunAsync(() => services.PhoneInputs.StopCameraAsync(selectedId ?? ""))));
        Ui.AddRow(inputs, Ui.Row("Phone camera", "Streams over Wi-Fi / LAN into Unity Phone Camera.", camBtns));
        labels["cameraState"] = Ui.Text("Stopped", 12, dim: true); labels["cameraState"].Margin = new(16, 0, 16, 6); inputs.Children.Add(labels["cameraState"]);
        phoneCameraPreview = new Image { MaxHeight = 180, Stretch = Stretch.Uniform };
        var camFrame = new Border { Background = Ui.Brush("UnityInset"), CornerRadius = new(8), Margin = new(16, 0, 16, 12), Child = phoneCameraPreview, Height = 120 };
        inputs.Children.Add(camFrame);

        var sinks = Unity.Platform.PhoneInputService.VirtualAudioSinks();
        var sinkItems = new[] { "DirectShow Virtual Mic only" }.Concat(sinks.Select(s => s.Name + (s.IsVirtualCable ? " · Virtual Cable" : ""))).ToArray();
        var sinkBox = new ComboBox { ItemsSource = sinkItems, SelectedIndex = 0, MaxWidth = 220 };
        var vbIdx = Array.FindIndex(sinks.ToArray(), s => s.IsVirtualCable);
        if (vbIdx >= 0) { sinkBox.SelectedIndex = vbIdx + 1; services.PhoneInputs.SelectedMicSinkDeviceId = sinks[vbIdx].Id; }
        sinkBox.SelectionChanged += (_, _) =>
        {
            services.PhoneInputs.SelectedMicSinkDeviceId = sinkBox.SelectedIndex > 0 && sinkBox.SelectedIndex <= sinks.Count ? sinks[sinkBox.SelectedIndex - 1].Id : null;
        };
        var micBtns = Ui.Stack(8, true);
        micBtns.Children.Add(sinkBox);
        var micStart = Ui.Button("Start microphone", () => _ = RunAsync(() => services.PhoneInputs.StartMicrophoneAsync(selectedId ?? "")), true);
        featureButtons.Add((micStart, "microphone")); micBtns.Children.Add(micStart);
        micBtns.Children.Add(Ui.Button("Stop", () => _ = RunAsync(() => services.PhoneInputs.StopMicrophoneAsync(selectedId ?? ""))));
        Ui.AddRow(inputs, Ui.Row("Phone microphone", "48 kHz mono PCM to Unity Phone Microphone (plus optional virtual-cable monitor).", micBtns));
        phoneMicMeter = new ProgressBar { Minimum = 0, Maximum = 100, Height = 8, Margin = new(16, 0, 16, 6) };
        inputs.Children.Add(phoneMicMeter);
        labels["micState"] = Ui.Text("Stopped", 12, dim: true); labels["micState"].Margin = new(16, 0, 16, 12); inputs.Children.Add(labels["micState"]);
    }
    private async void RenderPhoneCameraPreview()
    {
        if (renderingPhoneCam || phoneCameraPreview == null || nextPhoneCamFrame == null) return;
        renderingPhoneCam = true;
        try { while (phoneCameraPreview != null && nextPhoneCamFrame is { } frame) { nextPhoneCamFrame = null; phoneCameraPreview.Source = await BitmapAsync(frame); } }
        catch { }
        finally { renderingPhoneCam = false; }
    }
    private async Task UnlockPhoneAsync()
    {
        var device = selectedId ?? throw new IOException("Select a paired phone");
        var result = await UnlockDeviceAsync(device);
        if (result.Str("state") != "unlocked") throw new IOException(result.Str("reason", "Unlock this phone manually"));
    }
    private async Task<JsonObject> UnlockDeviceAsync(string device)
    {
        var data = new JsonObject(); var credential = host.Store.ReadUnlock(device); if (credential != null) data["credential"] = credential;
        JsonObject result;
        try { result = await host.Select(device, "unlock").CommandAsync("unlock", "unlock", data, timeout: TimeSpan.FromSeconds(30)); }
        finally { data.Remove("credential"); }
        return result;
    }
    private async Task ConfigureUnlockAsync()
    {
        var id = selectedId ?? throw new IOException("Select a paired phone");
        var password = new PasswordBox { ToolTip = "Existing phone PIN or password", MaxLength = 128, Padding = new(12) };
        var dialog = new ContentDialog { Owner = this, Title = "Save phone unlock credential", Content = password, PrimaryButtonText = "Save", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        try { if (await dialog.ShowAsync() == ContentDialogResult.Primary) host.Store.SaveUnlock(id, password.Password); }
        finally { password.Password = ""; }
    }
    private void RefreshScreenStatus()
    {
        var screen = State["screen"];
        if (labels.TryGetValue("screenState", out var status))
            status.Text = screen.Str("state", "No screen share").Replace('_', ' ') +
                (screen.Str("state") == "streaming" && screen.Str("source") == "desktop" ? (screen.Bool("display_on", true) ? " · Laptop display on" : " · Laptop display blanked") : "") +
                " " + screen.Str("error") + " " + screen.Str("display_error");
        if (displayToggle != null)
        {
            displayToggle.Content = screen.Bool("display_on", true) ? "Blank display" : "Restore display";
            displayToggle.IsEnabled = Can("screen") && screen.Str("state") == "streaming" && screen.Str("source") == "desktop" && screen.Bool("display_available");
        }
    }
    private void OpenScreenViewer()
    {
        if (screenWindow != null) { screenWindow.Activate(); return; }
        screenDeviceId = selectedId;
        screenWindow = new ModernWindow { Title = "Unity · Phone screen", Width = 440, Height = 800 };
        Ui.ConfigureWindow(screenWindow);
        screenImage = new Image { Stretch = Stretch.Uniform };
        screenWindow.Content = new Border { Background = Ui.Brush("UnityInset"), Padding = new(8), Child = screenImage };
        screenWindow.Closed += (_, _) => { screenWindow = null; screenImage = null; screenDeviceId = null; nextScreen = null; };
        screenWindow.Show(); screenWindow.Activate();
    }
    private async void RenderScreen()
    {
        if (renderingScreen || screenImage == null || nextScreen == null) return; renderingScreen = true;
        try { while (screenImage != null && nextScreen is { } frame) { nextScreen = null; screenImage.Source = await BitmapAsync(frame); } }
        catch (Exception e) { App.WriteLog("Screen viewer: " + e.Message); }
        finally { renderingScreen = false; }
    }
}



