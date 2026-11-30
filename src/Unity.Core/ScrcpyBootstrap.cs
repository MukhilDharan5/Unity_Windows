using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Unity.Core;

public static class ScrcpyBootstrap
{
    public const string Version = "5.0.1", ServerHash = "764eb6f79811d5211fe9df341120882ba9994c7a61b897d7bf3fb662e53bc536";
    private static readonly HashSet<string> AllowedDisplays = ["1920x1080/160", "960x1280/160", "1080x1920/420"];
    public static JsonObject Validate(string[] args, bool control)
    {
        string[] prefix = ["shell", "CLASSPATH=/data/local/tmp/scrcpy-server.jar", "app_process", "/", "com.genymobile.scrcpy.Server", Version];
        Wire.Require(args.Length > prefix.Length && args.Take(prefix.Length).SequenceEqual(prefix), "Only the pinned scrcpy server may be started");
        var options = args.Skip(prefix.Length).Select(s => s.Split('=', 2)).ToArray();
        Wire.Require(options.All(p => p.Length == 2) && options.Select(p => p[0]).Distinct().Count() == options.Length, "Invalid scrcpy options");
        var values = options.ToDictionary(p => p[0], p => p[1]);
        foreach (var key in values.Keys)
            Wire.Require(key is "scid" or "audio" or "tunnel_forward" or "control" or "new_display" or "flex_display" or "display_ime_policy" or "vd_destroy_content" or "power_off_on_close" or "stay_awake", "Unexpected scrcpy option");
        var scid = values.GetValueOrDefault("scid", "");
        Wire.Require(Regex.IsMatch(scid, "^[0-7][0-9a-f]{7}$") && values.GetValueOrDefault("audio") == "false" && values.GetValueOrDefault("tunnel_forward") == "true" &&
            values.GetValueOrDefault("control", "true") == (control ? "true" : "false"), "Unexpected scrcpy session options");
        if (values.TryGetValue("new_display", out var display)) Wire.Require(AllowedDisplays.Contains(display), "Unsupported scrcpy virtual display resolution");
        if (values.TryGetValue("flex_display", out var flex)) Wire.Require(flex is "true" or "false", "Invalid scrcpy flex_display flag");
        if (values.TryGetValue("display_ime_policy", out var ime)) Wire.Require(ime is "hide" or "local", "Invalid scrcpy IME policy");
        if (values.TryGetValue("vd_destroy_content", out var vdc)) Wire.Require(vdc is "true" or "false", "Invalid scrcpy vd_destroy_content flag");
        if (values.TryGetValue("power_off_on_close", out var off)) Wire.Require(off is "true" or "false", "Invalid scrcpy power_off_on_close flag");
        if (values.TryGetValue("stay_awake", out var awake)) Wire.Require(awake is "true" or "false", "Invalid scrcpy stay_awake flag");
        return Wire.Object(("type", "start"), ("version", Version), ("scid", scid), ("new_display", display ?? ""), ("flex_display", values.GetValueOrDefault("flex_display") == "true"));
    }
}
