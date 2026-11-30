using System.Text.Json.Nodes;

namespace Unity.Core;

public static class EventValidation
{
    public static void Validate(string feature, JsonObject data)
    {
        if (feature == "media" && data.Str("kind") == "artwork") { MediaArtwork.ValidateEvent(data); return; }
        Wire.Text(data.ToJsonString(), Wire.MaxText);
        switch (feature)
        {
            case "phone_connectivity":
                foreach (var key in new[] { "hotspot_enabled", "bluetooth_enabled" })
                    Wire.Require(data.ContainsKey(key) && (data[key] is null || data[key] is JsonValue radio && radio.TryGetValue<bool>(out _)), "Invalid phone radio state");
                Wire.Require(data["complete"] is JsonValue complete && complete.TryGetValue<bool>(out _), "Missing Bluetooth coverage flag");
                Wire.Require(data.Str("bluetooth_status") is "available" or "partial" or "off" or "permission_required" or "unsupported" or "unavailable" or "disabled", "Invalid Bluetooth status");
                Wire.Text(data.Str("reason"), 512);
                Wire.Require(data["devices"] is JsonArray, "Missing phone Bluetooth devices");
                var devices = (JsonArray)data["devices"]!;
                Wire.Require(devices.Count <= 64 && (devices.Count == 0 || data.Bool("bluetooth_enabled") && data.Str("bluetooth_status") is "available" or "partial"), "Invalid connected Bluetooth devices");
                var addresses = new HashSet<string>();
                foreach (var device in devices)
                {
                    var address = device.Str("address");
                    Wire.Require(address.Length == 17 && address == address.ToUpperInvariant() && address.Where((_, index) => index % 3 == 2).All(c => c == ':') && address.Where((_, index) => index % 3 != 2).All(Uri.IsHexDigit) && addresses.Add(address), "Invalid or duplicate Bluetooth address");
                    Wire.Text(device.Str("name"), 256);
                    Wire.Require(device?["profiles"] is JsonArray profiles && profiles.Count <= 8 && profiles.All(p => p?.GetValue<string>() is "ACL" or "Audio" or "Calls" or "Hearing aid" or "HID" or "LE Audio" or "BLE" or "Unity"), "Invalid Bluetooth profiles");
                }
                break;
            case "battery":
                Wire.Require(data.Num("level", -1) is >= 0 and <= 100 && data["charging"] is JsonValue, "Invalid battery"); _ = data.Bool("charging");
                foreach (var (field, min, max) in new (string, double, double)[] { ("voltage_v", 1, 10), ("current_ma", -20000, 20000), ("power_w", -200, 200), ("remaining_seconds", 0, 2592000) })
                    if (data[field] is { } value) { var number = value.GetValue<double>(); Wire.Require(double.IsFinite(number) && number >= min && number <= max, "Invalid battery telemetry"); }
                break;
            case "network":
                Wire.Require(data.Str("kind") is "wifi" or "cellular" or "ethernet" or "none" or "other", "Invalid network kind");
                if (data["signal"] != null) Wire.Require(data.Num("signal") is >= 0 and <= 4, "Invalid network signal");
                Wire.Text(data.Str("operator"), 512); _ = data.Bool("internet"); break;
            case "urls": Wire.Require(Wire.SafeUrl(data.Str("url")), "Invalid web address"); break;
            case "clipboard": Wire.Text(data.Str("text"), Wire.MaxText - 256); break;
            case "find": Wire.Require(data.Str("state") is "ringing" or "stopped", "Invalid find state"); break;
            case "sound":
                Wire.Require(data.Str("origin") == "phone" && data.Num("volume", -1) is >= 0 and <= 100, "Invalid phone sound");
                _ = data.Bool("available"); _ = data.Bool("muted"); Wire.Text(data.Str("name"), 512); Wire.Text(data.Str("error"), 512);
                if (data["media_output"] is JsonObject output)
                {
                    _ = output.Bool("available"); Wire.Text(output.Str("error"), 512);
                    Wire.Require(output.Str("selected").Length == 0 || Wire.IsHex(output.Str("selected"), 32), "Invalid selected phone output");
                    Wire.Require(output["routes"] is JsonArray { Count: <= 64 }, "Invalid phone media outputs");
                    var routeIds = new HashSet<string>();
                    foreach (var route in (JsonArray)output["routes"]!)
                    { Wire.Require(Wire.IsHex(route.Str("id"), 32) && routeIds.Add(route.Str("id")), "Invalid phone output identity"); Wire.Text(route.Str("name"), 512); _ = route.Bool("selected"); }
                }
                break;
            case "media":
                Wire.Require(data.Str("origin", "phone") == "phone", "Media origin must be phone");
                if (data["players"] is JsonArray players)
                {
                    Wire.Require(players.Count <= 16, "Too many media players"); var ids = new HashSet<string>();
                    foreach (var p in players)
                    {
                        Wire.Require(p != null && p.Str("origin") == "phone" && Wire.IsHex(p.Str("session"), 32) && ids.Add(p.Str("session")), "Invalid player session");
                        foreach (var key in new[] { "title", "artist", "album", "app_name", "package" }) Wire.Text(p.Str(key), 512);
                        Wire.Text(p.Str("track_id"), 512);
                        Wire.Require(p!["artwork_id"] == null || Wire.IsHex(p.Str("artwork_id"), 64), "Invalid cover reference");
                        Wire.Require(p.Num("position") is >= 0 and <= 86400000 && p.Num("duration") is >= 0 and <= 86400000, "Invalid player time");
                        if (p!["artwork"] is JsonObject art) Wire.Preview(art);
                    }
                }
                break;
            case "notifications":
                Wire.Text(data.Str("id"), 512); Wire.Require(data.Str("id").Length > 0, "Missing notification ID");
                foreach (var key in new[] { "title", "text", "app", "app_name", "package", "sms_id" }) Wire.Text(data.Str(key), key == "text" ? 16384 : 1024);
                if (data["received_at"] != null) Wire.Require(data.Num("received_at") >= 0, "Invalid notification timestamp");
                Wire.Require(data["actions"] is not JsonArray actions || actions.Count <= 16, "Too many notification actions");
                break;
            case "call_control":
                if (data["calls"] is JsonArray calls) { Wire.Require(calls.Count <= 32, "Too many calls"); foreach (var c in calls) Wire.Require(c != null && Wire.IsHex(c.Str("id"), 32), "Invalid call ID"); }
                break;
            case "continuity":
                Wire.Require(data.Str("id").Length is > 0 and <= 256, "Invalid continuity identifier");
                Wire.Text(data.Str("package"), 256);
                Wire.Text(data.Str("name"), 256);
                Wire.Text(data.Str("title"), 512);
                if (data.Str("url").Length > 0) Wire.Require(Wire.SafeUrl(data.Str("url")), "Invalid continuity URL");
                break;
            case "peripherals":
                Wire.Require(data.Str("origin", "phone") == "phone", "Peripheral event origin must be phone");
                if (data["revision"] != null) Wire.Require(data.Num("revision") >= 0, "Invalid peripheral revision");
                if (data["devices"] is JsonArray peripheralDevices)
                {
                    Wire.Require(peripheralDevices.Count <= 64, "Too many phone peripherals");
                    foreach (var dev in peripheralDevices)
                    {
                        var obj = dev as JsonObject ?? throw new InvalidDataException("Invalid peripheral entry");
                        Wire.Text(obj.Str("id"), 256);
                        Wire.Text(obj.Str("name"), 256);
                        Wire.Text(obj.Str("address"), 64);
                        Wire.Text(obj.Str("kind"), 64);
                        Wire.Text(obj.Str("headset_mode"), 64);
                    }
                }
                break;
            case "health":
                if (data["origin"] != null) Wire.Require(data.Str("origin") == "phone", "Health event origin must be phone");
                if (data["records"] is JsonArray healthRecords) Wire.Require(healthRecords.Count <= 128, "Too many health records");
                break;
            case "wellbeing":
                if (data["origin"] != null) Wire.Require(data.Str("origin") == "phone", "WellBeing event origin must be phone");
                if (data["date"] != null) Wire.Text(data.Str("date"), 32);
                if (data["apps"] is JsonArray wbApps)
                {
                    Wire.Require(wbApps.Count <= 128, "Too many wellbeing apps");
                    foreach (var entry in wbApps)
                    {
                        var appObj = entry as JsonObject ?? throw new InvalidDataException("Invalid wellbeing app");
                        Wire.Text(appObj.Str("package"), 256);
                        Wire.Text(appObj.Str("name"), 256);
                        if (appObj["intervals"] is JsonArray intervals) Wire.Require(intervals.Count <= 512, "Too many wellbeing intervals");
                    }
                }
                break;
            case "apps":
                Wire.Text(data.Str("status"), 64);
                break;
        }
    }
}
