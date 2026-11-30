using System.Text.Json.Nodes;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Unity.Core;

namespace Unity.Windows;

internal sealed class MessagesWindow : CompanionWindow
{
    private readonly Action<string?, string> phone;
    private readonly StackPanel inbox = Ui.Stack(6), thread = Ui.Stack(8), conversationActions = Ui.Stack(6, true);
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
    private bool archived, restoring, draftLoaded, draftDirty, sending, active = true;
    private long draftVersion;
    private int listRequest, threadRequest, selection;
    private Action? resizePanes;
    private Button send = null!;
    public MessagesWindow(UnityHost host, string? device, string address, Action<string?, string> phone) : base(host, "sms", "Unity Messages", device)
    {
        this.phone = phone; pendingRecipient = address;
        draftTimer.Tick += (_, _) => { draftTimer.Stop(); Run(FlushDraft); };
        composer.TextChanged += (_, _) => { if (!restoring) { draftDirty = true; draftTimer.Stop(); draftTimer.Start(); } };
        Activated += (_, e) => { active = e.WindowActivationState != WindowActivationState.Deactivated; if (active && Ready && selected != null) Run(MarkRead); };
        AppWindow.Closing += (_, e) =>
        {
            if (sending) { e.Cancel = true; Inform("Wait for the current submission to finish before closing."); return; }
            if (Ready && draftDirty)
            {
                e.Cancel = true; Run(async () => { await FlushDraft(); if (!draftDirty) Close(); });
            }
        };
        var newKey = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.N, Modifiers = global::Windows.System.VirtualKeyModifiers.Control };
        newKey.Invoked += (_, e) => { Run(() => NewMessage()); e.Handled = true; }; Layout.KeyboardAccelerators.Add(newKey);
        var find = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.F, Modifiers = global::Windows.System.VirtualKeyModifiers.Control };
        find.Invoked += (_, e) => { search.Focus(FocusState.Keyboard); e.Handled = true; }; Layout.KeyboardAccelerators.Add(find);
        composer.KeyDown += (_, e) =>
        {
            if (e.Key != global::Windows.System.VirtualKey.Enter) return;
            var shift = global::Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Shift);
            if ((shift & global::Windows.UI.Core.CoreVirtualKeyStates.Down) == 0) { e.Handled = true; Run(Send); }
        };
    }
    public void Compose(string? device, string address)
    {
        // Flush to the current phone before changing either device or recipient.
        Run(async () => { if (Ready) await FlushDraft(); pendingRecipient = address; SelectDevice(device); if (Ready && address.Length > 0) { pendingRecipient = ""; await NewMessage(address); } });
    }
    protected override void Reset()
    {
        selection++; listRequest++; threadRequest++; draftTimer.Stop(); intent.Clear(); conversations.Clear(); messages.Clear(); inbox.Children.Clear(); thread.Children.Clear();
        selected = null; cursor = messageCursor = null; draftLoaded = draftDirty = sending = false; SetText(""); composer.IsEnabled = false;
        recipient.Text = ""; search.Text = ""; query = ""; heading.Text = "Choose a conversation"; subscriptions.Items.Clear(); conversationActions.Children.Clear();
        foreach (var control in new FrameworkElement[] { search, recipient, composer, subscriptions, heading, conversationActions, inbox, threadScroll })
        {
            if (control.Parent is Panel panel) panel.Children.Remove(control);
            else if (control.Parent is ScrollViewer scroll) scroll.Content = null;
        }
        resizePanes = null;
    }
    protected override async Task BeforeDeviceChange() { Wire.Require(!sending, "Wait for this submission before switching phones"); if (Ready) await FlushDraft(); }
    protected override void Build()
    {
        Body.Children.Clear(); var toolbar = Ui.Stack(8, true); toolbar.Children.Add(Button("New message", () => NewMessage())); toolbar.Children.Add(search);
        toolbar.Children.Add(Button("Search", async () => { query = search.Text.Trim(); await LoadList(); }));
        var archive = new ToggleSwitch { Header = "Archived", IsOn = archived }; archive.Toggled += (_, _) => { archived = archive.IsOn; Run(() => LoadList()); }; toolbar.Children.Add(archive);
        toolbar.Children.Add(Button("Refresh", () => LoadList())); Body.Children.Add(toolbar);
        var split = new Grid { ColumnSpacing = 20, MinHeight = 400 }; split.ColumnDefinitions.Add(new() { Width = new(320) }); split.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        var inboxScroll = new ScrollViewer { Content = inbox, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; split.Children.Add(inboxScroll);
        var chat = new Grid { RowSpacing = 12 }; chat.RowDefinitions.Add(new() { Height = GridLength.Auto }); chat.RowDefinitions.Add(new() { Height = GridLength.Auto }); chat.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) }); chat.RowDefinitions.Add(new() { Height = GridLength.Auto });
        chat.Children.Add(heading); Grid.SetRow(conversationActions, 1); chat.Children.Add(conversationActions);
        threadScroll.Content = thread; Grid.SetRow(threadScroll, 2); chat.Children.Add(threadScroll);
        var footer = Ui.Stack(8); recipient.Header = "Recipient"; footer.Children.Add(recipient);
        footer.Children.Add(Button("Open recipient", () => NewMessage(recipient.Text))); footer.Children.Add(subscriptions);
        composer.AcceptsReturn = true; composer.TextWrapping = TextWrapping.Wrap; composer.MinHeight = 68; composer.MaxHeight = 140; footer.Children.Add(composer);
        send = Button("Send SMS", Send, true); footer.Children.Add(send);
        footer.Children.Add(Button("Reload shared draft", async () => { await LoadDraft(true); }));
        footer.Children.Add(Ui.Text("SMS only · Android sends using its mobile plan. MMS and RCS are unavailable.", 12, dim: true)); Grid.SetRow(footer, 3); chat.Children.Add(footer);
        Grid.SetColumn(chat, 1); split.Children.Add(chat); Body.Children.Add(split);
        void Resize()
        {
            split.Height = Math.Max(480, Layout.ActualHeight - 150);
            var narrow = Layout.ActualWidth < 760;
            split.ColumnDefinitions[0].Width = narrow ? new(selected == null ? 1 : 0, GridUnitType.Star) : new(320);
            split.ColumnDefinitions[1].Width = new(narrow && selected == null ? 0 : 1, GridUnitType.Star);
            inboxScroll.Visibility = narrow && selected != null ? Visibility.Collapsed : Visibility.Visible;
            chat.Visibility = narrow && selected == null ? Visibility.Collapsed : Visibility.Visible;
        }
        resizePanes = Resize; split.SizeChanged += (_, _) => Resize(); Resize(); Run(async () =>
        {
            var sims = await Rpc("listSubscriptions"); subscriptions.Items.Clear(); subscriptions.Items.Add(new ComboBoxItem { Content = "Phone default", Tag = null });
            foreach (var sim in Items(sims)) subscriptions.Items.Add(new ComboBoxItem { Content = sim.Str("label", "SIM " + sim.Num("id")), Tag = sim.Num("id") }); subscriptions.SelectedIndex = 0;
            await LoadList(); if (pendingRecipient.Length > 0) { var address = pendingRecipient; pendingRecipient = ""; await NewMessage(address); }
        });
    }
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
        cursor = result?["nextCursor"]?.DeepClone(); inbox.Children.Clear();
        foreach (var item in conversations.OrderByDescending(c => c.Bool("pinned")).ThenByDescending(c => c.Num("timestamp")))
        {
            var title = (item.Bool("unread") ? "● " : "") + (item.Bool("pinned") ? "★ " : "") + item.Str("name", item.Str("address"));
            var button = Button(title + "\n" + item.Str("preview", item.Str("body")) + "\n" + Date(item.Num("timestamp")), () => Open(item, query.Length > 0)); button.HorizontalAlignment = HorizontalAlignment.Stretch; button.HorizontalContentAlignment = HorizontalAlignment.Left; inbox.Children.Add(button);
        }
        if (cursor != null) inbox.Children.Add(Button("More conversations", () => LoadList(true)));
        if (conversations.Count == 0) inbox.Children.Add(Ui.Text("No messages"));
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
                inbox.Children.Clear(); foreach (var c in Items(contacts?["items"])) inbox.Children.Add(Button(c.Str("name") + " · " + c.Str("number"), () => NewMessage(c.Str("number")))); return;
            }
        }
        await FlushDraft(); var resolved = await Rpc("resolveConversation", Wire.Object(("address", SmsSendIntent.NormalizeAddress(address)))) as JsonObject ?? throw new IOException("Could not resolve recipient"); await Open(resolved);
    }
    private async Task Open(JsonObject item, bool searchResult = false)
    {
        Wire.Require(!sending, "Wait for the current submission before changing conversations");
        await FlushDraft(); selection++; threadRequest++; draftTimer.Stop(); selected = (JsonObject)item.DeepClone(); if (searchResult) selected["id"] = item["threadId"]?.DeepClone();
        messages.Clear(); intent.Clear(); messageCursor = null; draftLoaded = draftDirty = false; SetText(""); composer.IsEnabled = false;
        heading.Text = item.Str("name", item.Str("address")); recipient.Text = item.Str("address"); RenderActions(); RenderThread();
        // The layout switches panes on narrow windows when the selected conversation changes.
        resizePanes?.Invoke(); await LoadThread(); await LoadDraft(); if (active) await MarkRead();
    }
    private void RenderActions()
    {
        conversationActions.Children.Clear(); if (selected == null) return;
        conversationActions.Children.Add(Button("Inbox", async () => { await FlushDraft(); selected = null; selection++; heading.Text = "Choose a conversation"; thread.Children.Clear(); composer.IsEnabled = false; resizePanes?.Invoke(); }));
        conversationActions.Children.Add(Ui.Button("Call", () => phone(Device, selected.Str("address"))));
        foreach (var (key, title) in new[] { ("pinned", "Pin"), ("archived", "Archive"), ("muted", "Mute alerts") })
            conversationActions.Children.Add(Button((selected.Bool(key) ? "Undo " : "") + title, async () => { await Rpc("setConversation", Wire.Object(("threadId", selected.Str("id")), (key, !selected.Bool(key)))); await LoadList(); }));
        conversationActions.Children.Add(Button("Delete", async () =>
        {
            if (await Confirm("Delete conversation?", "This deletes the SMS conversation from your phone."))
            {
                await Rpc("deleteConversation", Wire.Object(("threadId", selected.Str("id")))); selected = null; selection++; draftDirty = draftLoaded = false; SetText(""); messages.Clear(); thread.Children.Clear(); await LoadList();
            }
        }));
    }
    private async Task LoadThread(bool older = false)
    {
        if (selected == null) return; var token = selection; var request = ++threadRequest;
        var args = Wire.Object(("threadId", selected.Str("id")), ("limit", 60)); if (older && messageCursor != null) args["cursor"] = messageCursor.DeepClone();
        var result = await Rpc("listMessages", args); if (token != selection || request != threadRequest) return;
        if (!older) messages.Clear(); foreach (var item in Items(result?["items"])) { messages.RemoveAll(m => m.Str("id") == item.Str("id")); messages.Add(item); }
        messageCursor = result?["nextCursor"]?.DeepClone(); RenderThread();
        if (active && messages.Any(m => m.Num("type", 1) == 1 && !m.Bool("read"))) await MarkRead();
    }
    private Task MarkRead() => selected == null ? Task.CompletedTask : Rpc("markRead", Wire.Object(("threadId", selected.Str("id"))));
    private void RenderThread()
    {
        thread.Children.Clear(); if (messageCursor != null) thread.Children.Add(Button("Earlier messages", () => LoadThread(true)));
        long previous = 0;
        foreach (var item in messages.OrderBy(m => m.Num("timestamp")).ThenBy(m => long.TryParse(m.Str("id"), out var id) ? id : 0))
        {
            if (previous == 0 || item.Num("timestamp") - previous > 3600000) thread.Children.Add(Ui.Text(Date(item.Num("timestamp")), 12, dim: true)); previous = item.Num("timestamp");
            var outgoing = item.Num("type", 1) != 1; var text = Ui.Text(item.Str("body")); text.IsTextSelectionEnabled = true;
            var panel = Ui.Stack(4); panel.Children.Add(text); if (outgoing) panel.Children.Add(Ui.Text(SmsSendIntent.Status(item), 11, dim: true));
            var bubble = Ui.Card(panel, 14); bubble.MaxWidth = 520; bubble.HorizontalAlignment = outgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            if (outgoing) bubble.Background = new SolidColorBrush(Layout.ActualTheme == ElementTheme.Dark ? global::Windows.UI.Color.FromArgb(255, 25, 75, 39) : global::Windows.UI.Color.FromArgb(255, 205, 242, 211)); thread.Children.Add(bubble);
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
