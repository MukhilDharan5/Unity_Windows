using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Unity.Core;

/// <summary>Opt-in, same-user automation and AppBus endpoint. Pair approval stays in the UI.</summary>
public sealed class LocalApi : IAsyncDisposable
{
    private readonly UnityHost host;
    private readonly CancellationTokenSource life = new();
    private readonly HashSet<Task> clients = [];
    private readonly object gate = new();
    private Task? server;
    private volatile bool enabled, control, apps;

    public Func<string, string, string, JsonObject, Task<JsonObject>> Execute { get; set; } = (_, _, _, _) => throw new NotSupportedException();
    public Func<string, string, JsonObject, Task<JsonObject>>? SystemExecute { get; set; }
    public AppBus Bus { get; } = new();
    public PhoneAuthService Auth { get; }
    public UnityKeysBridge UnityKeys { get; }
    public bool Enabled => enabled;
    public bool AllowControl => control;
    public bool AllowApps => apps;

    public static string PipeName(string root) => "UnityWindows.Api." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..24];

    public LocalApi(UnityHost host)
    {
        this.host = host;
        Auth = new PhoneAuthService(host);
        UnityKeys = new UnityKeysBridge(host, Auth);
        try
        {
            var saved = JsonNode.Parse(File.ReadAllText(Path.Combine(host.Store.Root, "local-api.json")))!;
            if (saved.Num("version") == 1)
            {
                enabled = saved.Bool("enabled");
                control = saved.Bool("control");
                apps = saved.Bool("apps");
            }
        }
        catch { /* Missing or invalid consent keeps automation off. */ }
    }

    public void SetAccess(bool enabled, bool allowControl, bool? allowApps = null)
    {
        this.enabled = enabled;
        control = enabled && allowControl;
        apps = enabled && (allowApps ?? apps);
        var path = Path.Combine(host.Store.Root, "local-api.json");
        File.WriteAllText(path + ".tmp", Wire.Object(("version", 1), ("enabled", this.enabled), ("control", control), ("apps", apps)).ToJsonString());
        File.Move(path + ".tmp", path, true);
    }

    public void Start() { server ??= Task.Run(ServeAsync); }

    private async Task ServeAsync()
    {
        while (!life.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new(PipeName(host.Store.Root), PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(life.Token);
                lock (gate)
                {
                    clients.RemoveWhere(t => t.IsCompleted);
                    if (clients.Count >= 4) { pipe.Dispose(); continue; }
                    var accepted = pipe; clients.Add(Task.Run(() => HandleAsync(accepted))); pipe = null;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (IOException) { try { await Task.Delay(100, life.Token); } catch (OperationCanceledException) { break; } }
            finally { pipe?.Dispose(); }
        }
    }

    private async Task HandleAsync(NamedPipeServerStream pipe)
    {
        using (pipe)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(life.Token))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(120));
            try
            {
                var request = await Wire.ReadAsync(pipe, timeout.Token); JsonObject response;
                try { response = Wire.Object(("version", 1), ("ok", true), ("data", await DispatchAsync(request, timeout.Token))); }
                catch (Exception e) { response = Wire.Object(("version", 1), ("ok", false), ("error", e.Message[..Math.Min(512, e.Message.Length)])); }
                await Wire.WriteAsync(pipe, response, timeout.Token);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { /* A disconnected local client cannot stop the host. */ }
        }
    }

    private async Task<JsonObject> DispatchAsync(JsonObject request, CancellationToken ct)
    {
        Wire.Require(enabled && request.Num("version") == 1, "Enable local automation in Unity Settings first");
        var method = request.Str("method");
        if (method == "status")
        {
            return Wire.Object(
                ("status", host.Status),
                ("fingerprint", host.Store.Fingerprint),
                ("port", host.Port),
                ("tls", "TLSv1.3"),
                ("backend", TlsTransport.Backend),
                ("pairing", host.PairingOpen),
                ("addresses", new JsonArray(UnityHost.LocalAddresses().Select(a => (JsonNode)JsonValue.Create(a)!).ToArray())),
                ("allow_control", control),
                ("allow_apps", apps));
        }
        if (method == "unity_keys_status")
        {
            var reachable = await UnityKeys.PingAsync(ct);
            return Wire.Object(
                ("installed", UnityKeysBridge.IsUnityKeysInstalled()),
                ("service_running", reachable),
                ("bridge_running", UnityKeys.IsRunning),
                ("status", UnityKeys.LastStatus));
        }
        if (method == "devices")
        {
            return Wire.Object(("devices", new JsonArray(host.Devices().Select(d => (JsonNode)Wire.Object(
                ("id", d.Id),
                ("name", d.Name),
                ("links", new JsonArray(d.Links.Select(x => (JsonNode)JsonValue.Create(x)!).ToArray())),
                ("capabilities", d.Capabilities),
                ("bluetooth_control", host.Store.BluetoothControlEnabled(d.Id)),
                ("auth_enrolled", Auth.GetEnrollment(d.Id) != null))).ToArray())));
        }
        if (method is "app_register" or "app_unregister" or "app_list" or "app_send_info" or "app_call" or "app_receive" or "app_reply")
        {
            Wire.Require(apps, "Enable local AppBus integration in Unity Settings first");
            return method switch
            {
                "app_register" => Bus.Register(request.Str("app_id"), request.Str("name")),
                "app_unregister" => Bus.Unregister(request.Str("app_id")),
                "app_list" => Bus.List(),
                "app_send_info" => Bus.SendInfo(request.Str("from"), request.Str("to"), request["payload"] as JsonObject ?? new()),
                "app_call" => await Bus.CallAsync(request.Str("from"), request.Str("to"), request.Str("action"), request["payload"] as JsonObject, ct),
                "app_receive" => Bus.Receive(request.Str("app_id"), (int)request.Num("limit", AppBus.MaxInboxPerApp)),
                "app_reply" => Bus.Reply(request.Str("call_id"), request.Bool("ok", true), request["payload"] as JsonObject, request.Str("error")),
                _ => throw new InvalidDataException("Unsupported AppBus method")
            };
        }

        if (method == "discover")
        {
            Wire.Require(control, "Enable local automation controls in Unity Settings first");
            return await DiscoverAsync(ct);
        }
        if (method == "pairing")
        {
            Wire.Require(control, "Enable local automation controls in Unity Settings first");
            if (request.Bool("open")) host.OpenPairing();
            return Wire.Object(("open", host.PairingOpen), ("pending", new JsonArray(host.PendingPairs.Select(p =>
                (JsonNode)Wire.Object(("id", p.Id), ("name", p.Name), ("seconds", Math.Max(0, (int)(p.Expires - DateTimeOffset.UtcNow).TotalSeconds)))).ToArray())));
        }
        if (method == "pair")
        {
            Wire.Require(control, "Enable local automation controls in Unity Settings first");
            var pairId = request.Str("device");
            Wire.Require(Wire.IsHex(pairId, 32), "Invalid pending phone identity");
            host.Approve(pairId, request.Bool("approved"));
            return Wire.Object(("device", pairId), ("approved", request.Bool("approved")));
        }
        if (method == "system" && SystemExecute != null)
        {
            Wire.Require(control, "Enable local automation controls in Unity Settings first");
            return await SystemExecute(request.Str("target"), request.Str("action"), request["data"] as JsonObject ?? new());
        }

        var id = request.Str("device");
        Wire.Require(Wire.IsHex(id, 32) && host.Store.Find(id) != null, "Select a paired device");
        if (method == "snapshot")
        {
            var state = host.Devices().Single(d => d.Id == id).State;
            // Binary covers have their own transport; do not inflate IPC snapshots.
            foreach (var mediaFeature in new[] { "media", "desktop_media" }) foreach (var player in (state[mediaFeature]?["players"] as JsonArray ?? new()).OfType<JsonObject>())
            { player.Remove("artwork"); player.Remove("inline_artwork"); }
            var featureName = request.Str("feature");
            JsonNode value = featureName.Length == 0 ? state : state[featureName]?.DeepClone() ?? new JsonObject();
            var result = Wire.Object(("state", value));
            Wire.Text(result.ToJsonString(), Wire.MaxFrame - 1024);
            return result;
        }
        Wire.Require(control, "Enable local automation controls in Unity Settings first");
        switch (method)
        {
            case "unpair": host.Unpair(id); return Wire.Object(("unpaired", id));
            case "feature":
                var feat = request.Str("feature");
                Wire.Require(UnityHost.PhoneFeatures.Contains(feat) || feat is "desktop_media" or "peripherals" or "camera" or "microphone", "Unsupported feature");
                await host.SetEnabledAsync(id, feat, request.Bool("enabled"));
                return Wire.Object(("device", id), ("feature", feat), ("enabled", request.Bool("enabled")));
            case "bluetooth_control":
                host.Store.SetBluetoothControl(id, request.Bool("enabled"));
                return Wire.Object(("device", id), ("bluetooth_control", host.Store.BluetoothControlEnabled(id)));
            case "auth_enroll":
                var enrolled = await Auth.EnrollAsync(id, ct);
                _ = UnityKeys.SyncEnrolledDevicesAsync(CancellationToken.None);
                return Wire.Object(("device_id", enrolled.DeviceId), ("credential_id", enrolled.CredentialId), ("enrolled_at", enrolled.EnrolledAtMs));
            case "auth_verify":
                return await Auth.VerifyAsync(id, request.Str("reason", "Authenticate with Unity"), ct);
            case "auth_forget":
                Auth.RemoveEnrollment(id);
                return Wire.Object(("removed", true));
            case "send":
                return await TransferReceiver.SendAsync(host.Select(id, "files"), request.Str("path"), ct);
            case "run":
                var feature = request.Str("feature"); var action = request.Str("action");
                Wire.Require(UnityHost.PhoneFeatures.Contains(feature) && feature is not "files" and not "media_artwork" && action.Length is > 0 and <= 64, "Unsupported feature/action");
                return await Execute(id, feature, action, request["data"] as JsonObject ?? new());
            default:
                throw new InvalidDataException("Unsupported local API method; approve pairings in Unity");
        }
    }

    private static async Task<JsonObject> DiscoverAsync(CancellationToken ct)
    {
        var peers = new JsonArray();
        using var udp = new UdpClient(0) { EnableBroadcast = true };
        var probe = "UNITY_DISCOVER_V1"u8.ToArray();
        await udp.SendAsync(probe, new IPEndPoint(IPAddress.Broadcast, Wire.DiscoveryPort), ct);
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(900);
        var seen = new HashSet<string>();
        while (DateTimeOffset.UtcNow < deadline && peers.Count < 16)
        {
            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero) break;
            try
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                wait.CancelAfter(remaining);
                var reply = await udp.ReceiveAsync(wait.Token);
                var json = JsonNode.Parse(Encoding.UTF8.GetString(reply.Buffer)) as JsonObject;
                if (json == null || json.Num("version") != 1) continue;
                var key = reply.RemoteEndPoint.Address + ":" + json.Str("fingerprint");
                if (!seen.Add(key)) continue;
                json["address"] = reply.RemoteEndPoint.Address.ToString();
                peers.Add(json);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
            catch (SocketException) { break; }
            catch (System.Text.Json.JsonException) { }
        }
        return Wire.Object(("addresses", new JsonArray(UnityHost.LocalAddresses().Select(a => (JsonNode)JsonValue.Create(a)!).ToArray())), ("peers", peers));
    }

    public async ValueTask DisposeAsync()
    {
        life.Cancel();
        await UnityKeys.DisposeAsync();
        Auth.Dispose();
        Task[] pendingTasks; lock (gate) pendingTasks = clients.ToArray();
        try { await Task.WhenAll(pendingTasks.Append(server ?? Task.CompletedTask)).WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
    }
}
