using System.Text;
using System.Text.Json.Nodes;
using Unity.Core;

internal static partial class Program
{
    private static async Task CommunicationsAsync(string root)
    {
        var intent = new SmsSendIntent(); var first = intent.Prepare("+1 (555) 010-0200", "Hello 🌍", 2, 4);
        Check(first.Str("address") == "+15550100200" && Wire.IsHex(first.Str("nonce"), 32), "SMS recipient normalization and random submission nonce");
        Check(intent.Prepare("+15550100200", "Hello 🌍", 2, 5).Str("nonce") == first.Str("nonce"), "uncertain explicit SMS retry keeps nonce across draft versions");
        Check(intent.Prepare("+15550100200", "Hello 🌍", 3).Str("nonce") != first.Str("nonce"), "changing SIM creates a separate explicit submission intent");
        await Reject(() => Task.Run(() => intent.Prepare("123", new string('é', 2049))), "SMS limit measures UTF-8 bytes");
        foreach (var address in new[] { "", "12+34", "+", "12;34", "abc", "١٢٣" })
            await Reject(() => Task.Run(() => SmsSendIntent.NormalizeAddress(address)), "SMS rejects invalid recipient " + address);
        Check(SmsSendIntent.Status(Wire.Object(("type", 2), ("status", 0))) == "Delivered" && SmsSendIntent.Status(Wire.Object(("type", 6))) == "Sending…", "carrier delivery and queued states remain distinct");
        Check(SmsSendIntent.Status(Wire.Object(("type", 5), ("status", 0))) == "Not sent", "carrier failure is never presented as delivered");
        await using var host = new UnityHost(new IdentityStore(Path.Combine(root, "communications"))); host.Start(0);
        var id = Wire.Id(); var secret = Wire.Secret(); host.Store.Trust(new(id, "Communications fixture", secret, []));
        using var peer = await Peer.Login(host.Port, host.Store.Fingerprint, id, secret); await Until(() => host.Sessions.Length == 1);
        var phone = new CommunicationsClient(host, "call_control"); var sms = new CommunicationsClient(host, "sms");
        await Reject(() => sms.RequestAsync(id, "getState"), "Messages requires the dedicated Android source and consent");
        JsonObject Sms(string epoch, bool available = true) => Wire.Object(("source", "unity_messages"), ("integration_state", available ? "connected" : "unavailable"), ("messages_state", Wire.Object(("epoch", epoch), ("available", available))));
        Task Event(string feature, JsonObject data) => peer.Send(Wire.Object(("type", "event"), ("feature", feature), ("data", data)));
        await Event("sms", Sms("epoch-a"));
        await Event("call_control", Wire.Object(("source", "unity_phone"), ("integration_state", "connected"), ("calls", new JsonArray()), ("phone_state", Wire.Object(("calls", new JsonArray()), ("endpoints", new JsonArray())))));
        await Until(() => phone.Available(id) && sms.Available(id));
        foreach (var (client, method, action) in new[] { (phone, "getContact", "phone"), (sms, "listMessages", "messages"), (phone, "mergeCall", "phone"), (sms, "sendSms", "messages") })
        {
            var data = Wire.Object(("unicode", "தமிழ் 🌍")); var pending = client.RequestAsync(id, method, data);
            var request = await peer.ReadCommand();
            Check(request.Str("feature") == client.Feature && request.Str("action") == action && request.Data().Str("method") == method && request.Data()["args"].Str("unicode") == "தமிழ் 🌍", "dedicated " + method + " uses the existing authenticated Unity transport");
            await peer.Result(request.Str("id"), Wire.Object(("method", method), ("result", Wire.Object(("preserved", true), ("unknownField", "retained")))));
            Check((await pending).Str("unknownField") == "retained", "dedicated " + method + " preserves the complete app result");
        }
        // Every method in both native clients is a protocol-supported method; unknown controls fail closed.
        foreach (var method in new[] { "getContactPhoto", "exportContact" })
        {
            var large = phone.RequestAsync(id, method, Wire.Object(("contactId", "1"))); var request = await peer.ReadCommand();
            var bytes = new byte[method == "exportContact" ? 150 * 1024 : 96 * 1024]; var encoded = Convert.ToBase64String(bytes);
            await peer.Result(request.Str("id"), Wire.Object(("method", method), ("result", Wire.Object(("data", encoded)))));
            Check((await large).Str("data").Length == encoded.Length, "Phone " + method + " preserves the complete bounded Binder payload beyond 64 KiB");
        }
        await Reject(() => phone.RequestAsync(id, "sendSms"), "Phone cannot accidentally submit SMS");
        await Reject(() => sms.RequestAsync(id, "endCall"), "Messages cannot bypass Phone's call interface");
        var wrong = sms.RequestAsync(id, "getState"); var command = await peer.ReadCommand();
        await peer.Result(command.Str("id"), Wire.Object(("method", "listMessages"), ("result", new JsonObject())));
        await Reject(async () => await wrong, "mismatched companion method response rejected");
        var stale = sms.RequestAsync(id, "listMessages"); command = await peer.ReadCommand();
        await Event("sms", Sms("epoch-b")); await Until(() => host.Devices()[0].State["sms"]?["messages_state"].Str("epoch") == "epoch-b");
        await peer.Result(command.Str("id"), Wire.Object(("method", "listMessages"), ("result", Wire.Object(("items", new JsonArray())))));
        await Reject(async () => await stale, "late message history from a replaced Android process is discarded");
        await host.SetEnabledAsync(id, "sms", false);
        Check(!sms.Available(id) && !host.Devices()[0].State.ContainsKey("sms"), "revoking Messages clears the bridge snapshot immediately");
        await Reject(() => sms.RequestAsync(id, "sendSms", first), "revoked Messages cannot submit even with a valid nonce");
        var excessive = phone.RequestAsync(id, "getContactPhoto", Wire.Object(("contactId", "1"))); command = await peer.ReadCommand();
        await peer.Result(command.Str("id"), Wire.Object(("method", "getContactPhoto"), ("result", Wire.Object(("data", new string('x', 270 * 1024))))));
        await Reject(async () => await excessive, "Phone reply budget rejects oversized data even for an outstanding photo request");
        peer.Dispose(); await Until(() => host.Sessions.Length == 0 && host.Devices()[0].State.Count == 0);
        Check(!phone.Available(id) && host.Devices()[0].State.Count == 0, "disconnect clears private communication state and controls");

        var received = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var launch = new CompanionActivation(Path.Combine(root, "launch"), value => received.TrySetResult(value)); launch.Start();
        await CompanionActivation.SendAsync(Path.Combine(root, "launch"), Wire.Object(("app", "messages"), ("device", id), ("recipient", "+15550100")));
        Check((await received.Task).Str("recipient") == "+15550100", "dedicated launcher opens the correct device and recipient through same-user launch IPC");
        await Reject(() => CompanionActivation.SendAsync(Path.Combine(root, "launch"), Wire.Object(("app", "sendSms"))), "launch endpoint has no remote control or SMS method");
        Check(Encoding.UTF8.GetByteCount(first.Str("body")) > first.Str("body").Length, "Unicode fixture exercises byte-aware SMS limits");
    }
}
