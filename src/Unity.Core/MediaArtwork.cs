using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Unity.Core;

public static class MediaArtwork
{
    public const int MaxBytes = 192 * 1024, MaxEdge = 1024;
    public static byte[] Decode(JsonObject image)
    {
        Wire.Require(image.Str("mime") == "image/jpeg", "Invalid cover MIME type");
        Wire.Text(image.Str("data"), MaxBytes / 3 * 4);
        var bytes = Convert.FromBase64String(image.Str("data"));
        var (w, h) = Wire.Jpeg(bytes, MaxEdge, MaxEdge * MaxEdge, MaxBytes);
        Wire.Require(image.Num("width") == w && image.Num("height") == h, "Cover dimensions mismatch");
        return bytes;
    }
    public static void ValidateEvent(JsonObject data)
    {
        Wire.Require(data.Str("kind") == "artwork" && data.Str("origin") == "phone" && Wire.IsHex(data.Str("session"), 32), "Invalid cover origin/session");
        Wire.Text(data.Str("track_id"), 512);
        Wire.Require(data.Str("track_id").Length > 0 && Wire.IsHex(data.Str("artwork_id"), 64), "Missing cover identity");
        Wire.Require(data["artwork"] is JsonObject, "Missing cover");
        var bytes = Decode((JsonObject)data["artwork"]!);
        Wire.Require(Convert.ToHexStringLower(SHA256.HashData(bytes)) == data.Str("artwork_id"), "Cover digest mismatch");
    }
    // Small snapshots remain compatible with old companions. Full covers travel
    // independently on the preferred bulk link and are never copied into snapshots.
    public static JsonObject Snapshot(JsonObject full)
    {
        var small = (JsonObject)full.DeepClone();
        foreach (var player in (small["players"] as JsonArray ?? new()).OfType<JsonObject>())
        {
            player["artwork"] = player["inline_artwork"]?.DeepClone();
            player.Remove("inline_artwork");
            // Android treats presence as a hash assertion, including JSON null.
            // A player without a loaded cover must omit this optional field.
            if (player["artwork_id"] is null || player.Str("artwork_id").Length == 0) player.Remove("artwork_id");
        }
        // Android's metadata receiver has a 64,000-byte budget independent of
        // the larger transport frame. Keep full covers on their side messages.
        const int budget = 60 * 1024;
        bool Oversize() => System.Text.Encoding.UTF8.GetByteCount(small.ToJsonString()) > budget;
        if (small["players"] is JsonArray players && Oversize())
        {
            foreach (var player in players.OfType<JsonObject>().Reverse())
            {
                player.Remove("artwork");
                if (!Oversize()) break;
            }
            while (players.Count > 0 && Oversize()) players.RemoveAt(players.Count - 1);
        }
        return small;
    }
}

internal sealed class PhoneArtworkCache
{
    private readonly Dictionary<(string Session, string Track, string Hash), JsonObject> images = [];
    public void Add(JsonObject data)
    {
        var key = (data.Str("session"), data.Str("track_id"), data.Str("artwork_id"));
        images.Remove(key); images.Add(key, (JsonObject)data["artwork"]!.DeepClone());
        while (images.Count > 32) images.Remove(images.First().Key);
    }
    public void Apply(JsonObject media)
    {
        foreach (var player in (media["players"] as JsonArray ?? new()).OfType<JsonObject>())
            if (images.TryGetValue((player.Str("session"), player.Str("track_id"), player.Str("artwork_id")), out var image)) player["artwork"] = image.DeepClone();
    }
}
