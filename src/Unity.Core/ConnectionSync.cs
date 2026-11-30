using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Unity.Core;

/// <summary>Durable, acknowledged connection metadata and TLS identity history across reconnects.</summary>
public sealed class ConnectionMetadata
{
    public const string Feature = "_connection";
    private sealed record Persisted(long revision, JsonObject? snapshot, List<string> identities);

    private readonly object gate = new();
    private readonly string path;
    private long revision;
    private JsonObject? snapshot;
    private readonly List<string> identities = [];

    public ConnectionMetadata(string root)
    {
        path = Path.Combine(Path.GetFullPath(root), "connection-metadata.json");
        if (!File.Exists(path)) return;
        var info = new FileInfo(path);
        Wire.Require(info.Length <= 32768, "Connection metadata is too large");
        var saved = JsonSerializer.Deserialize<Persisted>(File.ReadAllBytes(path)) ?? throw new InvalidDataException("Invalid connection metadata");
        Wire.Require(saved.revision >= 0 && saved.identities.Count <= 32 && saved.identities.All(p => Wire.IsHex(p, 64)), "Invalid connection metadata identity history");
        revision = saved.revision;
        snapshot = saved.snapshot;
        identities.AddRange(saved.identities);
    }

    public long Revision { get { lock (gate) return revision; } }

    public string[] Identities { get { lock (gate) return [.. identities]; } }

    public bool AcceptsIdentity(string fingerprint)
    {
        lock (gate) return identities.Contains(fingerprint, StringComparer.Ordinal);
    }

    public JsonObject UpdateSnapshot(JsonObject networkInfo, string tlsFingerprint, IEnumerable<string> bluetoothAddresses, string? phoneUpdateId = null)
    {
        Wire.Require(Wire.IsHex(tlsFingerprint, 64), "Missing or invalid TLS identity");
        var addresses = bluetoothAddresses
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a, StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToArray();

        var next = (JsonObject)networkInfo.DeepClone();
        next["tls_fingerprint"] = tlsFingerprint;
        next["bluetooth_addresses"] = new JsonArray(addresses.Select(a => (JsonNode)JsonValue.Create(a)!).ToArray());

        JsonObject payload;
        lock (gate)
        {
            if (revision == 0 || snapshot == null || !JsonNode.DeepEquals(snapshot, next))
            {
                if (!identities.Contains(tlsFingerprint, StringComparer.Ordinal))
                {
                    Wire.Require(identities.Count < 32, "TLS identity history is full");
                    identities.Add(tlsFingerprint);
                }
                Wire.Require(revision < long.MaxValue, "Connection revision exhausted");
                revision++;
                snapshot = next;
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Persisted(revision, snapshot, identities));
                File.WriteAllBytes(path + ".tmp", bytes);
                File.Move(path + ".tmp", path, true);
            }
            payload = (JsonObject)snapshot!.DeepClone();
            payload["kind"] = "snapshot";
            payload["revision"] = revision;
        }
        if (!string.IsNullOrEmpty(phoneUpdateId)) payload["phone_update"] = phoneUpdateId;
        return payload;
    }

    public static void ValidatePhoneUpdate(JsonObject data)
    {
        Wire.Text(data.ToJsonString(), 16384);
        Wire.Require(data.Num("version") == 1 && data.Str("origin") == "phone" && data.Str("kind") == "network_changed", "Invalid phone connection update");
        Wire.Require(Wire.IsHex(data.Str("update_id"), 32), "Invalid phone update identifier");
        var addresses = data["lan_addresses"] as JsonArray ?? throw new InvalidDataException("Missing phone addresses");
        Wire.Require(addresses.Count <= 16, "Too many phone addresses");
        foreach (var node in addresses)
        {
            var raw = node?.GetValue<string>() ?? "";
            Wire.Require(IPAddress.TryParse(raw, out var ip) && ip != null, "Invalid phone address");
            Wire.Require(!IPAddress.IsLoopback(ip!) && !ip!.Equals(IPAddress.Any) && !ip.Equals(IPAddress.IPv6Any) && !IsMulticast(ip), "Invalid phone address");
        }
    }

    private static bool IsMulticast(IPAddress ip) => ip.AddressFamily == AddressFamily.InterNetworkV6
        ? ip.IsIPv6Multicast
        : (ip.GetAddressBytes()[0] & 0xF0) == 0xE0;
}
