using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Unity.Core;

/// <summary>Phone-authoritative API used by the standalone native communication windows.</summary>
public sealed class CommunicationsClient(UnityHost host, string feature)
{
    public static readonly HashSet<string> PhoneMethods = ["getCallState", "getActiveCalls", "getAvailableAudioEndpoints", "getCurrentAudioEndpoint", "getSimAccounts", "getContacts", "searchContacts", "getFavoriteContacts", "getContact", "getRecentCalls", "answerCall", "rejectCall", "endCall", "holdCall", "resumeCall", "mergeCall", "splitCall", "swapCalls", "setMuted", "setAudioEndpoint", "sendDtmf", "stopDtmf", "placeCall", "selectCallAccount", "continuePostDial", "getPhoneSettings", "setPhoneSettings", "getContactDraft", "saveContact", "setContactFavorite", "deleteContact", "linkContacts", "getContactGroups", "setContactGroup", "createContactGroup", "deleteRecentCall", "clearRecentCalls", "getContactPhoto", "getCallPhoto", "exportContact", "editContactOnPhone", "openPhoneSettings", "composeSms"];
    public static readonly HashSet<string> MessageMethods = ["getState", "resolveConversation", "listConversations", "listMessages", "searchMessages", "sendSms", "markRead", "deleteConversation", "setConversation", "getDraft", "setDraft", "listSubscriptions", "searchContacts"];
    public string Feature { get; } = feature is "call_control" or "sms" ? feature : throw new ArgumentException("Invalid communications feature");
    public static bool Ready(DeviceView? device, string feature) => device?.Links.Length > 0 &&
        device.Capabilities.Any(c => c.Str("id") == feature && c.Str("status") == "available") &&
        device.State[feature].Str("source") == (feature == "sms" ? "unity_messages" : "unity_phone") &&
        device.State[feature].Str("integration_state") == "connected" &&
        (feature != "sms" || device.State[feature]?["messages_state"].Bool("available") == true);
    public bool Available(string? device) => device != null && host.Store.Find(device)?.Disabled.Contains(Feature) == false && Ready(host.Devices().FirstOrDefault(d => d.Id == device), Feature);
    public static string SessionStamp(UnityHost host, string device, string feature)
    {
        var state = host.Devices().FirstOrDefault(d => d.Id == device)?.State[feature];
        return string.Join("|", host.Sessions.Where(s => s.DeviceId == device).Select(s => s.Generation).Order()) + ":" +
            state.Str("integration_state") + ":" + state?["messages_state"].Str("epoch");
    }
    public async Task<JsonNode?> RequestAsync(string device, string method, JsonObject? args = null, CancellationToken ct = default)
    {
        Wire.Require((Feature == "sms" ? MessageMethods : PhoneMethods).Contains(method), "Unsupported companion method");
        Wire.Require(Available(device), "Connect your phone in Unity and enable companion access in " + (Feature == "sms" ? "Unity Messages" : "Unity Phone"));
        var session = host.Select(device, Feature);
        // The selected session and companion epoch bind the result. A change to
        // the other transport cannot invalidate an otherwise live request.
        string CompanionEpoch() => host.ViewGeneration(device) + ":" + host.Devices().FirstOrDefault(d => d.Id == device)?.State[Feature]?["messages_state"].Str("epoch");
        var stamp = CompanionEpoch();
        var response = await session.CommandAsync(Feature, Feature == "sms" ? "messages" : "phone", Wire.Object(("method", method), ("args", args ?? new())), ct: ct);
        Wire.Require(session.Connected && session.Allows(Feature) && Available(device) && stamp == CompanionEpoch(), "The phone session changed. Refresh before trying again.");
        Wire.Require(response.Str("method") == method, "Unexpected companion response");
        return response["result"]?.DeepClone();
    }
}

/// <summary>A nonce belongs to one explicit SMS intent, including uncertain retries.</summary>
public sealed class SmsSendIntent
{
    private string? fingerprint, nonce;
    public JsonObject Prepare(string address, string body, long? subscription = null, long? draftVersion = null)
    {
        address = NormalizeAddress(address);
        Wire.Require(!string.IsNullOrWhiteSpace(body) && Encoding.UTF8.GetByteCount(body) <= 4096, "Enter a message of at most 4096 UTF-8 bytes");
        var key = Wire.Object(("address", address), ("body", body), ("subscriptionId", subscription)).ToJsonString();
        if (key != fingerprint) { fingerprint = key; nonce = Wire.Id(); }
        var result = Wire.Object(("address", address), ("body", body), ("nonce", nonce));
        if (subscription.HasValue) result["subscriptionId"] = subscription.Value;
        if (draftVersion.HasValue) result["draftVersion"] = draftVersion.Value;
        return result;
    }
    public void Clear() { fingerprint = nonce = null; }
    public static string NormalizeAddress(string value)
    {
        Wire.Require(value.Length is > 0 and <= 64 && Regex.IsMatch(value, @"\A[0-9+ ().-]+\z"), "Enter a phone number");
        value = Regex.Replace(value, "[^0-9+]", "");
        Wire.Require(Regex.IsMatch(value, @"\A\+?[0-9]+\z"), "Enter a valid phone number"); return value;
    }
    public static string Status(JsonNode item) => item.Num("type", 1) switch
    {
        1 => "", 5 => "Not sent", 4 or 6 => "Sending…", _ => item.Num("status", -1) switch { 0 => "Delivered", >= 64 => "Delivery failed", _ => "Sent" }
    };
}
