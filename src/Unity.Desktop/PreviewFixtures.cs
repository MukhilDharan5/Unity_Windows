using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Desktop;

/// <summary>Disconnected synthetic fixtures. Never forwards commands to a phone.</summary>
internal static class PreviewData
{
    private static readonly Dictionary<string, (string Body, long Version)> drafts = [];
    private static readonly string[] names = ["Alex Morgan", "Jamie Chen", "Taylor Brooks", "Sam Rivera", "Jordan Lee"];
    private static readonly string[] previews = ["Sounds good! See you there.", "Thanks for sending that over.", "Did you get a chance to look?", "Photo walk this weekend?", "Perfect, thank you!"];
    internal static bool ShowActiveCall;
    internal static JsonObject PhoneState => ShowActiveCall ? ActiveCallState : Wire.Object(("calls", new JsonArray()), ("endpoints", new JsonArray(Wire.Object(("id", "earpiece"), ("name", "Phone earpiece")))));
    internal static JsonObject ActiveCallState => Wire.Object(("calls", new JsonArray(Wire.Object(("id", "preview-call"), ("name", names[0]), ("number", "+1 415 555 0142"), ("state", 4), ("status", "Connected"), ("simLabel", "Personal SIM"), ("connectedAt", DateTimeOffset.Now.AddSeconds(-65).ToUnixTimeMilliseconds()), ("canEnd", true), ("canHold", true), ("canAnswer", false)))),
        ("endpoints", new JsonArray(Wire.Object(("id", "earpiece"), ("name", "Phone earpiece")), Wire.Object(("id", "speaker"), ("name", "Speaker")))), ("currentEndpointId", "earpiece"), ("canAddCall", true));
    public static async Task<JsonNode?> RequestAsync(string feature, string method, JsonObject? args)
    {
        await Task.Yield(); args ??= new();
        JsonObject Person(int i) => Wire.Object(("id", (i + 1).ToString()), ("name", names[i]), ("number", "+1 415 555 01" + (42 + i * 11)), ("address", "+141555501" + (42 + i * 11)), ("starred", i < 2),
            ("preview", previews[i]), ("body", previews[i]), ("timestamp", DateTimeOffset.Now.AddMinutes(-i * 48).ToUnixTimeMilliseconds()), ("unread", i == 1), ("pinned", i == 0), ("type", i == 2 ? 3 : 1));
        JsonArray People() => new(Enumerable.Range(0, names.Length).Select(i => (JsonNode)Person(i)).ToArray());
        switch (method)
        {
            case "getPhoneSettings": return Wire.Object(("theme", "system"), ("dynamic", false), ("showNumbers", true), ("defaultPhone", true), ("speedDials", new JsonObject()), ("permissions", Wire.Object(("contacts", true), ("calls", true))));
            case "getSimAccounts": return new JsonArray(Wire.Object(("id", "personal"), ("label", "Personal SIM"), ("enabled", true)));
            case "listSubscriptions": return new JsonArray(Wire.Object(("id", 1), ("label", "Personal SIM")));
            case "getContacts": case "getFavoriteContacts": case "getRecentCalls": case "searchContacts":
                return Wire.Object(("items", People()), ("nextOffset", null));
            case "listConversations": case "searchMessages": return Wire.Object(("items", People()), ("nextCursor", null));
            case "resolveConversation": return Wire.Object(("id", "1"), ("address", args.Str("address")), ("name", names[0]));
            case "listMessages":
                var text = new[] { "Hey! Are we still meeting for coffee tomorrow?", "Absolutely. How does 10:30 sound?", "Perfect. The place on Oak Street?", "Yes! I'll grab us a table by the window.", "Sounds good! See you there." };
                return Wire.Object(("items", new JsonArray(text.Select((body, i) => (JsonNode)Wire.Object(("id", (i + 1).ToString()), ("body", body), ("type", i % 2 == 0 ? 1 : 2), ("timestamp", DateTimeOffset.Now.AddMinutes(-30 + i * 2).ToUnixTimeMilliseconds()), ("read", true), ("status", i == 3 ? 0 : -1))).ToArray())), ("nextCursor", null));
            case "getDraft":
                var draft = drafts.GetValueOrDefault(args.Str("address")); return Wire.Object(("body", draft.Body ?? ""), ("version", draft.Version));
            case "setDraft":
                var key = args.Str("address"); var current = drafts.GetValueOrDefault(key);
                Wire.Require(current.Version == args.Num("expectedVersion"), "DRAFT_CONFLICT");
                drafts[key] = (args.Str("body"), current.Version + 1); return Wire.Object(("body", args.Str("body")), ("version", current.Version + 1));
            case "markRead": return new JsonObject();
            case "getContact":
                var person = Person(Math.Clamp(int.TryParse(args.Str("contactId"), out var id) ? id - 1 : 0, 0, names.Length - 1));
                person["fields"] = new JsonArray(Wire.Object(("mime", "vnd.android.cursor.item/phone_v2"), ("value", person.Str("number")), ("label", "Mobile")), Wire.Object(("mime", "vnd.android.cursor.item/email_v2"), ("value", "alex@example.com"), ("label", "Email")));
                person["accounts"] = new JsonArray(Wire.Object(("rawId", "1"), ("account", "Device"), ("writable", true), ("writableKnown", true))); return person;
            case "getContactPhoto": case "getCallPhoto": return Wire.Object(("photo", ""));
            case "getContactDraft": return Wire.Object(("first", "Alex"), ("last", "Morgan"), ("display", names[0]), ("fields", new JsonArray(Wire.Object(("mime", "vnd.android.cursor.item/phone_v2"), ("value", "+1 415 555 0142"), ("label", "Mobile")))));
            case "getContactGroups": return new JsonArray(Wire.Object(("id", "friends"), ("title", "Friends"), ("member", true), ("readOnly", false)));
            default: throw new IOException("Preview uses sample data. Connect your phone to use this action.");
        }
    }
}
