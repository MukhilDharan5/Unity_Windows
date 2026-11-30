using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Unity.Core;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace Unity.Windows;

internal sealed partial class PhoneWindow
{
    private async Task OpenContact(string id)
    {
        var contact = await Rpc("getContact", Wire.Object(("contactId", id))) as JsonObject ?? throw new IOException("Contact no longer exists");
        listVersion++; content.Children.Clear(); content.Children.Add(Ui.Button("Back", BuildSection));
        content.Children.Add(Ui.Text(contact.Str("name"), 28, true));
        var photo = new Image { Width = 88, Height = 88 }; content.Children.Add(photo);
        Run(async () => { var result = await Rpc("getContactPhoto", Wire.Object(("contactId", id))); await SetPhoto(photo, result.Str("photo")); });
        var args = Wire.Object(("contactId", id)); var actions = Ui.Stack(8, true);
        actions.Children.Add(Button("Call", () => ChooseNumber(contact, n => Dial(n))));
        actions.Children.Add(Button("Message", () => ChooseNumber(contact, n => { message(Device, n); return Task.CompletedTask; })));
        actions.Children.Add(Button(contact.Bool("starred") ? "Remove favorite" : "Favorite", async () => { await Rpc("setContactFavorite", Wire.Object(("contactId", id), ("starred", !contact.Bool("starred")))); await OpenContact(id); }));
        actions.Children.Add(Button("Edit", () => EditContact(id))); content.Children.Add(actions);
        content.Children.Add(Command("Edit on phone", "editContactOnPhone", args));
        foreach (var field in Items(contact["fields"]))
        {
            var mime = field.Str("mime"); var value = field.Str("value");
            var row = Ui.Stack(6); row.Children.Add(Ui.Text(field.Str("label", FieldName(mime)), 12, dim: true)); var text = Ui.Text(value + (field.Str("extra").Length > 0 ? " · " + field.Str("extra") : "")); text.IsTextSelectionEnabled = true; row.Children.Add(text);
            if (mime.Contains("phone")) { row.Children.Add(Button("Call " + value, () => Dial(value))); row.Children.Add(Ui.Button("Message", () => message(Device, value))); }
            if (mime.Contains("email")) row.Children.Add(Button("Email", async () => { await global::Windows.System.Launcher.LaunchUriAsync(new Uri("mailto:" + Uri.EscapeDataString(value))); }));
            if (mime.Contains("website") && Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "https" or "http") row.Children.Add(Button("Open website", async () => { await global::Windows.System.Launcher.LaunchUriAsync(url); }));
            content.Children.Add(Ui.Card(row, 14));
        }
        foreach (var account in Items(contact["accounts"]))
        {
            var raw = account.Str("rawId"); var writable = account.Bool("writable") && account.Bool("writableKnown");
            content.Children.Add(Ui.Text("Account: " + account.Str("account", "Device") + " · " + (writable ? "Writable" : "Read only or unknown"), 12, dim: true));
            var row = Ui.Stack(8, true); row.Children.Add(Button("Groups", () => Groups(id, raw))); var link = Button("Link contact", () => LinkContact(id, raw)); link.IsEnabled = writable; row.Children.Add(link); content.Children.Add(row);
            foreach (var other in Items(contact["accounts"]).Where(a => a.Str("rawId") != raw))
                content.Children.Add(Command("Separate " + other.Str("account", "source"), "linkContacts", Wire.Object(("contactId", id), ("rawId", raw), ("otherContactId", id), ("otherRawId", other.Str("rawId")), ("together", false)), writable && other.Bool("writable") && other.Bool("writableKnown")));
        }
        content.Children.Add(Button("Export vCard", async () =>
        {
            var result = await Rpc("exportContact", args); var bytes = Convert.FromBase64String(result.Str("vcard"));
            var picker = new FileSavePicker { SuggestedFileName = "Contact" }; picker.FileTypeChoices.Add("vCard", new[] { ".vcf" }); InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var file = await picker.PickSaveFileAsync(); if (file != null) await global::Windows.Storage.FileIO.WriteBytesAsync(file, bytes);
        }));
        var canDelete = Items(contact["accounts"]).Any() && Items(contact["accounts"]).All(a => a.Bool("writable") && a.Bool("writableKnown"));
        var delete = Button("Delete contact", async () => { if (await Confirm("Delete contact?", "This deletes the contact on your phone and may synchronize to its account.")) { await Rpc("deleteContact", args); BuildSection(); } }); delete.IsEnabled = canDelete; content.Children.Add(delete);
    }
    private static async Task SetPhoto(Image image, string encoded)
    {
        if (encoded.Length == 0) return; var bytes = Convert.FromBase64String(encoded); Wire.Require(bytes.Length <= 96 * 1024, "Photo too large");
        using var stream = new InMemoryRandomAccessStream(); using (var writer = new DataWriter(stream)) { writer.WriteBytes(bytes); await writer.StoreAsync(); writer.DetachStream(); }
        stream.Seek(0); var bitmap = new BitmapImage { DecodePixelWidth = 96 }; await bitmap.SetSourceAsync(stream); image.Source = bitmap;
    }
    private async Task ChooseNumber(JsonObject contact, Func<string, Task> action)
    {
        var numbers = Items(contact["fields"]).Where(f => f.Str("mime").Contains("phone")).Select(f => f.Str("value")).Where(n => n.Length > 0).Distinct().ToArray();
        if (numbers.Length == 0 && contact.Str("number").Length > 0) numbers = [contact.Str("number")];
        Wire.Require(numbers.Length > 0, "This contact has no phone number");
        if (numbers.Length == 1) { await action(numbers[0]); return; }
        var generation = Generation; var picker = new ComboBox { ItemsSource = numbers, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var dialog = new ContentDialog { XamlRoot = Layout.XamlRoot, Title = "Choose a number", Content = picker, PrimaryButtonText = "Continue", CloseButtonText = "Cancel" };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && generation == Generation) await action((string)picker.SelectedItem);
    }
    private static readonly (string Label, string Mime)[] FieldTypes = [
        ("Phone", "vnd.android.cursor.item/phone_v2"), ("Email", "vnd.android.cursor.item/email_v2"),
        ("Address", "vnd.android.cursor.item/postal-address_v2"), ("Organization / job", "vnd.android.cursor.item/organization"),
        ("Birthday", "vnd.android.cursor.item/contact_event"), ("Notes", "vnd.android.cursor.item/note"), ("Website", "vnd.android.cursor.item/website")];
    private static string FieldName(string mime) => FieldTypes.FirstOrDefault(f => f.Mime == mime).Label ?? mime;
    private async Task EditContact(string? id, string number = "")
    {
        JsonObject draft;
        try { draft = id == null ? Wire.Object(("fields", new JsonArray())) : await Rpc("getContactDraft", Wire.Object(("contactId", id))) as JsonObject ?? new(); }
        catch (IOException e) { Inform(e.Message + " Use Edit on phone for synchronized accounts."); return; }
        listVersion++; content.Children.Clear(); content.Children.Add(Ui.Button("Cancel", BuildSection)); content.Children.Add(Ui.Text(id == null ? "New device contact" : "Edit device contact", 24, true));
        var names = new Dictionary<string, TextBox>();
        foreach (var key in new[] { "first", "middle", "last", "display" }) { var box = Ui.Entry(key); box.Header = char.ToUpper(key[0]) + key[1..] + " name"; box.Text = draft.Str(key); names[key] = box; content.Children.Add(box); }
        var fields = Ui.Stack(8); content.Children.Add(fields); var rows = new List<(JsonObject Original, TextBox Value, TextBox Label, TextBox Extra, StackPanel Row)>();
        void AddField(JsonObject original)
        {
            var row = Ui.Stack(6); var value = Ui.Entry("Value"); value.Header = FieldName(original.Str("mime")); value.Text = original.Str("value");
            var label = Ui.Entry("Label"); label.Text = original.Str("label"); var extra = Ui.Entry("Additional value / job title"); extra.Text = original.Str("extra");
            row.Children.Add(value); row.Children.Add(label); row.Children.Add(extra); row.Children.Add(Ui.Button("Remove field", () => { fields.Children.Remove(row); rows.RemoveAll(r => r.Row == row); }));
            fields.Children.Add(Ui.Card(row, 12)); rows.Add((original, value, label, extra, row));
        }
        foreach (var field in Items(draft["fields"])) AddField((JsonObject)field.DeepClone());
        if (number.Length > 0) AddField(Wire.Object(("mime", FieldTypes[0].Mime), ("value", number), ("type", 2)));
        var kind = new ComboBox { ItemsSource = FieldTypes.Select(f => f.Label).ToArray(), SelectedIndex = 0 };
        content.Children.Add(kind); content.Children.Add(Ui.Button("Add field", () => AddField(Wire.Object(("mime", FieldTypes[kind.SelectedIndex].Mime), ("type", kind.SelectedIndex == 4 ? 3 : 2)))));
        string photoMode = "keep", photoData = "";
        content.Children.Add(Button("Choose photo", async () =>
        {
            var picker = new FileOpenPicker(); picker.FileTypeFilter.Add(".jpg"); picker.FileTypeFilter.Add(".png"); InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var file = await picker.PickSingleFileAsync(); if (file == null) return;
            using var input = await file.OpenReadAsync(); var decoder = await global::Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(input);
            using var output = new InMemoryRandomAccessStream(); var encoder = await global::Windows.Graphics.Imaging.BitmapEncoder.CreateForTranscodingAsync(output, decoder);
            var ratio = Math.Min(1d, 320d / Math.Max(decoder.PixelWidth, decoder.PixelHeight)); encoder.BitmapTransform.ScaledWidth = Math.Max(1u, (uint)(decoder.PixelWidth * ratio)); encoder.BitmapTransform.ScaledHeight = Math.Max(1u, (uint)(decoder.PixelHeight * ratio));
            await encoder.FlushAsync(); Wire.Require(output.Size <= 96 * 1024, "Choose a smaller photo (maximum 96 KiB after resizing)");
            var bytes = new byte[(int)output.Size]; output.Seek(0); using var reader = new DataReader(output); await reader.LoadAsync((uint)bytes.Length); reader.ReadBytes(bytes); photoData = Convert.ToBase64String(bytes); photoMode = "replace"; Inform("Photo selected");
        }));
        content.Children.Add(Ui.Button("Remove photo", () => { photoMode = "remove"; photoData = ""; Inform("Photo will be removed when saved"); }));
        content.Children.Add(Button("Save contact", async () =>
        {
            var data = new JsonObject(); foreach (var (key, box) in names) data[key] = box.Text;
            data["fields"] = new JsonArray(rows.Select(r => { var f = (JsonObject)r.Original.DeepClone(); f["value"] = r.Value.Text; f["label"] = r.Label.Text; f["extra"] = r.Extra.Text; return (JsonNode)f; }).ToArray());
            if (id != null) data["contactId"] = id; data["photoMode"] = photoMode; if (photoMode == "replace") data["photo"] = photoData;
            var result = await Rpc("saveContact", data); await OpenContact(result.Str("contactId"));
        }, true));
        content.Children.Add(Command("Use account editor on phone", "editContactOnPhone", id == null ? Wire.Object(("number", number)) : Wire.Object(("contactId", id))));
    }
    private async Task Groups(string id, string raw)
    {
        var data = await Rpc("getContactGroups", Wire.Object(("contactId", id), ("rawId", raw)));
        content.Children.Clear(); content.Children.Add(Button("Back", () => OpenContact(id))); content.Children.Add(Ui.Text("Contact groups", 24, true));
        foreach (var group in Items(data))
        {
            var toggle = new ToggleSwitch { Header = group.Str("title"), IsOn = group.Bool("member"), IsEnabled = !group.Bool("readOnly") };
            toggle.Toggled += (_, _) => Run(async () => { await Rpc("setContactGroup", Wire.Object(("contactId", id), ("rawId", raw), ("groupId", group.Str("id")), ("enabled", toggle.IsOn))); }); content.Children.Add(toggle);
        }
        content.Children.Add(Button("Create group", async () => { var form = await Form("New device group", [("title", "Group name", "")]); if (form != null) { form["contactId"] = id; form["rawId"] = raw; await Rpc("createContactGroup", form); await Groups(id, raw); } }));
    }
    private async Task LinkContact(string id, string raw)
    {
        var form = await Form("Find contact to link", [("query", "Name or number", "")]); if (form == null) return;
        var result = await Rpc("searchContacts", form); content.Children.Clear(); content.Children.Add(Button("Back", () => OpenContact(id)));
        foreach (var item in Items(result?["items"]).Where(c => c.Str("id") != id))
            content.Children.Add(Button(item.Str("name"), async () =>
            {
                var otherId = item.Str("id"); var other = await Rpc("getContact", Wire.Object(("contactId", otherId)));
                content.Children.Clear(); content.Children.Add(Button("Back", () => OpenContact(id)));
                foreach (var account in Items(other?["accounts"]).Where(a => a.Bool("writable") && a.Bool("writableKnown")))
                    content.Children.Add(Button("Link " + account.Str("account", "Device"), async () => { await Rpc("linkContacts", Wire.Object(("contactId", id), ("rawId", raw), ("otherContactId", otherId), ("otherRawId", account.Str("rawId")), ("together", true))); await OpenContact(id); }));
            }));
    }
}
