using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Unity.Core;

public sealed record PairRequest(string Id, string Name, DateTimeOffset Expires);
public sealed record DeviceView(string Id, string Name, string[] Links, JsonArray Capabilities, JsonObject State);

public sealed class UnityHost : IAsyncDisposable
{
    public static readonly HashSet<string> PhoneFeatures = [
        "battery", "network", "notifications", "notification_actions", "sms",
        "call_notifications", "call_control", "clipboard", "files", "photos",
        "urls", "browsing", "media", "media_artwork", "sound", "ringer", "find",
        "remote_input", "lock", "hotspot", "samsung_routines", "phone_connectivity",
        "audio", "screen", "scrcpy", "unlock",
        "apps", "peripherals", "continuity", "shell", "health", "wellbeing",
        "camera", "microphone", "authentication"
    ];
    private readonly Dictionary<string, PhoneArtworkCache> artwork = [];
    private readonly CancellationTokenSource life = new();
    private readonly ConcurrentDictionary<string, DeviceSession> sessions = [];
    private readonly ConcurrentDictionary<string, JsonObject> states = [];
    private readonly Dictionary<string, string> viewGenerations = [];
    private readonly ConcurrentDictionary<string, (PairRequest Request, TaskCompletionSource<bool> Approval)> pairing = [];
    private readonly ConcurrentDictionary<string, (DeviceSession Parent, string Type, DateTimeOffset Expires, Func<Stream, CancellationToken, Task> Use)> sideStreams = [];
    private readonly ConcurrentDictionary<string, Task> connections = [];
    private readonly ConcurrentDictionary<string, DateTimeOffset> discoveryRate = [];
    private readonly SemaphoreSlim handshakeSlots = new(32);
    private TcpListener? listener;
    private UdpClient? discovery;
    private Task? acceptTask, discoveryTask, monitorTask;
    private DateTimeOffset pairingUntil;
    private readonly object stateGate = new();
    private readonly object startupGate = new();
    public IdentityStore Store { get; }
    public ConnectionMetadata Metadata { get; }
    public int Port { get; private set; }
    public string Status { get; private set; } = "Starting";
    public event Action? Changed;
    public event Action<string, string, JsonObject>? Received;
    public event Action<DeviceSession>? Connected;
    public event Action<DeviceSession, JsonObject>? AuthResponseReceived;
    public event Action<DeviceSession, string, bool, string>? OperationResult;
    public event Action<string>? Log;
    public string LastConnectionProblem { get; private set; } = "";
    public Func<DeviceSession, string, string, string, JsonObject, Task<JsonObject>> RequestHandler { get; set; } = (_, _, _, _, _) => Task.FromException<JsonObject>(new NotSupportedException("This Windows feature is unavailable"));
    public Func<string, JsonArray> DesktopCapabilities { get; set; } = _ => new JsonArray();
    public Func<IReadOnlyList<string>> BluetoothAddressesProvider { get; set; } = Array.Empty<string>;
    public bool PairingOpen => DateTimeOffset.UtcNow < pairingUntil;
    public PairRequest[] PendingPairs => pairing.Values.Select(p => p.Request).ToArray();
    public UnityHost(IdentityStore store)
    {
        Store = store;
        Metadata = new ConnectionMetadata(store.Root);
        TransferReceiver.PurgeTemporaryDirectory(Path.Combine(store.Root, "gallery-temporary"));
    }
    private static bool IsVirtualInterface(NetworkInterface nic)
    {
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) return true;
        var text = nic.Name + " " + nic.Description;
        return text.Contains("vEthernet", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("WSL", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("VirtualBox", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("VMware", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("Docker", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("TAP-Windows", StringComparison.OrdinalIgnoreCase);
    }
    public static string[] LocalAddresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel)
        .Select(n => (Interface: n, Props: n.GetIPProperties(), Virtual: IsVirtualInterface(n)))
        .OrderByDescending(x => x.Props.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) && !g.Address.Equals(IPAddress.IPv6Any)))
        .ThenBy(x => x.Virtual)
        .SelectMany(x => x.Props.UnicastAddresses.Select(a => a.Address).OrderBy(a => a.AddressFamily))
        .Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 &&
            !IPAddress.IsLoopback(a) && !a.IsIPv6LinkLocal && !a.IsIPv6Multicast && !a.IsIPv4MappedToIPv6 &&
            !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
        .Select(a => new IPAddress(a.GetAddressBytes()).ToString())
        .Distinct().Take(16).ToArray();
    public static bool IsLocal(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        var b = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            if (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) ||
                (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127))
                return true;
            return InLocalSubnet(address);
        }
        return address.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
    }
    private static bool InLocalSubnet(IPAddress address)
    {
        try
        {
            var addrBytes = address.GetAddressBytes();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var uni in nic.GetIPProperties().UnicastAddresses)
                {
                    if (uni.Address.AddressFamily != AddressFamily.InterNetwork || uni.IPv4Mask == null) continue;
                    var net = uni.Address.GetAddressBytes();
                    var mask = uni.IPv4Mask.GetAddressBytes();
                    if (net.Length != 4 || mask.Length != 4) continue;
                    if ((net[0] & mask[0]) == (addrBytes[0] & mask[0]) &&
                        (net[1] & mask[1]) == (addrBytes[1] & mask[1]) &&
                        (net[2] & mask[2]) == (addrBytes[2] & mask[2]) &&
                        (net[3] & mask[3]) == (addrBytes[3] & mask[3]))
                        return true;
                }
            }
        }
        catch { }
        return false;
    }
    public void Start(int port = Wire.Port, bool enableDiscovery = false)
    {
        lock (startupGate)
        {
            ObjectDisposedException.ThrowIf(life.IsCancellationRequested, this);
            if (listener != null)
            {
                if (port != 0 && port != Port) throw new InvalidOperationException($"Unity is already listening on port {Port}");
                return;
            }
            var candidate = new TcpListener(IPAddress.IPv6Any, port);
            UdpClient? candidateDiscovery = null;
            try
            {
                candidate.Server.DualMode = true; candidate.Start(32);
                if (enableDiscovery) candidateDiscovery = new UdpClient(Wire.DiscoveryPort);
            }
            catch { candidate.Stop(); candidateDiscovery?.Dispose(); throw; }
            listener = candidate; discovery = candidateDiscovery;
            Port = ((IPEndPoint)candidate.LocalEndpoint).Port;
            acceptTask = AcceptAsync(candidate);
            if (discovery != null) discoveryTask = DiscoverAsync();
            monitorTask = MonitorConnectionsAsync();
            Status = $"Listening on port {Port}";
        }
        Report(Status); NotifyChanged();
    }
    public void OpenPairing() { pairingUntil = DateTimeOffset.UtcNow.AddSeconds(90); NotifyChanged(); _ = ClosePairingLaterAsync(pairingUntil); }
    public JsonObject NetworkInfo()
    {
        var port = Port;
        var endpoints = new JsonArray();
        if (port != 0)
            foreach (var address in LocalAddresses()) endpoints.Add(Wire.Object(("host", address), ("port", port)));
        return Wire.Object(("version", 1), ("origin", "desktop"), ("encrypted", true), ("tls", "TLSv1.3"), ("lan_endpoints", endpoints));
    }
    public JsonObject ConnectionSnapshot(string? phoneUpdateId = null) =>
        Metadata.UpdateSnapshot(NetworkInfo(), Store.Fingerprint, BluetoothAddressesProvider(), phoneUpdateId);
    public bool AcceptsIdentity(string fingerprint) => fingerprint == Store.Fingerprint || Metadata.AcceptsIdentity(fingerprint);
    internal void ReceiveConnectionUpdate(DeviceSession session, JsonObject data)
    {
        Wire.Require(data.Num("version") == 1, "Unsupported connection update");
        var snapshot = ConnectionSnapshot();
        var latest = snapshot.Num("revision");
        switch (data.Str("kind"))
        {
            case "ack":
                var received = data.Num("revision");
                Wire.Require(received > 0 && received <= latest, "Invalid connection acknowledgement");
                session.ConnectionRevision = Math.Max(session.ConnectionRevision, received);
                break;
            case "network_changed":
                ConnectionMetadata.ValidatePhoneUpdate(data);
                session.PeerNetwork = (JsonObject)data.DeepClone();
                var response = ConnectionSnapshot(data.Str("update_id"));
                TrackConnection(() => session.SendEventAsync(ConnectionMetadata.Feature, response));
                break;
            default:
                throw new InvalidDataException("Unsupported connection update");
        }
    }
    public async Task PublishConnectionSnapshotAsync()
    {
        var snapshot = ConnectionSnapshot();
        var revision = snapshot.Num("revision");
        foreach (var session in Sessions.Where(s => s.ConnectionInfoNegotiated && s.ConnectionRevision < revision))
        {
            try { await session.SendEventAsync(ConnectionMetadata.Feature, snapshot); }
            catch { }
        }
    }
    private async Task MonitorConnectionsAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            while (await timer.WaitForNextTickAsync(life.Token))
            {
                var activeIps = LocalAddresses().ToHashSet(StringComparer.Ordinal);
                foreach (var session in Sessions.Where(s => s.Kind == "lan" && s.LocalAddress != null && !IPAddress.IsLoopback(s.LocalAddress)))
                {
                    if (!activeIps.Contains(session.LocalAddress!.ToString()))
                    {
                        Report($"lan · interface address {session.LocalAddress} disappeared; retiring stale TCP link");
                        session.Dispose();
                    }
                }
                await PublishConnectionSnapshotAsync();
            }
        }
        catch (OperationCanceledException) { }
    }
    private async Task ClosePairingLaterAsync(DateTimeOffset until) { try { await Task.Delay(TimeSpan.FromSeconds(90), life.Token); if (pairingUntil == until) NotifyChanged(); } catch (OperationCanceledException) { } }
    public void Approve(string id, bool approved) { if (pairing.TryGetValue(id, out var p)) p.Approval.TrySetResult(approved); }
    public void Unpair(string id)
    {
        Store.Revoke(id); foreach (var s in sessions.Values.Where(s => s.DeviceId == id)) s.Dispose();
        lock (stateGate) { states.TryRemove(id, out _); artwork.Remove(id); } NotifyChanged();
    }
    public void Disconnect(string id) { foreach (var s in sessions.Values.Where(s => s.DeviceId == id)) s.Dispose(); }
    public async Task SetEnabledAsync(string id, string feature, bool enabled)
    {
        Store.SetEnabled(id, feature, enabled);
        lock (stateGate) if (!enabled)
        {
            if (states.TryGetValue(id, out var state))
            {
                state.Remove(feature);
                if (feature == "media_artwork") foreach (var p in (state["media"]?["players"] as JsonArray ?? new()).OfType<JsonObject>()) p.Remove("artwork");
            }
            if (feature is "media" or "media_artwork") artwork.Remove(id);
        }
        if (!enabled && feature is "audio" or "screen" or "camera" or "microphone" or "scrcpy") CancelSideStreams(id);
        foreach (var session in sessions.Values.Where(s => s.DeviceId == id && s.Connected))
            await session.SendAsync(Wire.Object(("type", "capabilities"), ("capabilities", DesktopCapabilities(id))));
        NotifyChanged();
    }
    public DeviceSession Select(string id, string feature, string transport = "auto")
    {
        Wire.Require(transport is "auto" or "lan" or "bluetooth", "Choose automatic, LAN or Bluetooth");
        var bulk = feature is "files" or "photos" or "browsing" or "audio" or "screen" or "scrcpy" or "camera" or "microphone";
        var live = sessions.Values.Where(s => s.DeviceId == id && s.Connected && s.Allows(feature, true) && (transport == "auto" || s.Kind == transport)).ToArray();
        return live.FirstOrDefault(s => s.Kind == (bulk ? "lan" : "bluetooth")) ?? live.FirstOrDefault() ?? throw new IOException("Connect your phone and enable this feature first");
    }
    public DeviceSession[] Sessions => sessions.Values.Where(s => s.Connected).ToArray();
    // UI lifetime follows the device, while every operation retains its concrete
    // transport generation. A secondary Bluetooth reconnect must not clear LAN views.
    public string ViewGeneration(string id)
    {
        lock (stateGate) return Sessions.Any(s => s.DeviceId == id) ? viewGenerations.GetValueOrDefault(id, "") : "";
    }
    public DeviceView[] Devices()
    {
        lock (stateGate) return Store.Phones.Select(p =>
        {
            var live = Sessions.Where(s => s.DeviceId == p.Id).OrderBy(s => s.Kind, StringComparer.Ordinal).ToArray();
            return new DeviceView(p.Id, p.Name, live.Select(s => s.Kind).ToArray(), live.FirstOrDefault()?.Capabilities ?? new(),
                live.Length > 0 && states.TryGetValue(p.Id, out var state) ? (JsonObject)state.DeepClone() : new());
        }).ToArray();
    }
    public string ReserveStream(DeviceSession parent, string type, Func<Stream, CancellationToken, Task> use, string? sharedToken = null, int channel = -1)
    {
        Wire.Require(parent.Connected && type is "audio_hello" or "screen_hello" or "scrcpy_hello" or "input_hello", "Invalid side stream");
        Wire.Require(type != "scrcpy_hello" || channel is 0 or 1, "Invalid scrcpy channel");
        foreach (var old in sideStreams.Where(x => x.Value.Expires < DateTimeOffset.UtcNow || !x.Value.Parent.Connected)) sideStreams.TryRemove(old.Key, out _);
        Wire.Require(sideStreams.Count < 16, "Too many side streams"); var token = sharedToken ?? Wire.Secret();
        Wire.Require(Wire.IsHex(token, 64), "Invalid stream token");
        var key = type == "scrcpy_hello" ? token + ":" + channel : token;
        Wire.Require(sideStreams.TryAdd(key, (parent, type, DateTimeOffset.UtcNow.AddSeconds(120), use)), "Stream already reserved"); return token;
    }
    public void RemoveStream(string token) { sideStreams.TryRemove(token, out _); sideStreams.TryRemove(token + ":0", out _); sideStreams.TryRemove(token + ":1", out _); }
    private void CancelSideStreams(string id) { foreach (var s in sideStreams.Where(s => s.Value.Parent.DeviceId == id)) sideStreams.TryRemove(s.Key, out _); }
    internal void NotifyChanged() => Changed?.Invoke();
    internal void OnOperationResult(DeviceSession session, string id, bool ok, string error) => OperationResult?.Invoke(session, id, ok, error);
    internal void OnAuthResponse(DeviceSession session, JsonObject response) => AuthResponseReceived?.Invoke(session, response);
    internal void OnReceived(string id, string feature, JsonObject data) { Received?.Invoke(id, feature, data); NotifyChanged(); }
    public void PublishLocalState(string id, string feature, JsonObject data)
    {
        lock (stateGate) { var state = states.GetOrAdd(id, _ => new()); state[feature] = data.DeepClone(); }
        NotifyChanged();
    }
    internal void UpdateState(DeviceSession session, string feature, JsonObject data)
    {
        lock (stateGate)
        {
            var state = states.GetOrAdd(session.DeviceId, _ => new());
            if (feature == "media")
            {
                if (!artwork.TryGetValue(session.DeviceId, out var covers)) artwork[session.DeviceId] = covers = new();
                if (data.Str("kind") == "artwork")
                {
                    covers.Add(data);
                    if (state["media"] is JsonObject media) covers.Apply(media);
                }
                else
                {
                    var media = (JsonObject)data.DeepClone(); covers.Apply(media); state["media"] = media;
                    if (media["players"] is JsonArray { Count: 0 }) artwork.Remove(session.DeviceId);
                }
            }
            else if (feature == "notifications")
            {
                var notices = state[feature] as JsonObject;
                if (notices == null) state[feature] = notices = new();
                var id = data.Str("id");
                if (data.Bool("removed")) notices.Remove(id);
                else { if (notices.Count >= 200 && !notices.ContainsKey(id)) notices.Remove(notices.First().Key); notices[id] = data.DeepClone(); }
            }
            else state[feature] = data.DeepClone();
        }
        if (feature is "urls" or "clipboard" or "notifications" or "sms" or "call_notifications" or "call_control" or "continuity" or "peripherals" or "health" or "wellbeing") OnReceived(session.DeviceId, feature, data);
        else NotifyChanged();
    }
    internal void PruneState(DeviceSession session)
    {
        lock (stateGate) if (states.TryGetValue(session.DeviceId, out var state))
        {
            foreach (var key in state.Select(x => x.Key).Where(key => PhoneFeatures.Contains(key) && !session.Allows(key, true)).ToArray()) state.Remove(key);
            if (!session.Allows("media") || !session.Allows("media_artwork"))
            {
                artwork.Remove(session.DeviceId);
                foreach (var p in (state["media"]?["players"] as JsonArray ?? new()).OfType<JsonObject>()) p.Remove("artwork");
            }
        }
    }
    private async Task AcceptAsync(TcpListener activeListener)
    {
        try
        {
            while (!life.IsCancellationRequested)
            {
                var client = await activeListener.AcceptTcpClientAsync(life.Token);
                // Campus and shared LANs may use globally routable addresses. TLS,
                // verified pairing and device proof establish trust, not RFC1918 ranges.
                if (!handshakeSlots.Wait(0)) { client.Dispose(); continue; }
                client.NoDelay = true;
                TrackConnection(async () =>
                {
                    try
                    {
                        using (client) await AcceptStreamAsync(client.GetStream(), "lan", null, life.Token,
                    type => { if (type == "audio_hello") client.SendBufferSize = 16 * 1024; }, (client.Client.LocalEndPoint as IPEndPoint)?.Address);
                    }
                    finally { handshakeSlots.Release(); }
                });
            }
        }
        catch (Exception e) when (life.IsCancellationRequested || e is SocketException) { if (!life.IsCancellationRequested) Report(e.Message); }
    }
    private void TrackConnection(Func<Task> task)
    {
        var id = Wire.Id(); var run = task(); connections[id] = run;
        _ = run.ContinueWith(_ => connections.TryRemove(id, out var ignored), TaskScheduler.Default);
    }
    public async Task AcceptStreamAsync(Stream raw, string kind, string? expectedType = null, CancellationToken ct = default, Action<string>? configureStream = null, IPAddress? localAddress = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, life.Token);
        Stream? tls = null;
        DeviceSession? session = null;
        var stage = "TLS handshake";
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(linked.Token); handshake.CancelAfter(TimeSpan.FromSeconds(15));
            tls = await TlsTransport.AcceptAsync(raw, Store.Certificate, handshake.Token);
            stage = "Unity hello";
            var hello = await Wire.ReadAsync(tls, handshake.Token);
            if (expectedType != null) Wire.Require(hello.Str("type") == expectedType || expectedType == "screen_hello" && hello.Str("type") == "scrcpy_hello", "Wrong Bluetooth stream service");
            if (hello.Str("type") is "audio_hello" or "screen_hello" or "scrcpy_hello" or "input_hello")
            {
                Wire.Require(hello.Num("version") == 1 && Wire.IsHex(hello.Str("device_id"), 32) && Wire.IsHex(hello.Str("token"), 64), "Invalid side-stream hello");
                var streamKey = hello.Str("token");
                if (hello.Str("type") == "scrcpy_hello") { Wire.Require(hello.Num("channel", -1) is 0 or 1, "Invalid scrcpy channel"); streamKey += ":" + hello.Num("channel"); }
                Wire.Require(sideStreams.TryGetValue(streamKey, out var side) && side.Parent.DeviceId == hello.Str("device_id") &&
                    side.Type == hello.Str("type") && side.Parent.Kind == kind && side.Expires > DateTimeOffset.UtcNow && side.Parent.Connected, "Unrequested or stale side stream");
                Wire.Require(sideStreams.TryRemove(streamKey, out _), "Stream token already used");
                // Bound only audio's TCP backlog; transfers retain their normal
                // throughput. Capture drops old PCM while this buffer drains.
                configureStream?.Invoke(side.Type);
                using var streamLife = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, side.Parent.Token);
                await side.Use(tls, streamLife.Token); return;
            }
            Wire.Require(hello.Str("type") == "hello", "Expected hello"); Wire.Hello(hello);
            var id = hello.Str("device_id"); var phone = Store.Find(id);
            if (phone == null)
            {
                stage = "pairing approval";
                Wire.Require(PairingOpen && pairing.Count < 8, "Open pairing on your computer first");
                var request = new PairRequest(id, hello.Str("name"), DateTimeOffset.UtcNow.AddSeconds(90));
                var approval = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Wire.Require(pairing.TryAdd(id, (request, approval)), "Phone pairing is already pending");
                try
                {
                    await Wire.WriteAsync(tls, Wire.Object(("type", "pair_pending"), ("device_id", id)), linked.Token); NotifyChanged();
                    Wire.Require(await approval.Task.WaitAsync(TimeSpan.FromSeconds(90), linked.Token), "Pairing declined");
                    var secret = Wire.Secret();
                    Store.Trust(new(id, hello.Str("name"), secret, ["lock", "screen"]));
                    await Wire.WriteAsync(tls, Wire.Object(("type", "pair_result"), ("secret", secret)), linked.Token);
                }
                finally { pairing.TryRemove(id, out _); NotifyChanged(); }
                return;
            }
            var nonce = Wire.Secret();
            stage = "phone authentication";
            await Wire.WriteAsync(tls, Wire.Object(("type", "challenge"), ("nonce", nonce)), handshake.Token);
            var proof = await Wire.ReadAsync(tls, handshake.Token);
            Wire.Require(proof.Str("type") == "proof" && Wire.IsHex(proof.Str("mac"), 64), "Invalid proof");
            Wire.Require(CryptographicOperations.FixedTimeEquals(Convert.FromHexString(proof.Str("mac")), Convert.FromHexString(Wire.Proof(phone.Secret, id, nonce))), "Authentication failed");
            Wire.Require(Store.Find(id)?.Secret == phone.Secret, "Pairing revoked");
            session = new(this, tls, hello, kind, linked.Token, localAddress);
            var key = id + ":" + kind;
            stage = "connected session";
            // Finish the wire handshake before exposing this session to publishers.
            // Otherwise a background event can precede ready or interleave its frame.
            await session.SendAsync(Wire.Object(("type", "ready")), handshake.Token);
            await session.InitializeAsync();
            DeviceSession? previous;
            lock (stateGate)
            {
                sessions.TryGetValue(key, out previous);
                if (!Sessions.Any(s => s.DeviceId == id))
                {
                    states.TryRemove(id, out _); artwork.Remove(id); viewGenerations[id] = Wire.Id();
                }
                sessions[key] = session;
                if (previous != null) previous.Superseded = true;
                LastConnectionProblem = "";
            }
            previous?.Dispose();
            Report($"{kind} · authenticated session connected");
            Connected?.Invoke(session);
            await session.RunAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!life.IsCancellationRequested && session?.Superseded != true)
            {
                LastConnectionProblem = $"{kind} · {stage}: {e.Message}";
                Report(LastConnectionProblem); NotifyChanged();
            }
        }
        finally
        {
            if (session != null)
            {
                session.Dispose();
                CancelExpiredStreams(session);
                lock (stateGate)
                {
                    sessions.TryRemove(new KeyValuePair<string, DeviceSession>(session.DeviceId + ":" + kind, session));
                    if (!Sessions.Any(s => s.DeviceId == session.DeviceId))
                    {
                        states.TryRemove(session.DeviceId, out _); artwork.Remove(session.DeviceId); viewGenerations.Remove(session.DeviceId);
                    }
                }
                NotifyChanged();
            }
            // Cleanup must run even when an implementation throws while closing TLS.
            try { if (tls != null) await tls.DisposeAsync(); else raw.Dispose(); }
            catch (Exception e) when (e is not OutOfMemoryException) { Report($"{kind} · transport cleanup: {e.Message}"); }
        }
    }
    private void CancelExpiredStreams(DeviceSession session) { foreach (var x in sideStreams.Where(x => x.Value.Parent == session)) sideStreams.TryRemove(x.Key, out _); }
    private async Task DiscoverAsync()
    {
        try
        {
            while (!life.IsCancellationRequested)
            {
                var packet = await discovery!.ReceiveAsync(life.Token);
                if (!PairingOpen || !IsLocal(packet.RemoteEndPoint.Address) || !packet.Buffer.AsSpan().SequenceEqual("UNITY_DISCOVER_V1"u8)) continue;
                var key = packet.RemoteEndPoint.Address.ToString(); var now = DateTimeOffset.UtcNow;
                if (discoveryRate.TryGetValue(key, out var last) && (now - last).TotalSeconds < 1) continue;
                if (discoveryRate.Count >= 256) discoveryRate.Clear(); discoveryRate[key] = now;
                var response = Wire.Object(("version", 1), ("name", Environment.MachineName), ("port", Port), ("fingerprint", Store.Fingerprint));
                await discovery.SendAsync(Encoding.UTF8.GetBytes(response.ToJsonString()), packet.RemoteEndPoint, life.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }
    public void Report(string message) => Log?.Invoke(message);
    public async ValueTask DisposeAsync()
    {
        life.Cancel(); listener?.Stop(); discovery?.Dispose();
        foreach (var p in pairing.Values) p.Approval.TrySetResult(false);
        foreach (var s in sessions.Values) s.Dispose();
        var tasks = connections.Values.Concat(new[] { acceptTask, discoveryTask, monitorTask }.OfType<Task>()).ToArray();
        try { await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5)); } catch (Exception) { }
        Store.Certificate.Dispose(); life.Dispose();
    }
}
