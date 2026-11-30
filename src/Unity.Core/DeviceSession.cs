using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Unity.Core;

public sealed class DeviceSession : IDisposable
{
    private readonly Stream stream;
    private readonly SemaphoreSlim writer = new(1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> pending = [];
    private readonly ConcurrentDictionary<string, byte> phoneReplies = [];
    private readonly ConcurrentDictionary<string, (string Fingerprint, Task<JsonObject> Reply)> requests = [];
    private readonly CancellationTokenSource life;
    private readonly UnityHost host;
    private int disposed;
    private JsonArray capabilities;
    public string DeviceId { get; }
    public string Name { get; }
    public string Kind { get; }
    public string Generation { get; } = Wire.Id();
    public System.Net.IPAddress? LocalAddress { get; }
    public bool ConnectionInfoNegotiated { get; }
    public long ConnectionRevision { get; internal set; }
    public JsonObject? PeerNetwork { get; internal set; }
    internal bool Superseded { get; set; }
    public CancellationToken Token => life.Token;
    public bool Connected => !life.IsCancellationRequested;
    public JsonArray Capabilities => (JsonArray)capabilities.DeepClone();
    public TransferReceiver Files { get; }
    internal DeviceSession(UnityHost host, Stream stream, JsonObject hello, string kind, CancellationToken token, System.Net.IPAddress? localAddress = null)
    {
        this.host = host; this.stream = stream; Kind = kind;
        DeviceId = hello.Str("device_id"); Name = hello.Str("name");
        ConnectionInfoNegotiated = hello.Bool("connection_info");
        LocalAddress = localAddress?.IsIPv4MappedToIPv6 == true ? localAddress.MapToIPv4() : localAddress;
        capabilities = Wire.Capabilities(hello["capabilities"]);
        life = CancellationTokenSource.CreateLinkedTokenSource(token);
        Files = new(Path.Combine(host.Store.Root, "Received"), Path.Combine(host.Store.Root, "gallery-temporary"));
        Files.Received += path => host.OnReceived(DeviceId, "files", Wire.Object(("path", path), ("name", Path.GetFileName(path))));
    }
    public bool Allows(string feature, bool userAction = false) => host.Store.Find(DeviceId) is { } phone && !phone.Disabled.Contains(feature) &&
        capabilities.Any(c => c.Str("id") == feature && (c.Str("status") == "available" || (userAction && c.Str("status") == "user_action_required")));
    public async Task SendAsync(JsonObject message, CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Token, ct);
        linked.CancelAfter(TimeSpan.FromSeconds(15));
        await writer.WaitAsync(linked.Token);
        try { await Wire.WriteAsync(stream, message, linked.Token); }
        catch { Dispose(); throw; }
        finally { writer.Release(); }
    }
    public Task SendEventAsync(string feature, JsonObject data) => SendAsync(Wire.Object(("type", "event"), ("feature", feature), ("data", data)));
    public Task<JsonObject> CommandAsync(string feature, string action, JsonObject? data = null, string? id = null, TimeSpan? timeout = null, CancellationToken ct = default) =>
        CommandCoreAsync(feature, action, data, id, timeout, ct, ct);

