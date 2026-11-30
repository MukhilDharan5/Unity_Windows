using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Unity.Core;

public static class ScrcpyBootstrap
{
    public const string Version = "5.0.1", ServerHash = "764eb6f79811d5211fe9df341120882ba9994c7a61b897d7bf3fb662e53bc536";
    private static readonly HashSet<string> AllowedDisplays = ["1920x1080/160", "960x1280/160", "1080x1920/420"];
    private static readonly HashSet<string> AllowedKeys =
    [
        "scid", "log_level", "video_bit_rate", "audio", "max_size", "max_fps",
        "tunnel_forward", "clipboard_autosync", "cleanup", "control",
        "new_display", "flex_display", "display_ime_policy", "vd_destroy_content",
        "vd_system_decorations", "keep_active",
        "power_off_on_close", "stay_awake", "power_on", "send_frame_meta", "downsize_on_error"
    ];
    public static JsonObject Validate(string[] args, bool control)
    {
        string[] prefix = ["shell", "CLASSPATH=/data/local/tmp/scrcpy-server.jar", "app_process", "/", "com.genymobile.scrcpy.Server", Version];
        Wire.Require(args.Length > prefix.Length && args.Take(prefix.Length).SequenceEqual(prefix), "Only the pinned scrcpy server may be started");
        var options = args.Skip(prefix.Length).Select(s => s.Split('=', 2)).ToArray();
        Wire.Require(options.All(p => p.Length == 2) && options.Select(p => p[0]).Distinct().Count() == options.Length, "Invalid scrcpy options");
        var values = options.ToDictionary(p => p[0], p => p[1]);
        foreach (var key in values.Keys)
            Wire.Require(AllowedKeys.Contains(key), "Unexpected scrcpy option: " + key);
        var scid = values.GetValueOrDefault("scid", "");
        Wire.Require(Regex.IsMatch(scid, "^[0-7][0-9a-f]{7}$") && values.GetValueOrDefault("audio") == "false" && values.GetValueOrDefault("tunnel_forward") == "true" &&
            values.GetValueOrDefault("control", "true") == (control ? "true" : "false"), "Unexpected scrcpy session options");
        if (values.TryGetValue("log_level", out var lvl)) Wire.Require(lvl is "verbose" or "debug" or "info" or "warn" or "error", "Invalid scrcpy log level");
        foreach (var numKey in new[] { "video_bit_rate", "max_size", "max_fps" })
            if (values.TryGetValue(numKey, out var numVal)) Wire.Require(Regex.IsMatch(numVal, @"^\d{1,10}$"), $"Invalid scrcpy numeric option {numKey}");
        foreach (var boolKey in new[] { "clipboard_autosync", "cleanup", "flex_display", "vd_destroy_content", "vd_system_decorations", "keep_active", "power_off_on_close", "stay_awake", "power_on", "send_frame_meta", "downsize_on_error" })
            if (values.TryGetValue(boolKey, out var bVal)) Wire.Require(bVal is "true" or "false", $"Invalid scrcpy boolean option {boolKey}");
        if (values.TryGetValue("new_display", out var display)) Wire.Require(AllowedDisplays.Contains(display), "Unsupported scrcpy virtual display resolution");
        if (values.TryGetValue("display_ime_policy", out var ime)) Wire.Require(ime is "hide" or "local", "Invalid scrcpy IME policy");
        return Wire.Object(("type", "start"), ("version", Version), ("scid", scid), ("new_display", display ?? ""), ("flex_display", values.GetValueOrDefault("flex_display") == "true"));
    }
}
