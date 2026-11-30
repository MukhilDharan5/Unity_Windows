using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

internal sealed class MessagesWindow : CompanionWindow
{
    private readonly Action<string?, string> phone;
    private readonly ListBox inbox = new() { BorderThickness = new(0), Background = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel thread = Ui.Stack(8), conversationActions = Ui.Stack(6, true);
    private readonly TextBox search = Ui.Entry("Search messages"), recipient = Ui.Entry("Phone number"), composer = Ui.Entry("Text message · SMS");
    private readonly ComboBox subscriptions = new() { Header = "SIM", MinWidth = 160 };
    private readonly TextBlock heading = Ui.Text("Choose a conversation", 22, true);
    private readonly ScrollViewer threadScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly DispatcherTimer draftTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly SemaphoreSlim draftGate = new(1);
    private readonly SmsSendIntent intent = new();
    private readonly List<JsonObject> conversations = [], messages = [];
    private JsonObject? selected;
    private JsonNode? cursor, messageCursor;
    private string query = "", pendingRecipient = "";
    private bool buildingInbox;
    private bool archived, restoring, draftLoaded, draftDirty, sending, active = true;
    private bool scrollToLatest;
    private long draftVersion;
    private int listRequest, threadRequest, selection;
    private Action? resizePanes;
    private Button send = null!;
    internal bool HasPendingSubmission => sending;
    internal Task SaveBeforeExit() => BeforeDeviceChange();
    public MessagesWindow(UnityHost host, string? device, string address, Action<string?, string> phone) : base(host, "sms", "Unity Messages", device)
    {
        this.phone = phone; pendingRecipient = address;
        inbox.SelectionChanged += (_, _) => { if (!buildingInbox && inbox.SelectedItem is ListBoxItem { Tag: JsonObject item }) Run(() => Open(item, query.Length > 0)); };
        draftTimer.Tick += (_, _) => { draftTimer.Stop(); Run(FlushDraft); };
        composer.TextChanged += (_, _) => { if (!restoring) { draftDirty = true; draftTimer.Stop(); draftTimer.Start(); } };
        Activated += (_, _) => { active = true; if (Ready && selected != null) Run(MarkRead); };
        Deactivated += (_, _) => active = false;
        Closing += (_, e) =>
        {
            if (sending) { e.Cancel = true; Inform("Wait for the current submission to finish before closing."); return; }
            if (Ready && draftDirty)
            {
                e.Cancel = true; Run(async () => { await FlushDraft(); if (!draftDirty) Close(); });
            }
        };
        Ui.Shortcut(this, Key.N, () => Run(() => NewMessage()));
        Ui.Shortcut(this, Key.F, () => search.Focus());
        composer.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            var shift = Keyboard.Modifiers & ModifierKeys.Shift;
            if (shift == 0) { e.Handled = true; Run(Send); }
        };
    }
    public void Compose(string? device, string address)
    {
        // Flush to the current phone before changing either device or recipient.
        Run(async () => { if (Ready) await FlushDraft(); pendingRecipient = address; SelectDevice(device); if (Ready && address.Length > 0) { pendingRecipient = ""; await NewMessage(address); } });
    }
    protected override void Reset()
    {
        selection++; listRequest++; threadRequest++; draftTimer.Stop(); intent.Clear(); conversations.Clear(); messages.Clear(); inbox.Items.Clear(); thread.Children.Clear();
        selected = null; cursor = messageCursor = null; draftLoaded = draftDirty = sending = false; SetText(""); composer.IsEnabled = false;
        recipient.Text = ""; search.Text = ""; query = ""; heading.Text = "Choose a conversation"; subscriptions.Items.Clear(); conversationActions.Children.Clear();
        foreach (var control in new FrameworkElement[] { search, recipient, composer, subscriptions, heading, conversationActions, inbox, threadScroll })
        {
            if (control.Parent is Panel panel) panel.Children.Remove(control);
            else if (control.Parent is ScrollViewer scroll) scroll.Content = null;
        }
        search.TextChanged -= SearchChanged; searchTimer.Stop(); resizePanes = null;
    }
    protected override async Task BeforeDeviceChange() { Wire.Require(!sending, "Wait for this submission before switching phones"); if (Ready) await FlushDraft(); }
    protected override void Build()
    {
        var split = new Grid(); split.ColumnDefinitions.Add(new() { Width = new(304) }); split.ColumnDefinitions.Add(new());
        var sidebar = new Grid { Background = Ui.Brush("UnitySidebar") };
        sidebar.RowDefinitions.Add(new() { Height = GridLength.Auto }); sidebar.RowDefinitions.Add(new());
        sidebar.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var tools = Ui.Stack(10); tools.Margin = new(16, 14, 16, 12);
        var actions = Ui.Stack(6, true);
        actions.Children.Add(Button("New message", () => NewMessage()));
        var options = Ui.Button("⋯", () => { });
        AutomationProperties.SetName(options, "Conversation list options");
        options.Click += (_, _) =>
        {
            var menu = new ContextMenu(); Ui.Menu(menu, "Refresh", () => Run(() => LoadList()));
            Ui.Menu(menu, archived ? "Show all messages" : "Show archived", () => { archived = !archived; Run(() => LoadList()); });
            Ui.Menu(menu, "Load more", () => Run(() => LoadList(true)), cursor != null);
            menu.PlacementTarget = options; menu.IsOpen = true;
        };
        actions.Children.Add(options); tools.Children.Add(actions); tools.Children.Add(search);
        sidebar.Children.Add(tools); Grid.SetRow(inbox, 1); sidebar.Children.Add(inbox);
        VirtualizingPanel.SetIsVirtualizing(inbox, true); VirtualizingPanel.SetVirtualizationMode(inbox, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(inbox, ScrollBarVisibility.Disabled);
        var caption = Ui.Text(App.Demo ? "Preview · sample data" : "SMS through your phone", 11, dim: true); caption.Margin = new(18, 12, 18, 16); Grid.SetRow(caption, 2); sidebar.Children.Add(caption);
        split.Children.Add(sidebar);
        var chat = new Grid(); chat.RowDefinitions.Add(new() { Height = GridLength.Auto }); chat.RowDefinitions.Add(new()); chat.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new Grid { Margin = new(24, 10, 24, 10) }; header.ColumnDefinitions.Add(new()); header.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.FontSize = 16; heading.TextTrimming = TextTrimming.CharacterEllipsis; heading.TextWrapping = TextWrapping.NoWrap; header.Children.Add(heading);
        Grid.SetColumn(conversationActions, 1); header.Children.Add(conversationActions); chat.Children.Add(header);
        thread.Margin = new(24, 10, 24, 12); thread.MaxWidth = 860; thread.HorizontalAlignment = HorizontalAlignment.Stretch; threadScroll.Content = thread;
        Grid.SetRow(threadScroll, 1); chat.Children.Add(threadScroll);
        var footer = new Grid { Margin = new(20, 8, 20, 18) }; footer.RowDefinitions.Add(new() { Height = GridLength.Auto }); footer.RowDefinitions.Add(new() { Height = GridLength.Auto });
        subscriptions.Header = ""; subscriptions.MinWidth = 120; subscriptions.HorizontalAlignment = HorizontalAlignment.Left; subscriptions.Margin = new(0, 0, 0, 6); footer.Children.Add(subscriptions);
        var compose = new Grid { ColumnSpacing = 8 }; compose.ColumnDefinitions.Add(new()); compose.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        composer.AcceptsReturn = true; composer.TextWrapping = TextWrapping.Wrap; composer.MinHeight = 42; composer.MaxHeight = 140; composer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        compose.Children.Add(composer); send = Button("↑", Send, true); AutomationProperties.SetName(send, "Send SMS"); send.Width = 42; send.Height = 42; send.Padding = new(0); send.CornerRadius = new(21); send.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(send, 1); compose.Children.Add(send); Grid.SetRow(compose, 1); footer.Children.Add(compose); Grid.SetRow(footer, 2); chat.Children.Add(footer);
        Grid.SetColumn(chat, 1); split.Children.Add(chat); UseBody(split);
        void Resize()
        {
            var narrow = Layout.ActualWidth < 650;
            split.ColumnDefinitions[0].Width = narrow ? new(selected == null ? 1 : 0, GridUnitType.Star) : new(Math.Clamp(Layout.ActualWidth * .29, 280, 340));
            split.ColumnDefinitions[1].Width = new(narrow && selected == null ? 0 : 1, GridUnitType.Star);
            sidebar.Visibility = narrow && selected != null ? Visibility.Collapsed : Visibility.Visible; chat.Visibility = narrow && selected == null ? Visibility.Collapsed : Visibility.Visible;
        }
        resizePanes = Resize; split.SizeChanged += (_, _) => Resize(); Resize();
        search.TextChanged += SearchChanged;
        Run(async () =>
        {
            var sims = await Rpc("listSubscriptions"); subscriptions.Items.Clear(); subscriptions.Items.Add(new ComboBoxItem { Content = "Phone default", Tag = null });
            foreach (var sim in Items(sims)) subscriptions.Items.Add(new ComboBoxItem { Content = sim.Str("label", "SIM " + sim.Num("id")), Tag = sim.Num("id") });
            subscriptions.SelectedIndex = 0; subscriptions.Visibility = subscriptions.Items.Count > 2 ? Visibility.Visible : Visibility.Collapsed;
            await LoadList(); if (pendingRecipient.Length > 0) { var address = pendingRecipient; pendingRecipient = ""; await NewMessage(address); }
        });
    }
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        searchTimer.Stop(); searchTimer.Tick -= SearchTick; searchTimer.Tick += SearchTick; searchTimer.Start();
    }
    private void SearchTick(object? sender, EventArgs e) { searchTimer.Stop(); query = search.Text.Trim(); Run(() => LoadList()); }
    protected override void StateChanged()
    {
        var evt = State["messages_event"]; var data = evt?["data"];
        if (evt.Str("event") == "MESSAGE_RECEIVED" && selected != null && data.Str("threadId") == selected.Str("id") && data is JsonObject item)
        {
            var incoming = (JsonObject)item.DeepClone(); incoming["type"] = 1; incoming["status"] = -1;
            messages.RemoveAll(m => m.Str("id") == incoming.Str("id")); messages.Add(incoming); RenderThread();
        }
        Run(async () =>
        {
            await LoadList(); if (selected != null)
            {
                await LoadThread();
                if (evt.Str("event") == "DRAFT_CHANGED" && data.Str("address") == selected.Str("address") && !draftDirty && draftGate.CurrentCount > 0) await LoadDraft();
            }
        });
    }
    private async Task LoadList(bool more = false)
    {
        var request = ++listRequest; var args = Wire.Object(("limit", 40), ("query", query), ("archived", archived)); if (more && cursor != null) args["cursor"] = cursor.DeepClone();
        var result = await Rpc(query.Length > 0 ? "searchMessages" : "listConversations", args);
        if (request != listRequest) return; if (!more) conversations.Clear();
        foreach (var item in Items(result?["items"])) { conversations.RemoveAll(c => c.Str("id") == item.Str("id")); conversations.Add(item); }
        cursor = result?["nextCursor"]?.DeepClone(); buildingInbox = true; inbox.Items.Clear();
        foreach (var item in conversations.OrderByDescending(c => c.Bool("pinned")).ThenByDescending(c => c.Num("timestamp")))
        {
            var row = new ListBoxItem { Content = Ui.PersonRow(item.Str("name", item.Str("address")), item.Str("preview", item.Str("body")), item.Bool("unread"), item.Bool("pinned")), Tag = item, Style = (Style)Application.Current.Resources["ConversationItemStyle"] };
            AutomationProperties.SetName(row, item.Str("name", item.Str("address"))); inbox.Items.Add(row);
            if (selected?.Str("id") == item.Str("id")) inbox.SelectedItem = row;
        }
        if (cursor != null) inbox.Items.Add(Button("More conversations", () => LoadList(true)));
        if (conversations.Count == 0) inbox.Items.Add(Ui.Text("No messages"));
        buildingInbox = false;
        if (selected != null && query.Length == 0 && conversations.FirstOrDefault(c => c.Str("id") == selected.Str("id")) is JsonObject current) { selected = (JsonObject)current.DeepClone(); RenderActions(); }
    }
    private async Task NewMessage(string address = "")
    {
        if (!Ready) return;
        Wire.Require(!sending, "Wait for the current submission before changing conversations");
        if (address.Length == 0)
        {
            var form = await Form("New message", [("query", "Phone number or contact name", "")]); if (form == null) return;
            address = form.Str("query");
            try { address = SmsSendIntent.NormalizeAddress(address); }
            catch (InvalidDataException)
            {
                var contacts = await Rpc("searchContacts", Wire.Object(("query", address), ("limit", 30)));
                inbox.Items.Clear(); foreach (var c in Items(contacts?["items"])) inbox.Items.Add(Button(c.Str("name") + " · " + c.Str("number"), () => NewMessage(c.Str("number")))); return;
            }
        }
        await FlushDraft(); var resolved = await Rpc("resolveConversation", Wire.Object(("address", SmsSendIntent.NormalizeAddress(address)))) as JsonObject ?? throw new IOException("Could not resolve recipient"); await Open(resolved);
    }
    private async Task Open(JsonObject item, bool searchResult = false)
    {
        Wire.Require(!sending, "Wait for the current submission before changing conversations");
        await FlushDraft(); selection++; threadRequest++; draftTimer.Stop(); selected = (JsonObject)item.DeepClone(); if (searchResult) selected["id"] = item["threadId"]?.DeepClone();
        scrollToLatest = true; messages.Clear(); intent.Clear(); messageCursor = null; draftLoaded = draftDirty = false; SetText(""); composer.IsEnabled = false;
        buildingInbox = true;
        inbox.SelectedItem = inbox.Items.OfType<ListBoxItem>().FirstOrDefault(row => row.Tag is JsonObject value && value.Str("id") == selected.Str("id"));
        buildingInbox = false;
        heading.Text = item.Str("name", item.Str("address")); recipient.Text = item.Str("address"); RenderActions(); RenderThread();
        // The layout switches panes on narrow windows when the selected conversation changes.
        resizePanes?.Invoke(); await LoadThread(); await LoadDraft(); if (active) await MarkRead();
    }
    private void RenderActions()
    {
        conversationActions.Children.Clear(); if (selected == null) return;
        var back = Button("‹", async () => { await FlushDraft(); selected = null; selection++; buildingInbox = true; inbox.SelectedItem = null; buildingInbox = false; heading.Text = "Choose a conversation"; thread.Children.Clear(); composer.IsEnabled = false; resizePanes?.Invoke(); });
        AutomationProperties.SetName(back, "Back to conversations"); back.Style = (Style)Application.Current.Resources["QuietButtonStyle"]; conversationActions.Children.Add(back);
        var call = Ui.Button("Call", () => phone(Device, selected.Str("address"))); call.Style = (Style)Application.Current.Resources["QuietButtonStyle"]; conversationActions.Children.Add(call);
        var more = Ui.Button("⋯", () => { }); AutomationProperties.SetName(more, "Conversation options");
        more.Click += (_, _) =>
        {
            var menu = new ContextMenu();
            foreach (var (key, title) in new[] { ("pinned", "Pin"), ("archived", "Archive"), ("muted", "Mute alerts") })
                Ui.Menu(menu, (selected.Bool(key) ? "Undo " : "") + title, () => Run(async () => { await Rpc("setConversation", Wire.Object(("threadId", selected.Str("id")), (key, !selected.Bool(key)))); await LoadList(); }));
            Ui.Menu(menu, "Earlier messages", () => Run(() => LoadThread(true)), messageCursor != null);
            Ui.Menu(menu, "Save draft", () => Run(FlushDraft)); Ui.Menu(menu, "Reload shared draft", () => Run(() => LoadDraft(true)));
            menu.Items.Add(new Separator());
            Ui.Menu(menu, "Delete conversation", () => Run(async () =>
            {
                if (await Confirm("Delete conversation?", "This deletes the SMS conversation from your phone."))
                {
                    await Rpc("deleteConversation", Wire.Object(("threadId", selected.Str("id")))); selected = null; selection++; draftDirty = draftLoaded = false; SetText(""); messages.Clear(); thread.Children.Clear(); composer.IsEnabled = false; resizePanes?.Invoke(); await LoadList();
                }
            }));
            menu.PlacementTarget = more; menu.IsOpen = true;
        };
        conversationActions.Children.Add(more);
    }
    private async Task LoadThread(bool older = false)
    {
        if (selected == null) return; var token = selection; var request = ++threadRequest;
        var args = Wire.Object(("threadId", selected.Str("id")), ("limit", 60)); if (older && messageCursor != null) args["cursor"] = messageCursor.DeepClone();
        var result = await Rpc("listMessages", args); if (token != selection || request != threadRequest) return;
        if (!older) messages.Clear(); foreach (var item in Items(result?["items"])) { messages.RemoveAll(m => m.Str("id") == item.Str("id")); messages.Add(item); }
        messageCursor = result?["nextCursor"]?.DeepClone(); RenderThread(older);
        if (active && messages.Any(m => m.Num("type", 1) == 1 && !m.Bool("read"))) await MarkRead();
    }
    private Task MarkRead() => selected == null ? Task.CompletedTask : Rpc("markRead", Wire.Object(("threadId", selected.Str("id"))));
    private void RenderThread(bool older = false)
    {
        var oldHeight = threadScroll.ExtentHeight; var oldOffset = threadScroll.VerticalOffset;
        var showLatest = scrollToLatest || threadScroll.ScrollableHeight - oldOffset < 48;
        thread.Children.Clear(); if (messageCursor != null) thread.Children.Add(Button("Earlier messages", () => LoadThread(true)));
        long previous = 0;
        foreach (var item in messages.OrderBy(m => m.Num("timestamp")).ThenBy(m => long.TryParse(m.Str("id"), out var id) ? id : 0))
        {
            if (previous == 0 || item.Num("timestamp") - previous > 3600000) { var date = Ui.Text(Date(item.Num("timestamp")), 11, dim: true); date.HorizontalAlignment = HorizontalAlignment.Center; date.Margin = new(0, 12, 0, 12); thread.Children.Add(date); } previous = item.Num("timestamp");
            var outgoing = item.Num("type", 1) != 1; var text = Ui.Selectable(item.Str("body"));
            var panel = Ui.Stack(4); panel.Children.Add(text); if (outgoing) panel.Children.Add(Ui.Text(SmsSendIntent.Status(item), 11, dim: true));
            var bubble = Ui.Card(panel, 14); bubble.BorderThickness = new(0); bubble.MaxWidth = 520; bubble.HorizontalAlignment = outgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (outgoing) bubble.Background = Ui.Brush("UnityOutgoing"); else bubble.Background = Ui.Brush("UnityInset"); thread.Children.Add(bubble);
        }
        if (messages.Count > 0)
        {
            scrollToLatest = false;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (older) threadScroll.ScrollToVerticalOffset(oldOffset + Math.Max(0, threadScroll.ExtentHeight - oldHeight));
                else if (showLatest) threadScroll.ScrollToEnd();
                else threadScroll.ScrollToVerticalOffset(oldOffset);
            }, DispatcherPriority.Loaded);
        }
    }
    private void SetText(string value) { restoring = true; composer.Text = value; restoring = false; }
    private async Task LoadDraft(bool force = false)
    {
        if (selected == null) return; var token = selection; var address = selected.Str("address");
        try { SmsSendIntent.NormalizeAddress(address); } catch (InvalidDataException) { composer.IsEnabled = false; Inform("This sender does not accept SMS replies."); return; }
        if ((draftDirty || sending) && !force) return;
        var draft = await Rpc("getDraft", Wire.Object(("address", address))); if (token != selection || (!force && draftDirty)) return;
        draftVersion = draft.Num("version"); draftLoaded = true; draftDirty = false; SetText(draft.Str("body")); composer.IsEnabled = true;
    }
    private async Task FlushDraft()
    {
        draftTimer.Stop(); await draftGate.WaitAsync();
        try
        {
            while (draftDirty && selected != null && Ready)
            {
                Wire.Require(draftLoaded, "Your draft changed on another device. Copy your text, then reload the shared draft.");
                var token = selection; var text = composer.Text; var address = selected.Str("address");
                JsonNode? draft;
                try { draft = await Rpc("setDraft", Wire.Object(("address", address), ("body", text), ("expectedVersion", draftVersion))); }
                catch (Exception e) { if (e.Message.Contains("DRAFT_CONFLICT")) draftLoaded = false; throw; }
                if (token != selection) return; draftVersion = draft.Num("version"); draftDirty = composer.Text != text;
            }
        }
        finally { draftGate.Release(); }
    }
    private async Task Send()
    {
        if (sending || selected == null) return;
        Wire.Require(draftLoaded && Ready && !string.IsNullOrWhiteSpace(composer.Text), "Open a recipient and enter a message");
        sending = true; send.IsEnabled = false; composer.IsEnabled = false; Devices.IsEnabled = false; inbox.IsHitTestVisible = false;
        foreach (var button in conversationActions.Children.OfType<Button>()) button.IsEnabled = false;
        try
        {
            await FlushDraft(); var token = selection; var sim = (subscriptions.SelectedItem as ComboBoxItem)?.Tag as long?;
            var args = intent.Prepare(selected.Str("address"), composer.Text, sim, draftVersion);
            var result = await Rpc("sendSms", args); if (token != selection) return;
            if (result.Str("state") is "submission_unknown" or "failed") { Error("Submission " + result.Str("state") + ". Review this message on your phone. Your text and submission nonce are preserved."); return; }
            if (result.Str("threadId").Length > 0) selected["id"] = result.Str("threadId");
            intent.Clear(); draftDirty = false; await LoadDraft(true); await LoadThread();
            Inform("Submitted to Android. Sent and delivered status depends on carrier reports.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Error(e.Message + " Your text is preserved. Sending is never retried automatically; an explicit retry of the same content uses the same submission nonce.");
        }
        finally { sending = false; send.IsEnabled = Ready; composer.IsEnabled = Ready && draftLoaded; Devices.IsEnabled = true; inbox.IsHitTestVisible = true; foreach (var button in conversationActions.Children.OfType<Button>()) button.IsEnabled = Ready; }
    }
}





