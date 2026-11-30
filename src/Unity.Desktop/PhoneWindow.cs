using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

internal sealed partial class PhoneWindow : CompanionWindow
{
    private readonly Action<string?, string> message;
    private readonly StackPanel content = Ui.Stack(12), calls = Ui.Stack(12);
    private TextBox search = null!, number = null!;
    private ComboBox sim = null!;
    private Action<string>? chooseSection;
    private string section = "Recents", query = "";
    private int listVersion;
    private JsonObject settings = new();
    private JsonArray sims = new();
    private Window? callWindow;
    private StackPanel? popupCalls, popupEnd;
    private string callsSignature = "";
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? toneCall;
    public PhoneWindow(UnityHost host, string? device, Action<string?, string> message) : base(host, "call_control", "Unity Phone", device)
    {
        this.message = message;
        timer.Tick += (_, _) => UpdateTimers(); timer.Start();
        Closed += (_, _) => timer.Stop();
    }
    protected override void Reset()
    {
        listVersion++; query = ""; settings = new(); sims = new(); content.Children.Clear(); calls.Children.Clear(); callsSignature = "";
        if (number != null) number.Text = ""; if (search != null) search.Text = "";
        StopTone(); callWindow?.Close(); callWindow = null; popupCalls = popupEnd = null;
        foreach (var panel in new[] { content, calls }) if (panel.Parent is Panel parent) parent.Children.Remove(panel);
    }
    protected override void Build()
    {
        var split = new Grid(); split.ColumnDefinitions.Add(new() { Width = new(210) }); split.ColumnDefinitions.Add(new());
        var sidebar = Ui.Stack(5); sidebar.Margin = new(12, 14, 12, 14);
        var navigation = new Border { Background = Ui.Brush("UnitySidebar"), Child = sidebar }; split.Children.Add(navigation);
        var sections = new[] { "Recents", "Contacts", "Favorites", "Keypad", "Settings" };
        var navButtons = new Dictionary<string, Button>();
        ComboBox? compactPicker = null;
        void Choose(string name)
        {
            section = name; query = ""; BuildSection();
            if (compactPicker != null && compactPicker.SelectedItem as string != name) compactPicker.SelectedItem = name;
            foreach (var pair in navButtons) pair.Value.Background = Ui.Brush(pair.Key == name ? "UnitySelection" : "UnitySidebar");
        }
        foreach (var name in sections)
        {
            var button = Ui.Button(name, () => Choose(name)); button.Style = (Style)Application.Current.Resources["NavigationButtonStyle"];
            button.Background = Ui.Brush(name == section ? "UnitySelection" : "UnitySidebar"); navButtons[name] = button; sidebar.Children.Add(button);
        }
        sidebar.Children.Add(Ui.Text(App.Demo ? "Preview · sample data" : "Calls stay on your phone", 11, dim: true));
        var main = new Grid(); main.RowDefinitions.Add(new() { Height = GridLength.Auto }); main.RowDefinitions.Add(new());
        chooseSection = Choose;
        compactPicker = new ComboBox { ItemsSource = sections, SelectedItem = section, Margin = new(20, 12, 20, 0), HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(compactPicker, "Phone section"); compactPicker.SelectionChanged += (_, _) => { if (compactPicker.SelectedItem is string name && name != section) Choose(name); };
        main.Children.Add(compactPicker);
        var body = Ui.Stack(18); body.Margin = new(28, 18, 28, 28); body.MaxWidth = 940; body.Children.Add(calls); body.Children.Add(content);
        var scroller = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(scroller, 1); main.Children.Add(scroller);
        Grid.SetColumn(main, 1); split.Children.Add(main); UseBody(split);
        void Resize()
        {
            var narrow = Layout.ActualWidth < 700; split.ColumnDefinitions[0].Width = new(narrow ? 0 : 210);
            navigation.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible; compactPicker.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
            body.Margin = new(narrow ? 18 : 28, 18, narrow ? 18 : 28, 24);
        }
        split.SizeChanged += (_, _) => Resize(); Resize(); BuildSection();
        Run(async () => { settings = await Rpc("getPhoneSettings") as JsonObject ?? new(); sims = await Rpc("getSimAccounts") as JsonArray ?? new(); if (section is "Keypad" or "Settings") BuildSection(); });
    }
    protected override void StateChanged()
    {
        RenderCalls();
        var kind = State["phone_event"].Str("event");
        if (kind.Contains("CONTACT") || kind.Contains("RECENT") || kind.Contains("HISTORY"))
        { if (section is "Recents" or "Contacts" or "Favorites") Run(() => LoadList()); }
        if (kind == "PHONE_SETTINGS_CHANGED") Run(async () => { settings = await Rpc("getPhoneSettings") as JsonObject ?? new(); if (section == "Settings") BuildSection(); });
    }
    public void ShowCallWindow()
    {
        if (!Ready) return;
        if (callWindow == null)
        {
            var window = new ModernWindow { Title = "Unity Phone · Call", Width = 460, Height = 720 }; Ui.ConfigureWindow(window);
            popupCalls = Ui.Stack(16); popupCalls.Margin = new(24);
            var grid = new Grid { Background = Ui.Brush("UnityBackground") }; grid.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) }); grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            grid.Children.Add(new ScrollViewer { Content = popupCalls, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            popupEnd = Ui.Stack(8); popupEnd.Margin = new(16); Grid.SetRow(popupEnd, 1); grid.Children.Add(popupEnd); window.Content = grid;
            callWindow = window; window.Deactivated += (_, _) => StopTone(); window.Closed += (_, _) => { StopTone(); callWindow = null; popupCalls = popupEnd = null; }; callsSignature = "";
        }
        RenderCalls(); callWindow.Show(); callWindow.Activate();
    }
    public void StartCall(string number) => Run(() => Dial(number));
    private void BuildSection()
    {
        listVersion++; content.Children.Clear();
        if (section != "Keypad") content.Children.Add(Ui.Text(section, 24, true));
        if (section == "Keypad") { BuildKeypad(); return; }
        if (section == "Settings") { BuildSettings(); return; }
        search = Ui.Entry(section == "Recents" ? "Search loaded recent calls" : "Search name, phone or email"); search.Text = query;
        var toolbar = Ui.Stack(8, true); toolbar.Children.Add(search); search.MinWidth = 160; search.Width = 260; search.MaxWidth = 360;
        toolbar.Children.Add(Button("Search", async () => { query = search.Text; await LoadList(); }));
        toolbar.Children.Add(Button("Refresh", () => LoadList()));
        if (section != "Recents") toolbar.Children.Add(Button("New contact", () => EditContact(null)));
        else toolbar.Children.Add(Button("Clear history", async () => { if (await Confirm("Clear call history?", "This removes the call history from your phone.")) { await Rpc("clearRecentCalls", Wire.Object(("confirmed", true))); await LoadList(); } }));
        content.Children.Add(toolbar);
        if (section is "Contacts" or "Favorites")
        {
            var index = Ui.Stack(2, true);
            foreach (var letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ") { var prefix = letter.ToString(); var b = Button(prefix, async () => { query = prefix; search.Text = prefix; await LoadList(); }); b.Padding = new(4); b.MinWidth = 24; index.Children.Add(b); }
            content.Children.Add(new ScrollViewer { Content = index, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        }
        var list = Ui.Stack(8); list.Tag = "list"; content.Children.Add(list); Run(() => LoadList());
    }
    private async Task LoadList(int offset = 0)
    {
        var version = ++listVersion; var current = section;
        var method = current == "Recents" ? "getRecentCalls" : query.Length > 0 ? "searchContacts" : current == "Favorites" ? "getFavoriteContacts" : "getContacts";
        var result = await Rpc(method, Wire.Object(("offset", offset), ("limit", 40), ("query", query))) as JsonObject ?? new();
        if (version != listVersion || current != section) return;
        var list = content.Children.OfType<StackPanel>().FirstOrDefault(p => p.Tag as string == "list"); if (list == null) return;
        if (offset == 0) list.Children.Clear();
        foreach (var item in Items(result["items"]))
        {
            if (current == "Favorites" && !item.Bool("starred")) continue;
            if (current == "Recents" && query.Length > 0 && !(item.Str("name") + item.Str("number")).Contains(query, StringComparison.CurrentCultureIgnoreCase)) continue;
            var actions = Ui.Stack(6, true);
            actions.Children.Add(Button("Call", () => Dial(item.Str("number"))));
            actions.Children.Add(Button(current == "Recents" ? "Details" : "Open", () => current == "Recents" ? RecentDetails(item) : OpenContact(item.Str("id"))));
            list.Children.Add(Ui.Card(Ui.Row(item.Str("name", item.Str("number", "Unknown")), current == "Recents" ? $"{item.Str("number")} · {Date(item.Num("timestamp"))} · {item.Num("duration")} s · {RecentType(item.Num("type"))}" : item.Str("number"), actions)));
        }
        if (result["nextOffset"] != null)
        {
            Button? more = null; more = Button("Load more", async () => { list.Children.Remove(more!); await LoadList((int)result.Num("nextOffset")); }); list.Children.Add(more);
        }
        if (list.Children.Count == 0) list.Children.Add(Ui.Text("No entries"));
    }
    private static string RecentType(long type) => type switch { 1 => "Incoming", 2 => "Outgoing", 3 => "Missed", 5 => "Rejected", 6 => "Blocked", _ => "Call" };
    private async Task RecentDetails(JsonObject item)
    {
        content.Children.Clear(); content.Children.Add(Ui.Button("Back", BuildSection));
        content.Children.Add(Ui.Text(item.Str("name", item.Str("number")), 24, true));
        content.Children.Add(Ui.Text($"{item.Str("number")}\n{Date(item.Num("timestamp"))}\n{RecentType(item.Num("type"))} · {item.Num("duration")} seconds\nSIM: {item.Str("simId")}"));
        content.Children.Add(Button("Call", () => Dial(item.Str("number"))));
        content.Children.Add(Ui.Button("Message", () => message(Device, item.Str("number"))));
        content.Children.Add(Button("Create contact", () => EditContact(null, item.Str("number"))));
        content.Children.Add(Button("Delete call", async () => { if (await Confirm("Delete this call?", "This removes the entry from your phone.")) { await Rpc("deleteRecentCall", Wire.Object(("recentId", item.Str("id")))); BuildSection(); } }));
        await Task.CompletedTask;
    }
    private ComboBox SimChooser()
    {
        var picker = new ComboBox { Header = "SIM", MinWidth = 200 }; picker.Items.Add(new ComboBoxItem { Content = "Phone default", Tag = "" });
        foreach (var account in Items(sims)) picker.Items.Add(new ComboBoxItem { Content = account.Str("label"), Tag = account.Str("id"), IsEnabled = account.Bool("enabled", true) });
        picker.SelectedIndex = 0;
        foreach (var entry in picker.Items.OfType<ComboBoxItem>()) if (entry.Tag as string == settings.Str("defaultSim")) picker.SelectedItem = entry;
        return picker;
    }
    private void BuildKeypad()
    {
        var dialer = new Grid { MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Center, RowSpacing = 10, MinWidth = 260 };
        dialer.RowDefinitions.Add(new() { Height = GridLength.Auto }); dialer.RowDefinitions.Add(new() { Height = GridLength.Auto }); dialer.RowDefinitions.Add(new()); dialer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        number = Ui.Entry("Phone number"); number.FontSize = 26; number.TextAlignment = TextAlignment.Center; dialer.Children.Add(number);
        sim = SimChooser(); sim.Visibility = sims.Count > 1 ? Visibility.Visible : Visibility.Collapsed; Grid.SetRow(sim, 1); dialer.Children.Add(sim);
        var keypad = new Grid { RowSpacing = 10, ColumnSpacing = 10 };
        for (var i = 0; i < 3; i++) keypad.ColumnDefinitions.Add(new());
        for (var i = 0; i < 4; i++) keypad.RowDefinitions.Add(new());
        var letters = new[] { "", "ABC", "DEF", "GHI", "JKL", "MNO", "PQRS", "TUV", "WXYZ", "", "+", "" };
        var keys = new List<(Button Button, TextBlock Hint)>();
        for (var i = 0; i < 12; i++)
        {
            var digit = "123456789*0#"[i].ToString(); var button = Ui.Button(digit, () => number.Text += digit); button.MinHeight = 30; button.Padding = new(0); button.HorizontalAlignment = HorizontalAlignment.Center;
            var key = Ui.Stack(0); var text = Ui.Text(digit, 24); text.HorizontalAlignment = HorizontalAlignment.Center; key.Children.Add(text);
            var hint = Ui.Text(letters[i], 9, dim: true); hint.HorizontalAlignment = HorizontalAlignment.Center; key.Children.Add(hint); button.Content = key; keys.Add((button, hint));
            Grid.SetRow(button, i / 3); Grid.SetColumn(button, i % 3); keypad.Children.Add(button);
            if (i > 0 && i < 9) button.MouseRightButtonUp += (_, _) => Run(async () => { var target = settings["speedDials"].Str(digit); Wire.Require(target.Length > 0, "Set this speed dial in Settings"); await Dial(target); });
        }
        Grid.SetRow(keypad, 2); dialer.Children.Add(keypad);
        var actions = Ui.Stack(6, true); actions.HorizontalAlignment = HorizontalAlignment.Center;
        var call = Button("Call", () => Dial(number.Text, (sim.SelectedItem as ComboBoxItem)?.Tag as string), true); call.MinWidth = 116;
        var plus = Ui.Button("+", () => number.Text += "+"); plus.Width = 38; plus.Padding = new(0); actions.Children.Add(plus); actions.Children.Add(call);
        var backspace = Ui.Button("⌫", () => { if (number.Text.Length > 0) number.Text = number.Text[..^1]; }); backspace.Width = 38; backspace.Padding = new(0); AutomationProperties.SetName(backspace, "Backspace"); actions.Children.Add(backspace);
        var more = Ui.Button("⋯", () => { }); more.Width = 38; more.Padding = new(0); AutomationProperties.SetName(more, "Keypad options");
        more.Click += (_, _) => { var menu = new ContextMenu(); Ui.Menu(menu, "Message", () => message(Device, number.Text)); Ui.Menu(menu, "Speed dial settings", () => { chooseSection?.Invoke("Settings"); }); menu.PlacementTarget = more; menu.IsOpen = true; }; actions.Children.Add(more);
        Grid.SetRow(actions, 3); dialer.Children.Add(actions);
        void Resize()
        {
            dialer.Height = Math.Max(280, Layout.ActualHeight - (Layout.ActualWidth < 700 ? 164 : 120));
            var edge = Math.Clamp(Math.Min((keypad.ActualWidth - 30) / 3, (keypad.ActualHeight - 40) / 4), 30, 68);
            foreach (var (button, hint) in keys) { button.Width = button.Height = edge; button.CornerRadius = new(edge / 2); hint.Visibility = edge < 50 ? Visibility.Collapsed : Visibility.Visible; }
        }
        SizeChangedEventHandler handler = (_, _) => Resize();
        dialer.Loaded += (_, _) => { Layout.SizeChanged += handler; Resize(); };
        dialer.Unloaded += (_, _) => Layout.SizeChanged -= handler; keypad.SizeChanged += (_, _) => Resize();
        content.Children.Add(dialer);
    }
    private async Task Dial(string value, string? simId = null)
    {
        var args = Wire.Object(("number", value)); if (!string.IsNullOrEmpty(simId)) args["simId"] = simId;
        await Rpc("placeCall", args); ShowCallWindow();
    }
    private void BuildSettings()
    {
        content.Children.Add(Ui.Text("Android Phone settings"));
        content.Children.Add(Ui.Text("Phone appearance", 12, dim: true));
        var theme = new ComboBox { Header = "Phone appearance", ItemsSource = new[] { "system", "light", "dark" }, SelectedItem = settings.Str("theme", "system") };
        theme.SelectionChanged += (_, _) => Run(async () => { if (theme.SelectedItem is string choice) await Rpc("setPhoneSettings", Wire.Object(("theme", choice))); }); content.Children.Add(theme);
        foreach (var (key, label) in new[] { ("dynamic", "Use phone system accent"), ("showNumbers", "Show phone numbers") })
        {
            var toggle = new ToggleSwitch { Header = label, IsOn = settings.Bool(key) }; toggle.Toggled += (_, _) => Run(async () => { await Rpc("setPhoneSettings", Wire.Object((key, toggle.IsOn))); }); content.Children.Add(toggle);
        }
        var accounts = SimChooser(); accounts.SelectionChanged += (_, _) => Run(async () => { await Rpc("setPhoneSettings", Wire.Object(("defaultSim", (accounts.SelectedItem as ComboBoxItem)?.Tag as string ?? ""))); }); content.Children.Add(accounts);
        for (var i = 2; i <= 9; i++)
        {
            var key = i.ToString(); var entry = Ui.Entry("Speed dial " + key); entry.Header = "Speed dial " + key; entry.Text = settings["speedDials"].Str(key);
            var row = Ui.Stack(8, true); row.Children.Add(entry); row.Children.Add(Button("Save", async () => { await Rpc("setPhoneSettings", Wire.Object(("speedDials", Wire.Object((key, string.IsNullOrWhiteSpace(entry.Text) ? null : entry.Text))))); })); content.Children.Add(row);
        }
        content.Children.Add(Ui.Text("Phone role: " + settings.Bool("defaultPhone") + " · Permissions: " + settings["permissions"]?.ToJsonString()));
        content.Children.Add(Command("Open settings on phone", "openPhoneSettings"));
        content.Children.Add(Ui.Text("Windows appearance follows Unity Settings → Appearance.", 12, dim: true));
    }
}







