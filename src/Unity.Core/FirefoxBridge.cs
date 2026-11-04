using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Unity.Core;

public static class NativeMessages
{
    public static async Task<JsonObject> ReadAsync(Stream source, CancellationToken ct)
    {
        var header = new byte[4]; await source.ReadExactlyAsync(header, ct);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header); Wire.Require(size is > 0 and <= Wire.MaxFrame, "Invalid native message size");
        var data = new byte[size]; await source.ReadExactlyAsync(data, ct);
        return JsonNode.Parse(new UTF8Encoding(false, true).GetString(data), documentOptions: new() { MaxDepth = 24 }) as JsonObject ?? throw new InvalidDataException("Expected native message object");
    }
    public static async Task WriteAsync(Stream target, JsonObject message, CancellationToken ct)
    {
        var data = Encoding.UTF8.GetBytes(message.ToJsonString()); Wire.Require(data.Length is > 0 and <= Wire.MaxFrame, "Native message too large");
        var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
        await target.WriteAsync(header, ct); await target.WriteAsync(data, ct); await target.FlushAsync(ct);
    }
}

public sealed class FirefoxBridge : IAsyncDisposable
{
    private sealed class Profile
    {
        public JsonObject Summary = new(), Result = new();
        public Channel<JsonObject> Outgoing = Channel.CreateBounded<JsonObject>(8);
    }
    private readonly string root;
    private readonly object gate = new();
    private readonly Dictionary<string, Profile> profiles = [];
    private readonly CancellationTokenSource life = new();
    private readonly ConcurrentDictionary<string, Task> clients = [];
    private Task? listener;
    public event Action? Changed;
    public bool Enabled { get; private set; }
    public static string PipeName(string root) => "UnityFirefox-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())))[..24];
    public FirefoxBridge(string root)
    {
        this.root = root;
        var config = Path.Combine(root, "firefox.json");
        Enabled = File.Exists(config) && (JsonNode.Parse(File.ReadAllText(config))?.Bool("enabled") ?? false);
    }
    public void Start() { listener ??= ListenAsync(); }
    public JsonObject Status() { lock (gate) return Wire.Object(("enabled", Enabled), ("profiles", new JsonArray(profiles.Select(p => (JsonNode)Wire.Object(("id", p.Key), ("summary", p.Value.Summary), ("last_result", p.Value.Result))).ToArray()))); }
    public void SetEnabled(bool enabled)
    {
        lock (gate)
        {
            File.WriteAllText(Path.Combine(root, "firefox.json.tmp"), Wire.Object(("enabled", enabled)).ToJsonString());
            File.Move(Path.Combine(root, "firefox.json.tmp"), Path.Combine(root, "firefox.json"), true); Enabled = enabled;
            foreach (var p in profiles.Values) { p.Summary = new(); p.Result = new(); p.Outgoing.Writer.TryWrite(Hello()); }
        }
        Changed?.Invoke();
    }
    private JsonObject Hello() => Wire.Object(("type", "hello"), ("version", 1), ("enabled", Enabled));
    public void Restore(string profile, string context = "")
    {
        lock (gate)
        {
            Wire.Require(Enabled && profiles.TryGetValue(profile, out _), "Firefox profile disconnected or integration disabled");
            var p = profiles[profile];
            Wire.Require(context == "" || p.Summary["contexts"] is JsonArray contexts && contexts.Any(c => c.Str("id") == context && !c.Bool("closed")), "Unknown or closed Firefox page");
            var id = Guid.NewGuid().ToString();
            Wire.Require(p.Outgoing.Writer.TryWrite(Wire.Object(("type", "restore"), ("commandId", id), ("contextId", context))), "Firefox command queue is full");
            p.Result = Wire.Object(("commandId", id), ("ok", true), ("note", "Waiting for Firefox"));
        }
        Changed?.Invoke();
    }
    private async Task ListenAsync()
    {
        while (!life.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(PipeName(root), PipeDirection.InOut, 5, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(life.Token);
                if (clients.Count >= 4) { pipe.Dispose(); continue; }
                var id = Wire.Id(); var run = ServeAsync(pipe); clients[id] = run;
                _ = run.ContinueWith(_ => clients.TryRemove(id, out var ignored), TaskScheduler.Default);
            }
            catch (Exception) when (life.IsCancellationRequested) { pipe.Dispose(); break; }
        }
    }
    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        string id = ""; Profile? profile = null;
        using (pipe)
        using (var ct = CancellationTokenSource.CreateLinkedTokenSource(life.Token))
        {
            Task? writer = null;
            try
            {
                var hello = await NativeMessages.ReadAsync(pipe, ct.Token).WaitAsync(TimeSpan.FromSeconds(10), ct.Token);
                id = hello.Str("profileId"); Wire.Require(ValidId(id) && hello.Str("type") == "hello" && hello.Num("version") == 1, "Invalid Firefox hello");
                lock (gate) { Wire.Require(!profiles.ContainsKey(id), "Firefox profile already connected"); profiles[id] = profile = new(); profile.Outgoing.Writer.TryWrite(Hello()); }
                Changed?.Invoke();
                writer = Task.Run(async () => { try { await foreach (var message in profile.Outgoing.Reader.ReadAllAsync(ct.Token)) await NativeMessages.WriteAsync(pipe, message, ct.Token).WaitAsync(TimeSpan.FromSeconds(5), ct.Token); } finally { ct.Cancel(); pipe.Dispose(); } });
                while (!ct.IsCancellationRequested)
                {
                    var message = await NativeMessages.ReadAsync(pipe, ct.Token).WaitAsync(TimeSpan.FromSeconds(90), ct.Token);
                    lock (gate)
                    {
                        switch (message.Str("type"))
                        {
                            case "sync":
                                if (Enabled) { var summary = message["summary"] as JsonObject ?? throw new InvalidDataException("Missing Firefox summary"); ValidateSummary(summary); profile.Summary = (JsonObject)summary.DeepClone(); Send(Wire.Object(("type", "synced"), ("sequence", message["sequence"]))); }
                                else Send(Hello()); break;
                            case "ping": Send(Wire.Object(("type", "pong"))); break;
                            case "result":
                                if (Enabled && message.Str("commandId") == profile.Result.Str("commandId")) { Wire.Text(message.Str("note"), 512); profile.Result = Wire.Object(("commandId", message.Str("commandId")), ("ok", message.Bool("ok")), ("note", message.Str("note"))); } break;
                            default: throw new InvalidDataException("Invalid Firefox message");
                        }
                    }
                    Changed?.Invoke();
                }
                void Send(JsonObject message) => Wire.Require(profile.Outgoing.Writer.TryWrite(message), "Firefox reply queue is full");
            }
            catch (Exception) { /* Disconnect clears private summaries; browser can reconnect. */ }
            finally
            {
                ct.Cancel(); pipe.Dispose(); if (writer != null) try { await writer; } catch { }
                lock (gate) if (profile != null && profiles.GetValueOrDefault(id) == profile) profiles.Remove(id);
                Changed?.Invoke();
            }
        }
    }
    private static bool ValidId(string id) => id.Length is > 0 and <= 160 && id.All(c => char.IsAsciiLetterOrDigit(c) || ":_-".Contains(c));
    public static void ValidateSummary(JsonObject summary)
    {
        static void Fields(JsonObject obj, params string[] allowed) => Wire.Require(obj.All(p => allowed.Contains(p.Key)), "Unexpected Firefox private data field");
        Fields(summary, "contexts", "activeId", "tracking", "restoreState");
        _ = summary.Bool("tracking"); Wire.Text(summary.Str("restoreState"), 40);
        Wire.Require(summary["contexts"] is JsonArray { Count: <= 100 }, "Invalid Firefox contexts");
        var ids = new HashSet<string>();
        foreach (var context in (JsonArray)summary["contexts"]!)
        {
            var c = context as JsonObject ?? throw new InvalidDataException("Invalid Firefox page");
            Fields(c, "id", "url", "closed", "updatedAt", "formCount", "scrollProgress", "media");
            Wire.Require(ValidId(c.Str("id")) && ids.Add(c.Str("id")) && Wire.SafeUrl(c.Str("url")) && c.Str("url").Length <= 4096 && c.Num("updatedAt", -1) >= 0 && c.Num("formCount", -1) is >= 0 and <= 40, "Invalid Firefox page");
            _ = c.Bool("closed");
            if (c["scrollProgress"] != null) { var n = c["scrollProgress"]!.GetValue<double>(); Wire.Require(double.IsFinite(n) && n is >= 0 and <= 1, "Invalid reading progress"); }
            Wire.Require(c["media"] is JsonArray { Count: <= 16 }, "Invalid Firefox media");
            foreach (var media in (JsonArray)c["media"]!)
            {
                var m = media as JsonObject ?? throw new InvalidDataException("Invalid Firefox media"); Fields(m, "kind", "time");
                var time = m["time"]!.GetValue<double>(); Wire.Require(m.Str("kind") is "audio" or "video" && double.IsFinite(time) && time is >= 0 and <= 8640000, "Invalid Firefox media position");
            }
        }
        Wire.Require(summary["activeId"] == null || ids.Contains(summary.Str("activeId")), "Invalid active Firefox page");
    }
    public async ValueTask DisposeAsync() { life.Cancel(); if (listener != null) try { await listener; } catch { } try { await Task.WhenAll(clients.Values); } catch { } life.Dispose(); }
}
