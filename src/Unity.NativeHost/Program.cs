using System.Text.Json.Nodes;
using Unity.Core;
using Unity.Platform;

// Private inherited stdio, owned by Rust. No discoverable UI pipe or socket,
// and no automatic grant to the separate, opt-in local automation API.
var root = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnityWindows");
Directory.CreateDirectory(root);
try
{
    var store = new IdentityStore(root);
    await using var host = new UnityHost(store);
    await using var services = new DesktopServices(host);
    await using var collection = new LocalTelemetryCollection(root);
    await collection.InitializeAsync();
    var input = Console.OpenStandardInput(); var output = Console.OpenStandardOutput();
    var sms = new CommunicationsClient(host, "sms"); var phone = new CommunicationsClient(host, "call_control");
    var smsIntent = new SmsSendIntent();
    // Incoming phone requests always retain the normal confirmation policy.
    // Explicit local screen starts use a one-use approval below.
    services.ConfirmShare = (_, _) => Task.FromResult(false);
    var logGate = new object();
    void Diagnostic(string message)
    {
        lock (logGate)
        {
            try
            {
                var path = Path.Combine(root, "unity.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Move(path, path + ".previous", true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}\n");
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
    host.Log += Diagnostic;
    var startupError = "";
    var noListen = args.Contains("--no-listen");
    try { if (!noListen) { var bluetooth = services.StartBluetoothAsync(); host.Start(); services.Firefox.Start(); await bluetooth; } }
    catch (Exception e) { startupError = e.Message; Diagnostic("Startup: " + e.Message); }
    Diagnostic(noListen ? "Native host started without listeners (test mode)" : host.Status + " · " + services.Bluetooth.Status);
    await using var localApi = new LocalApi(host) { Execute = Run };
    if (!noListen) localApi.Start();
    while (true)
    {
        JsonObject request;
        try { request = await Wire.ReadAsync(input); } catch (EndOfStreamException) { break; }
        JsonObject response;
        try
        {
            response = Wire.Object(("ok", true), ("data", await Dispatch(request)));
            Wire.Text(response.ToJsonString(), Wire.MaxFrame);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { response = Wire.Object(("ok", false), ("error", e.Message)); }
        await Wire.WriteAsync(output, response);
    }

    async Task<JsonObject> Run(string id, string feature, string action, JsonObject data)
    {
        if (feature is "screen" or "audio")
        {
            if (action == "stop") return await services.StopAsync(id, feature);
            Wire.Require(action == "start", "Unsupported stream action");
            if (feature == "audio")
            {
                var transport = data.Str("transport");
                return await services.StartAudioAsync(id, data.Str("source", "desktop"), transport: transport.Length == 0 ? null : transport);
            }
            return await services.StartAsync(host.Select(id, feature), feature, data.Str("source", "desktop"), data.Bool("control", true));
        }
        var session = host.Select(id, feature);
        if (feature == "scrcpy")
        {
            if (action == "stop") { services.StopScrcpy(id, data.Str("session_id")); return Wire.Object(("state", "stopped")); }
            return await services.StartScrcpyAsync(session, new Unity.Platform.ScrcpySession.ScrcpyOptions(
                Control: data.Bool("control", true),
                App: data.Str("app"),
                Title: data.Str("title"),
                Desktop: data.Bool("desktop"),
                DesktopMode: data.Str("desktop_mode"),
                Resizable: data.Bool("resizable"),
                ScreenOff: data.Bool("screen_off")));
        }
        if (feature == "unlock")
        {
            var credential = store.ReadUnlock(id);
            return await session.CommandAsync(feature, action, credential == null ? new() : Wire.Object(("credential", credential)));
        }
        var result = await session.CommandAsync(feature, action, data);
        if (feature == "photos" && action == "preview" && result["preview"] is JsonObject preview) _ = Wire.Preview(preview);
        return result;
    }
    async Task<JsonNode?> Dispatch(JsonObject req)
    {
        var id = req.Str("device"); var data = req["data"] as JsonObject ?? new();
        if (req.Str("method") is "run" or "rpc" or "sms" or "send" or "original" or "share")
        {
            var generation = string.Join("|", host.Sessions.Where(s => s.DeviceId == id).Select(s => s.Generation).Order());
            Wire.Require(generation.Length > 0 && req.Str("__generation") == generation, "The phone connection changed. Refresh before retrying this action.");
        }
        switch (req.Str("method"))
        {
            case "snapshot":
                var devices = new JsonArray();
                foreach (var d in host.Devices())
                {
                    var state = d.State.DeepClone().AsObject();
                    foreach (var feature in new[] { "media", "desktop_media" })
                        foreach (var player in (state[feature]?["players"] as JsonArray ?? new()).OfType<JsonObject>()) { player.Remove("artwork"); player.Remove("inline_artwork"); }
                    var generation = string.Join("|", host.Sessions.Where(s => s.DeviceId == d.Id).Select(s => s.Generation).Order());
                    devices.Add(Wire.Object(("id", d.Id), ("name", d.Name), ("links", d.Links), ("generation", generation), ("view_generation", host.ViewGeneration(d.Id)), ("capabilities", d.Capabilities), ("state", state), ("disabled", store.Find(d.Id)?.Disabled), ("unattended", services.UnattendedAllowed(d.Id))));
                }
                return Wire.Object(("devices", devices), ("status", host.Status), ("error", startupError.Length > 0 ? startupError : host.LastConnectionProblem), ("fingerprint", store.Fingerprint), ("port", host.Port), ("addresses", UnityHost.LocalAddresses()), ("tls", TlsTransport.Backend), ("pairing", host.PairingOpen),
                    ("pending", new JsonArray(host.PendingPairs.Select(p => (JsonNode)Wire.Object(("id", p.Id), ("name", p.Name), ("seconds", Math.Max(0, (int)(p.Expires - DateTimeOffset.UtcNow).TotalSeconds)))).ToArray())),
                    ("bluetooth", services.Bluetooth.Status), ("bluetooth_audio", services.BluetoothAudio.Status), ("firefox", services.Firefox.Status()), ("collection", collection.Enabled), ("collection_status", collection.Status), ("telemetry", collection.Latest), ("automation", localApi.Enabled), ("automation_control", localApi.AllowControl), ("displays", DisplayTargets.All().Select(d => d.Name).ToArray()));
            case "pair": host.OpenPairing(); return new JsonObject();
            case "approve": host.Approve(id, data.Bool("approved")); return new JsonObject();
            case "disconnect": host.Disconnect(id); return new JsonObject();
            case "unpair": host.Unpair(id); return new JsonObject();
            case "policy": await host.SetEnabledAsync(id, req.Str("feature"), data.Bool("enabled")); return new JsonObject();
            case "send": return await TransferReceiver.SendAsync(host.Select(id, "files"), req.Str("path"));
            case "original": return Wire.Object(("path", await host.Select(id, "photos").DownloadOriginalAsync("photos", data.Str("id"))));
            case "rpc": return await (req.Str("feature") == "sms" ? sms : phone).RequestAsync(id, req.Str("action"), data);
            case "sms":
                var prepared = smsIntent.Prepare(data.Str("address"), data.Str("body"), data["subscriptionId"]?.GetValue<long>(), data["draftVersion"]?.GetValue<long>());
                var sent = await sms.RequestAsync(id, "sendSms", prepared);
                // Preserve the submission nonce when Android could not confirm
                // acceptance. A deliberate retry must remain idempotent.
                if (sent.Str("state") is not ("submission_unknown" or "failed")) smsIntent.Clear();
                return sent;
            case "run": return await Run(id, req.Str("feature"), req.Str("action"), data);
            case "desktop_media": return await services.Media.ControlAsync(req.Str("action"), data);
            case "desktop_volume": return services.Media.Volume(req.Str("action"), data);
            case "share":
                Wire.Require(data.Bool("approved") && data.Str("source") == "desktop", "Approve the Windows screen share locally");
                var session = host.Select(id, "screen"); services.SharedDisplayName = data.Str("display");
                return await services.StartAsync(session, "screen", "desktop", data.Bool("control", true), blankDisplay: data.Bool("blank_display"), locallyApproved: true);
            case "setting":
                switch (req.Str("feature"))
                {
                    case "firefox": services.Firefox.SetEnabled(data.Bool("enabled")); break;
                    case "collection": await collection.SetEnabledAsync(data.Bool("enabled")); break;
                    case "automation": localApi.SetAccess(data.Bool("enabled"), data.Bool("control")); break;
                    case "unattended": services.SetUnattendedAllowed(id, data.Bool("enabled")); break;
                    case "bluetooth_reconnect": services.BluetoothAudio.KeepConnected = data.Bool("enabled"); break;
                    case "unlock": if (data.Str("credential").Length == 0) store.ForgetUnlock(id); else store.SaveUnlock(id, data.Str("credential")); break;
                    default: throw new InvalidDataException("Unknown setting");
                }
                return new JsonObject();
            case "firefox_restore": services.Firefox.Restore(data.Str("profile"), data.Str("context")); return new JsonObject();
            case "bluetooth_restart": await services.Bluetooth.RestartAsync(); return new JsonObject();
            case "bluetooth_phones": return new JsonArray((await BluetoothProfiles.PairedAsync()).Select(d => (JsonNode)Wire.Object(("id", d.Id), ("name", d.Name))).ToArray());
            case "bluetooth_audio": if (data.Bool("disconnect")) services.BluetoothAudio.Disconnect(); else await services.BluetoothAudio.ConnectPhoneAsync(data.Str("id")); return new JsonObject();
            default: throw new InvalidDataException("Unknown native request");
        }
    }
}
catch (Exception e) { Console.Error.WriteLine(e.Message); Environment.ExitCode = 1; }