    private async Task<JsonObject> CommandCoreAsync(string feature, string action, JsonObject? data, string? id, TimeSpan? timeout, CancellationToken sendToken, CancellationToken waitToken)
    {
        Wire.Require(Allows(feature, true), $"Enable {feature.Replace('_', ' ')} and its permissions on your phone and in Unity Settings");
        data ??= new();
        var phoneApi = feature == "call_control" && action == "phone" && CommunicationsClient.PhoneMethods.Contains(data.Str("method"));
        Wire.Text(data.ToJsonString(), phoneApi ? 240 * 1024 : Wire.MaxText - 256);
        id ??= Wire.Id();
        var source = Register(id);
        if (phoneApi) phoneReplies[id] = 1;
        try
        {
            await SendAsync(Wire.Object(("type", "command"), ("id", id), ("feature", feature), ("action", action), ("data", data)), sendToken).ConfigureAwait(false);
            return await source.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(30), waitToken).ConfigureAwait(false);
        }
        finally { pending.TryRemove(id, out _); phoneReplies.TryRemove(id, out _); }
    }
    internal async Task<JsonObject> FileCommandAsync(string id, Func<Func<string, JsonObject, Task>, Task> transfer, CancellationToken ct)
    {
        Wire.Require(Allows("files"), "Enable file sharing on your phone");
        var source = Register(id);
        try
        {
            await transfer((action, data) => {
                if (source.Task.IsCompleted) return Task.FromException(new IOException("Phone rejected the transfer"));
                return SendAsync(Wire.Object(("type", "command"), ("id", id), ("feature", "files"), ("action", action), ("data", data)), ct);
            });
            return await source.Task.WaitAsync(ct);
        }
        finally { pending.TryRemove(id, out _); }
    }
    private TaskCompletionSource<JsonObject> Register(string id)
    {
        Wire.Require(Connected && pending.Count < 64 && Wire.IsHex(id, 32), "Disconnected or too many operations");
        var source = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        Wire.Require(pending.TryAdd(id, source), "Duplicate operation ID"); return source;
    }
    public void CompleteStreamStart(string id, JsonObject data)
    {
        if (pending.TryRemove(id, out var completion)) completion.TrySetResult(data);
    }
    public async Task<string> DownloadOriginalAsync(string feature, string item)
    {
        Wire.Require(feature is "photos" or "browsing" && Allows("files") && Allows(feature), "Enable original-file sharing on this phone");
        var operation = Wire.Id();
        var result = await CommandAsync(feature, "get", Wire.Object(("id", item), ("transfer_id", operation)), operation, Timeout.InfiniteTimeSpan, Token);
        Wire.Require(result.Str("transfer_id") == operation && Connected && Allows(feature) && Allows("files"), "The original download result did not match this request");
        var path = await Files.WaitForVerifiedAsync(operation, Token);
        Wire.Require(Connected && Allows(feature) && Allows("files"), "Download permissions or connection changed");
        return path;
    }
    public async Task<TemporaryTransferFile> DownloadTemporaryFileAsync(string feature, string item, CancellationToken ct = default)
    {
        Wire.Require(feature is "photos" or "browsing" && Allows("files") && Allows(feature), "Enable original-file sharing on this phone");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token, ct);
        lifetime.Token.ThrowIfCancellationRequested();
        var download = Files.ReserveTemporaryFile();
        try
        {
            var result = await CommandCoreAsync(feature, "get", Wire.Object(("id", item), ("transfer_id", download.Id)), download.Id,
                Timeout.InfiniteTimeSpan, Token, lifetime.Token).ConfigureAwait(false);
            Wire.Require(result.Str("transfer_id") == download.Id, "The original download result did not match this request");
            var file = await download.File.WaitAsync(lifetime.Token).ConfigureAwait(false);
            Wire.Require(Connected && Allows("files") && Allows(feature), "Download permissions or connection changed");
            lifetime.Token.ThrowIfCancellationRequested();
            return file;
        }
        finally { Files.ReleaseTemporary(download.Id); }
    }
    public async Task<ArraySegment<byte>> DownloadPhotoBytesAsync(string item, CancellationToken ct = default)
    {
        Wire.Require(Allows("files") && Allows("photos"), "Enable original-file sharing on this phone");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Token, ct);
        lifetime.CancelAfter(TimeSpan.FromSeconds(120));
        lifetime.Token.ThrowIfCancellationRequested();
        var download = Files.ReserveTemporary();
        try
        {
            // Closing a viewer cancels the wait without interrupting a frame in flight.
            var result = await CommandCoreAsync("photos", "get", Wire.Object(("id", item), ("transfer_id", download.Id)), download.Id,
                TimeSpan.FromSeconds(120), Token, lifetime.Token).ConfigureAwait(false);
            Wire.Require(result.Str("transfer_id") == download.Id, "The original download result did not match this request");
            var bytes = await download.Contents.WaitAsync(lifetime.Token).ConfigureAwait(false);
            Wire.Require(Connected && Allows("files") && Allows("photos"), "Download permissions or connection changed");
            lifetime.Token.ThrowIfCancellationRequested();
            return bytes;
        }
        finally { Files.ReleaseTemporary(download.Id); }
    }
    internal async Task InitializeAsync()
    {
        await SendAsync(Wire.Object(("type", "capabilities"), ("capabilities", host.DesktopCapabilities(DeviceId))));
        if (ConnectionInfoNegotiated) await SendEventAsync(ConnectionMetadata.Feature, host.ConnectionSnapshot());
        if (Allows("connectivity")) await SendEventAsync("connectivity", host.NetworkInfo());
    }
    internal async Task RunAsync()
    {
        var heartbeat = HeartbeatAsync();
        var reportedIgnoredEvent = false;
        try
        {
            host.NotifyChanged();
            while (!Token.IsCancellationRequested)
            {
                using var read = CancellationTokenSource.CreateLinkedTokenSource(Token); read.CancelAfter(TimeSpan.FromSeconds(90));
                var message = await Wire.ReadAsync(stream, read.Token);
                switch (message.Str("type"))
                {
                    case "ping": await SendAsync(Wire.Object(("type", "pong"))); break;
                    case "pong": break;
                    case "capabilities":
                        capabilities = Wire.Capabilities(message["capabilities"]);
                        host.PruneState(this); host.NotifyChanged(); break;
                    case "event":
                        var feature = message.Str("feature");
                        Wire.Require(feature.Length is > 0 and <= 64, "Invalid event feature");
                        var data = message.Data();
                        if (feature == ConnectionMetadata.Feature)
                        {
                            Wire.Require(ConnectionInfoNegotiated, "Connection updates were not negotiated");
                            host.ReceiveConnectionUpdate(this, data);
                            break;
                        }
                        // Newer phones and in-flight snapshots can report features that
                        // Windows does not support or that have just been disabled.
                        if (!UnityHost.PhoneFeatures.Contains(feature) || !Allows(feature, true) ||
                            feature == "media" && data.Str("kind") == "artwork" && !Allows("media_artwork"))
                        {
                            if (!reportedIgnoredEvent && feature.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
                            {
                                host.Report($"{Kind} · ignored event for unavailable feature: {feature}");
                                reportedIgnoredEvent = true;
                            }
                            break;
                        }
                        if (feature == "files") Files.Receive(data);
                        else { EventValidation.Validate(feature, data); host.UpdateState(this, feature, data); }
                        break;
                    case "auth_response":
                        Wire.Text(message.ToJsonString(), Wire.MaxText);
                        host.OnAuthResponse(this, message);
                        break;
                    case "result":
                        var id = message.Str("id"); Wire.Require(Wire.IsHex(id, 32), "Invalid result ID");
                        // Phone's bounded Binder API includes photos and vCards up to
                        // 240 KiB. Only an outstanding known Phone request gets this budget.
                        Wire.Text(message.ToJsonString(), phoneReplies.ContainsKey(id) ? 256 * 1024 : Wire.MaxText); Wire.Text(message.Str("error"), 512);
                        host.OnOperationResult(this, id, message.Bool("ok"), message.Str("error"));
                        if (pending.TryRemove(id, out var completion))
                        {
                            if (message.Bool("ok")) completion.TrySetResult((JsonObject)message.Data().DeepClone());
                            else completion.TrySetException(new IOException(message.Str("error", "Phone operation failed")));
                        }
                        break;
                    case "request": DispatchRequest(message); break;
                    default: throw new InvalidDataException("Unexpected session message");
                }
            }
        }
        finally { Dispose(); await heartbeat; }
    }
    private void DispatchRequest(JsonObject message)
    {
        var id = message.Str("id"); var feature = message.Str("feature");
        Wire.Require(Wire.IsHex(id, 32) && feature is "lock" or "screen" or "desktop_media" or "sound" or "audio" or "scrcpy" or "peripherals", "Invalid desktop request");
        Wire.Text(message.ToJsonString(), Wire.MaxText);
        var fingerprint = message.ToJsonString();
        if (requests.TryGetValue(id, out var previous))
        {
            Wire.Require(previous.Fingerprint == fingerprint, "Replay changed contents");
            _ = ReplyAsync(id, previous.Reply); return;
        }
        Wire.Require(requests.Count(x => !x.Value.Reply.IsCompleted) < 8, "Too many desktop requests");
        if (requests.Count >= 256) foreach (var old in requests.Where(x => x.Value.Reply.IsCompleted).Take(128)) requests.TryRemove(old.Key, out _);
        var task = HandleRequestAsync(message);
        requests[id] = (fingerprint, task); _ = ReplyAsync(id, task);
    }
    private async Task<JsonObject> HandleRequestAsync(JsonObject message)
    {
        try
        {
            var feature = message.Str("feature");
            Wire.Require(Allows(feature) && host.DesktopCapabilities(DeviceId).Any(c => c.Str("id") == feature && c.Str("status") == "available"), "Enable this computer feature in Settings");
            var result = await host.RequestHandler(this, message.Str("id"), feature, message.Str("action"), message.Data());
            return Wire.Object(("ok", true), ("data", result), ("error", ""));
        }
        catch (Exception e) { return Wire.Object(("ok", false), ("data", new JsonObject()), ("error", e.Message.Length > 512 ? e.Message[..512] : e.Message)); }
    }
    private async Task ReplyAsync(string id, Task<JsonObject> task)
    {
        try { var reply = (JsonObject)(await task).DeepClone(); reply["type"] = "result"; reply["id"] = id; await SendAsync(reply); }
        catch (Exception) { /* session shutdown cancels outstanding replies */ }
    }
    private async Task HeartbeatAsync()
    {
        try { using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Kind == "bluetooth" ? 10 : 30)); while (await timer.WaitForNextTickAsync(Token)) await SendAsync(Wire.Object(("type", "ping"))); }
        catch (Exception) { Dispose(); }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        life.Cancel(); stream.Dispose(); Files.Dispose();
        foreach (var p in pending.Values) p.TrySetException(new IOException("The original connection disconnected; retry the operation"));
        pending.Clear();
        phoneReplies.Clear();
    }
}
