using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Unity.Core;

public static class ScrcpyBootstrap
{
    public const string Version = "5.0.1", ServerHash = "764eb6f79811d5211fe9df341120882ba9994c7a61b897d7bf3fb662e53bc536";
    public static JsonObject Validate(string[] args, bool control)
    {
        string[] prefix = ["shell", "CLASSPATH=/data/local/tmp/scrcpy-server.jar", "app_process", "/", "com.genymobile.scrcpy.Server", Version];
        Wire.Require(args.Length > prefix.Length && args.Take(prefix.Length).SequenceEqual(prefix), "Only the pinned scrcpy server may be started");
        var options = args.Skip(prefix.Length).Select(s => s.Split('=', 2)).ToArray();
        Wire.Require(options.All(p => p.Length == 2) && options.Select(p => p[0]).Distinct().Count() == options.Length, "Invalid scrcpy options");
        var values = options.ToDictionary(p => p[0], p => p[1]);
        var scid = values.GetValueOrDefault("scid", "");
        Wire.Require(Regex.IsMatch(scid, "^[0-7][0-9a-f]{7}$") && values.GetValueOrDefault("audio") == "false" && values.GetValueOrDefault("tunnel_forward") == "true" &&
            values.GetValueOrDefault("control", "true") == (control ? "true" : "false"), "Unexpected scrcpy session options");
        return Wire.Object(("type", "start"), ("version", Version), ("scid", scid));
    }
}
