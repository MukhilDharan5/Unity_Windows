using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Unity.Core;

internal static partial class Program
{
    private static async Task ConnectionLifecycleAsync(string root)
    {
        var withoutCover = Wire.Object(("origin", "desktop"), ("players", new JsonArray(
            Wire.Object(("session", Wire.Id()), ("artwork_id", null)),
            Wire.Object(("session", Wire.Id()), ("artwork_id", "")))));
        var small = MediaArtwork.Snapshot(withoutCover);
        Check(small["players"]!.AsArray().OfType<JsonObject>().All(p => !p.ContainsKey("artwork_id")),
            "desktop players without covers omit artwork_id as required by the Android receiver");
        Check(withoutCover["players"]![0]!.AsObject().ContainsKey("artwork_id"), "wire metadata normalization does not mutate local player state");
        var hash = new string('a', 64);
        var crowded = new JsonArray(Enumerable.Range(0, 16).Select(_ => (JsonNode)Wire.Object(
            ("session", Wire.Id()), ("artwork_id", hash), ("title", new string('x', 512)),
            ("inline_artwork", Wire.Object(("data", new string('a', 6000)))))).ToArray());
        var bounded = MediaArtwork.Snapshot(Wire.Object(("origin", "desktop"), ("players", crowded)));
        Check(System.Text.Encoding.UTF8.GetByteCount(bounded.ToJsonString()) <= 60 * 1024 && bounded["players"]!.AsArray().Count == 16,
            "desktop metadata removes excess inline covers to fit Android's 64000-byte receiver budget");
        Check(bounded["players"]!.AsArray().All(p => p.Str("artwork_id") == hash), "bounded metadata preserves valid full-cover identities");
        await using var host = new UnityHost(new IdentityStore(Path.Combine(root, "connection-lifecycle")));
        Check(host.NetworkInfo()["lan_endpoints"]!.AsArray().Count == 0, "Bluetooth-only startup does not advertise port zero to Android");
        host.Start(0);
        var originalPort = host.Port;
        host.Start(originalPort);
        host.Start(0);
        Check(host.Port == originalPort, "repeated host startup preserves the original listening socket and port");
        var id = Wire.Id(); var secret = Wire.Secret();
        host.Store.Trust(new(id, "Connection fixture", secret, ["clipboard", "media_artwork"]));
        var phoneCapabilities = (JsonArray)Caps.DeepClone();
        foreach (var feature in new[] { "pairing", "reconnect", "connectivity", "desktop_media", "android_extension_0", "android_extension_1", "android_extension_2" })
            phoneCapabilities.Add(Wire.Object(("id", feature), ("status", "available")));
        Check(phoneCapabilities.Count > 32, "fixture exceeds the former Android capability limit");
        var oversizedCapabilities = new JsonArray(Enumerable.Range(0, Wire.MaxPhoneCapabilities + 1)
            .Select(i => (JsonNode)Wire.Object(("id", $"feature_{i}"), ("status", "available"))).ToArray());
        await Reject(() => Task.Run(() => Wire.Capabilities(oversizedCapabilities)), "phone capability lists still have a hard limit");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        host.DesktopCapabilities = _ =>
        {
            entered.TrySetResult();
            if (!release.Wait(5000)) throw new TimeoutException("Initialization fixture timed out");
            return new JsonArray();
        };
        var login = Peer.Login(host.Port, host.Store.Fingerprint, id, secret, phoneCapabilities);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(host.Sessions.Length == 0, "background publishers cannot see a session before ready and capabilities are sent");
        }
        finally { release.Set(); }
        using var lan = await login;
        await Until(() => host.Sessions.Length == 1);
        var endpoints = await lan.Read();
        Check(endpoints.Str("feature") == "connectivity" && endpoints.Data()["lan_endpoints"]!.AsArray().All(e => e.Num("port") == originalPort),
            "LAN hello advertises valid endpoints for Android");
        host.DesktopCapabilities = _ => new JsonArray();
        var generation = host.ViewGeneration(id);
        Check(Wire.IsHex(generation, 32), "authenticated device has a separate UI lifetime");
        await lan.Send(Wire.Object(("type", "event"), ("feature", "battery"), ("data", Wire.Object(("level", 81), ("charging", false)))));
        await Until(() => host.Devices()[0].State["battery"]?.Num("level") == 81);
        await lan.Send(Wire.Object(("type", "event"), ("feature", "sms"), ("data", Wire.Object(
            ("source", "unity_messages"), ("integration_state", "connected"),
            ("messages_state", Wire.Object(("available", true), ("epoch", "stable-process")))))));
        var messages = new CommunicationsClient(host, "sms");
        await Until(() => messages.Available(id));
        var history = messages.RequestAsync(id, "listMessages");
        var historyCommand = await lan.ReadCommand();

        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var accept = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            await host.AcceptStreamAsync(socket.GetStream(), "bluetooth", "hello");
        });
        try
        {
            using var bluetooth = await Peer.Login(((IPEndPoint)listener.LocalEndpoint).Port, host.Store.Fingerprint, id, secret, phoneCapabilities);
            await Until(() => host.Sessions.Length == 2);
            var bluetoothEndpoints = await bluetooth.Read();
            Check(bluetoothEndpoints.Str("feature") == "connectivity" && bluetoothEndpoints.Data().ToJsonString() == endpoints.Data().ToJsonString(),
                "Bluetooth hello receives the same LAN endpoints for Android recovery");
            var updatedCapabilities = (JsonArray)phoneCapabilities.DeepClone();
            updatedCapabilities.Add(Wire.Object(("id", "android_extension_3"), ("status", "unsupported")));
            foreach (var peer in new[] { lan, bluetooth })
            {
                await peer.Send(Wire.Object(("type", "capabilities"), ("capabilities", updatedCapabilities)));
                await peer.Send(Wire.Object(("type", "event"), ("feature", "android_extension_1"), ("data", new JsonObject())));
                await peer.Send(Wire.Object(("type", "event"), ("feature", "clipboard"), ("data", Wire.Object(("text", "Disabled")))));
                await peer.Send(Wire.Object(("type", "event"), ("feature", "media"), ("data", Wire.Object(("kind", "artwork")))));
                await peer.Send(Wire.Object(("type", "ping")));
                Check((await peer.Read()).Str("type") == "pong", "expanded capabilities and unavailable events keep the transport alive");
            }
            Check(host.Sessions.All(s => s.Capabilities.Count == updatedCapabilities.Count), "both links retain the refreshed phone capabilities");
            Check(new[] { "android_extension_1", "clipboard", "media" }.All(feature => !host.Devices()[0].State.ContainsKey(feature)),
                "events for unsupported or disabled features are never applied");
            Check(host.ViewGeneration(id) == generation, "adding Bluetooth preserves the LAN view and cached state");
            bluetooth.Dispose(); await accept;
            Check(host.Sessions.Length == 1 && host.ViewGeneration(id) == generation && host.Devices()[0].State["battery"]?.Num("level") == 81,
                "losing Bluetooth preserves the authenticated LAN session and UI lifetime");
            await lan.Result(historyCommand.Str("id"), Wire.Object(("method", "listMessages"), ("result", Wire.Object(("items", new JsonArray())))));
            Check((await history)?["items"] is JsonArray, "a LAN companion request survives changes to the secondary Bluetooth transport");
        }
        finally { listener.Stop(); }

        var original = host.Sessions.Single();
        var pending = original.CommandAsync("find", "ring");
        await lan.ReadCommand();
        using var replacement = await Peer.Login(host.Port, host.Store.Fingerprint, id, secret);
        await Until(() => host.Sessions.Length == 1 && host.Sessions[0] != original);
        await Reject(async () => await pending, "transport replacement fails original work rather than replaying it");
        Check(host.ViewGeneration(id) == generation && host.Devices()[0].State["battery"]?.Num("level") == 81,
            "atomic same-transport replacement preserves the connected device view");
        await replacement.Send(Wire.Object(("type", "ping")));
        Check((await replacement.Read()).Str("type") == "pong", "replacement session survives old-session cleanup");
        Check(host.LastConnectionProblem.Length == 0, "superseded transport does not overwrite healthy connection status");
        replacement.Dispose(); await Until(() => host.Sessions.Length == 0 && host.Devices()[0].State.Count == 0);
        Check(host.ViewGeneration(id).Length == 0, "final transport loss clears the UI lifetime and private state");
        using var reconnected = await Peer.Login(host.Port, host.Store.Fingerprint, id, secret);
        await Until(() => host.Sessions.Length == 1);
        Check(host.ViewGeneration(id) != generation, "reconnecting after a full disconnect creates a fresh device view");
    }
}
