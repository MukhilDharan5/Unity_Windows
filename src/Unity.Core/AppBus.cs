using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Unity.Core;

/// <summary>Bounded local application-to-application message and RPC bus (16 KiB payload, 16 inbox, 64 pending calls).</summary>
public sealed class AppBus
{
    public const int MaxApps = 32;
    public const int MaxPayloadBytes = 16 * 1024;
    public const int MaxInboxPerApp = 16;
    public const int MaxPendingCommands = 64;
    public static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(10);

    private sealed class AppRegistration(string appId, string name)
    {
        public string AppId { get; } = appId;
        public string Name { get; set; } = name;
        public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
        public Queue<JsonObject> Inbox { get; } = new();
    }

    private readonly object gate = new();
    private readonly Dictionary<string, AppRegistration> apps = [];
    private readonly ConcurrentDictionary<string, (string Caller, string Target, TaskCompletionSource<JsonObject> Waiter)> pendingCalls = [];

    public static bool ValidAppId(string id) =>
        id.Length is >= 2 and <= 128 &&
        id.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '-' or '_');

    public JsonObject Register(string appId, string name = "")
    {
        Wire.Require(ValidAppId(appId), "Invalid application ID");
        Wire.Text(name, 128);
        lock (gate)
        {
            if (apps.TryGetValue(appId, out var existing))
            {
                if (name.Length > 0) existing.Name = name;
                existing.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                Wire.Require(apps.Count < MaxApps, "Too many local AppBus registrations");
                apps[appId] = new AppRegistration(appId, name.Length > 0 ? name : appId);
            }
        }
        return Wire.Object(("registered", appId));
    }

    public JsonObject Unregister(string appId)
    {
        Wire.Require(ValidAppId(appId), "Invalid application ID");
        lock (gate)
        {
            if (!apps.Remove(appId)) return Wire.Object(("unregistered", appId), ("removed", false));
        }
        foreach (var kv in pendingCalls.Where(p => p.Value.Target == appId || p.Value.Caller == appId).ToArray())
        {
            if (pendingCalls.TryRemove(kv.Key, out var entry))
                entry.Waiter.TrySetException(new IOException("Target AppBus client unregistered"));
        }
        return Wire.Object(("unregistered", appId), ("removed", true));
    }

    public JsonObject List()
    {
        lock (gate)
        {
            return Wire.Object(("apps", new JsonArray(apps.Values.Select(a =>
                (JsonNode)Wire.Object(("id", a.AppId), ("name", a.Name), ("queued", a.Inbox.Count))).ToArray())));
        }
    }

    public JsonObject SendInfo(string fromApp, string targetApp, JsonObject payload)
    {
        Wire.Require(ValidAppId(fromApp) && ValidAppId(targetApp), "Invalid application ID");
        Wire.Text(payload.ToJsonString(), MaxPayloadBytes);
        var message = Wire.Object(
            ("kind", "info"),
            ("id", Wire.Id()),
            ("from", fromApp),
            ("to", targetApp),
            ("timestamp_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            ("payload", payload));
        Enqueue(targetApp, message);
        return Wire.Object(("delivered", true), ("id", message.Str("id")));
    }

    public async Task<JsonObject> CallAsync(string fromApp, string targetApp, string action, JsonObject? payload = null, CancellationToken ct = default)
    {
        Wire.Require(ValidAppId(fromApp) && ValidAppId(targetApp), "Invalid application ID");
        Wire.Require(action.Length is > 0 and <= 64, "Invalid AppBus action");
        var body = payload ?? new JsonObject();
        Wire.Text(body.ToJsonString(), MaxPayloadBytes);
        Wire.Require(pendingCalls.Count < MaxPendingCommands, "Too many pending AppBus calls");

        var callId = Wire.Id();
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        Wire.Require(pendingCalls.TryAdd(callId, (fromApp, targetApp, tcs)), "Duplicate AppBus call ID");
        try
        {
            Enqueue(targetApp, Wire.Object(
                ("kind", "call"),
                ("call_id", callId),
                ("from", fromApp),
                ("to", targetApp),
                ("action", action),
                ("timestamp_ms", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
                ("payload", body)));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(CallTimeout);
            return await tcs.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            pendingCalls.TryRemove(callId, out _);
        }
    }

    public JsonObject Receive(string appId, int limit = MaxInboxPerApp)
    {
        Wire.Require(ValidAppId(appId), "Invalid application ID");
        limit = Math.Clamp(limit, 1, MaxInboxPerApp);
        var items = new JsonArray();
        lock (gate)
        {
            Wire.Require(apps.TryGetValue(appId, out var app), "Register this AppBus application ID first");
            while (items.Count < limit && app!.Inbox.Count > 0) items.Add(app.Inbox.Dequeue());
        }
        return Wire.Object(("messages", items));
    }

    public JsonObject Reply(string callId, bool ok, JsonObject? payload = null, string error = "")
    {
        Wire.Require(Wire.IsHex(callId, 32), "Invalid AppBus call ID");
        var body = payload ?? new JsonObject();
        Wire.Text(body.ToJsonString(), MaxPayloadBytes);
        Wire.Text(error, 512);
        Wire.Require(pendingCalls.TryRemove(callId, out var entry), "Unknown or expired AppBus call ID");
        if (ok) entry.Waiter.TrySetResult(body);
        else entry.Waiter.TrySetException(new IOException(error.Length > 0 ? error : "AppBus call failed"));
        return Wire.Object(("replied", true), ("call_id", callId));
    }

    private void Enqueue(string targetApp, JsonObject message)
    {
        lock (gate)
        {
            Wire.Require(apps.TryGetValue(targetApp, out var target), "Target AppBus application is not registered");
            while (target!.Inbox.Count >= MaxInboxPerApp) target.Inbox.Dequeue();
            target.Inbox.Enqueue(message);
        }
    }
}
