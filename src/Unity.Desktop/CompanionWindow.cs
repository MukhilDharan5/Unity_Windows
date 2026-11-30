using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

internal abstract class CompanionWindow : ModernWindow
{
    protected readonly UnityHost Host;
    protected readonly CommunicationsClient Client;
    protected readonly StackPanel Body = Ui.Stack(16);
    protected readonly Grid Layout = new();
    protected readonly Border ContentHost = new();
    protected readonly InfoBar Notice = new() { IsClosable = true };
    protected readonly ComboBox Devices = new() { MinWidth = 140, MaxWidth = 220, PlaceholderText = "Choose a paired phone" };
    protected string? Device;
    protected int Generation;
    protected bool Ready;
    private DeviceView[] devices = [];
    private string stamp = "", signature = "";
    private bool updating, queued, closed, switching;
    protected JsonObject State => App.Demo ? Client.Feature == "call_control" ? Wire.Object(("phone_state", PreviewData.PhoneState)) : new() : Host.Devices().FirstOrDefault(d => d.Id == Device)?.State[Client.Feature] as JsonObject ?? new();
    protected CompanionWindow(UnityHost host, string feature, string title, string? device)
    {
        Host = host; Client = new(host, feature); Device = device; Title = title;
        var appearance = Path.Combine(host.Store.Root, "appearance.txt");
        if (File.Exists(appearance) && int.TryParse(File.ReadAllText(appearance), out var savedTheme) && savedTheme is >= 0 and <= 2) Ui.Palette = (ElementTheme)savedTheme;
        Width = 1100; Height = 820; Ui.ConfigureWindow(this); 
        Layout.Background = Ui.Brush("UnityBackground");
        for (var i = 0; i < 3; i++) Layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Layout.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        Layout.RowDefinitions[0].Height = new(48);
        var header = new Grid { Margin = new(18, 0, 0, 0) }; header.ColumnDefinitions.Add(new()); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        header.Children.Add(Ui.Text(title.Replace("Unity ", ""), 15, true)); Grid.SetColumn(Devices, 1); Devices.Margin = new(12, 4, 12, 4); header.Children.Add(Devices); Layout.Children.Add(header);
        Notice.Margin = new(12, 8, 12, 8); Grid.SetRow(Notice, 1); Layout.Children.Add(Notice);
        Body.Margin = new(24);
        ContentHost.Child = new ScrollViewer { Content = Body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(ContentHost, 3); Layout.Children.Add(ContentHost); Content = Layout;
        Devices.SelectionChanged += async (_, _) =>
        {
            if (updating || switching) return;
            var target = Devices.SelectedIndex >= 0 ? devices[Devices.SelectedIndex].Id : null;
            switching = true; Devices.IsEnabled = false;
            try { await BeforeDeviceChange(); Device = target; stamp = ""; Refresh(); }
            catch (Exception e) { Error(e.Message); updating = true; Devices.SelectedIndex = Array.FindIndex(devices, d => d.Id == Device); updating = false; }
            finally { switching = false; Devices.IsEnabled = true; }
        };
        host.Changed += Changed;
        Layout.Loaded += (_, _) => Refresh();
        Ui.Shortcut(this, Key.Q, Close);
        Closed += (_, _) => { closed = true; Generation++; host.Changed -= Changed; Reset(); };
    }
    private void Changed()
    {
        lock (this) { if (queued || closed) return; queued = true; }
        DispatcherQueue.TryEnqueue(() => { lock (this) queued = false; if (!closed) Refresh(); });
    }
    public void SelectDevice(string? device)
    {
        if (!string.IsNullOrEmpty(device) && device != Device) { Device = device; stamp = ""; }
        Refresh(); Show(); Activate();
    }
    public void ApplyAppearance(ElementTheme theme) { Ui.Palette = theme; Ui.CaptionColors(this); }
    protected void Refresh()
    {
        devices = App.Demo ? [MainWindow.PreviewDevice()] : Host.Devices(); Device ??= devices.FirstOrDefault()?.Id;
        updating = true;
        var names = devices.Select(d => d.Name).ToArray();
        if (Devices.ItemsSource is not string[] previous || !previous.SequenceEqual(names)) Devices.ItemsSource = names;
        Devices.SelectedIndex = Array.FindIndex(devices, d => d.Id == Device); updating = false;
        var ready = App.Demo || Client.Available(Device);
        var next = (Device ?? "") + ready + (Device == null ? "" : CommunicationsClient.SessionStamp(Host, Device, Client.Feature));
        if (stamp != next)
        {
            stamp = next; Ready = ready; Generation++; signature = ""; Reset(); Body.Children.Clear();
            Body.Margin = new(24);
            UseBody(null);
            ContentHost.Child = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            foreach (var item in Layout.Children.OfType<FrameworkElement>().Where(c => Grid.GetRow(c) == 2).ToArray()) Layout.Children.Remove(item);
            if (ready) Build();
            else
            {
                Body.Children.Add(Ui.Text("Connect your phone", 22, true));
                Body.Children.Add(Ui.Text("Pair your Android phone in Unity, enable " + (Client.Feature == "sms" ? "Messages" : "call management") + ", and allow companion access in the Android app. Your phone remains the source of your data."));
            }
        }
        if (!Ready) return;
        var current = State.ToJsonString();
        if (signature != current) { signature = current; StateChanged(); }
    }
    protected abstract void Build();
    protected void UseBody(UIElement? child)
    {
        if (ContentHost.Child is ScrollViewer previous && ReferenceEquals(previous.Content, Body)) previous.Content = null;
        ContentHost.Child = child;
    }
    protected abstract void Reset();
    protected new abstract void StateChanged();
    protected virtual Task BeforeDeviceChange() => Task.CompletedTask;
    protected async Task<JsonNode?> Rpc(string method, JsonObject? args = null)
    {
        var generation = Generation; var device = Device ?? throw new IOException("Choose a phone");
        var result = App.Demo ? await PreviewData.RequestAsync(Client.Feature, method, args) : await Client.RequestAsync(device, method, args);
        if (generation != Generation || device != Device) throw new OperationCanceledException(); return result;
    }
    protected void Run(Func<Task> action) => _ = RunAsync(action);
    protected async Task RunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { Error(e.Message); }
    }
    protected void Error(string message) { Notice.Title = "Could not finish"; Notice.Message = message; Notice.Severity = InfoBarSeverity.Error; Notice.IsOpen = true; }
    protected void Inform(string message) { Notice.Title = ""; Notice.Message = message; Notice.Severity = InfoBarSeverity.Informational; Notice.IsOpen = true; }
    protected Button Button(string title, Func<Task> action, bool accent = false) => Ui.Button(title, () => Run(action), accent);
    protected Button Command(string title, string method, JsonObject? args = null, bool enabled = true)
    {
        var button = Button(title, async () => { await Rpc(method, args); }); button.IsEnabled = enabled; return button;
    }
    protected async Task<bool> Confirm(string title, string description)
    {
        var generation = Generation;
        var dialog = new ContentDialog { Owner = this, Title = title, Content = description, PrimaryButtonText = "Delete", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary && generation == Generation && Ready;
    }
    protected async Task<JsonObject?> Form(string title, IEnumerable<(string Key, string Label, string Value)> fields)
    {
        var generation = Generation; var panel = Ui.Stack(12); var entries = new Dictionary<string, TextBox>();
        foreach (var (key, label, value) in fields) { var box = Ui.Entry(label); box.Header = label; box.Text = value; entries[key] = box; panel.Children.Add(box); }
        var dialog = new ContentDialog { Owner = this, Title = title, Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, PrimaryButtonText = "Save", CloseButtonText = "Cancel" };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || generation != Generation || !Ready) return null;
        var result = new JsonObject(); foreach (var (key, entry) in entries) result[key] = entry.Text; return result;
    }
    protected static IEnumerable<JsonObject> Items(JsonNode? value) => (value as JsonArray ?? new()).OfType<JsonObject>();
    protected static string Date(long time) { try { return DateTimeOffset.FromUnixTimeMilliseconds(time).LocalDateTime.ToString("g"); } catch { return ""; } }
}


