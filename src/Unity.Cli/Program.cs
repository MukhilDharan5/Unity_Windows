using System.IO.Pipes;
using System.Text.Json.Nodes;
using Unity.Core;

try
{
    var arguments = args.ToList();
    var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnityWindows");
    var stateIndex = arguments.IndexOf("--state-dir");
    if (stateIndex >= 0)
    {
        Wire.Require(stateIndex + 1 < arguments.Count, "Missing --state-dir value");
        root = arguments[stateIndex + 1];
        arguments.RemoveRange(stateIndex, 2);
    }

    if (arguments.Count == 1 && arguments[0] == "identity")
    {
        Wire.Require(File.Exists(Path.Combine(root, "identity.dat")), "Launch Unity before inspecting its Windows identity");
        var identity = new IdentityStore(root);
        try
        {
            Console.WriteLine(Wire.Object(
                ("fingerprint", identity.Fingerprint),
                ("pairedPhones", new JsonArray(identity.Phones.Select(p => (JsonNode)Wire.Object(("name", p.Name), ("id", p.Id))).ToArray())))
                .ToJsonString(new() { WriteIndented = true }));
        }
        finally { identity.Certificate.Dispose(); }
        return 0;
    }

    if (arguments.Count > 0 && arguments[0] is "launch-phone" or "launch-messages" or "launch-unity" or "launch-apps" or "launch-gallery" or "launch-wellbeing" or "launch-devices")
    {
        var app = arguments[0]["launch-".Length..];
        var launch = Wire.Object(("app", app));
        foreach (var key in new[] { "device", "recipient" })
        {
            var index = arguments.IndexOf("--" + key);
            if (index >= 0 && index + 1 < arguments.Count) launch[key] = arguments[index + 1];
        }
        await CompanionActivation.SendAsync(root, launch);
        return 0;
    }

    if (arguments.Count == 0 || arguments[0] is "help" or "--help" or "-h")
    {
        Console.WriteLine("""
unityctl identity
unityctl launch-unity | launch-phone | launch-messages | launch-apps | launch-gallery | launch-wellbeing | launch-devices [--device ID] [--recipient NUMBER]
unityctl status | devices | list | discover | pairing [open] | pair DEVICE accept|reject | unpair DEVICE
unityctl feature DEVICE FEATURE on|off | bluetooth-control DEVICE on|off
unityctl snapshot DEVICE [FEATURE] | send DEVICE FILE | run DEVICE FEATURE ACTION [JSON]
unityctl phone-app DEVICE PACKAGE [--desktop] [--dex] [--resizable] [--screen-off]
unityctl mirror DEVICE [--desktop] [--dex] [--view-only] [--resizable] [--screen-off] [--display NAME]
unityctl unlock DEVICE | unlock-setup DEVICE [SECRET] | unlock-forget DEVICE
unityctl firefox [restore PROFILE CONTEXT]
unityctl auth-enroll DEVICE | auth-verify DEVICE [REASON] | auth-forget DEVICE
unityctl app-bus list | register APP [NAME] | unregister APP | send-info FROM TO [JSON] | call FROM TO ACTION [JSON] | receive APP | reply CALL_ID ok|fail [JSON|ERROR]
Enable local automation (and AppBus for app-bus) in Unity Settings first. Use --state-dir PATH for an isolated host.
""");
        return 0;
    }

    var request = BuildRequest(arguments);
    using var pipe = new NamedPipeClientStream(".", LocalApi.PipeName(root), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken.None);
    timeout.CancelAfter(TimeSpan.FromSeconds(120));
    await pipe.ConnectAsync(3000, timeout.Token);
    await Wire.WriteAsync(pipe, request, timeout.Token);
    var response = await Wire.ReadAsync(pipe, timeout.Token);
    if (!response.Bool("ok")) throw new IOException(response.Str("error"));
    Console.WriteLine(response["data"]!.ToJsonString(new() { WriteIndented = true }));
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine("Unity: " + e.Message);
    return 1;
}

static JsonObject BuildRequest(List<string> args)
{
    var cmd = args[0];
    var req = Wire.Object(("version", 1));
    switch (cmd)
    {
        case "status" when args.Count == 1:
            req["method"] = "status";
            return req;
        case "devices" or "list" when args.Count == 1:
            req["method"] = "devices";
            return req;
        case "discover" when args.Count == 1:
            req["method"] = "discover";
            return req;
        case "pairing" when args.Count is 1 or 2:
            req["method"] = "pairing";
            if (args.Count == 2)
            {
                Wire.Require(args[1] == "open", "Use 'unityctl pairing' or 'unityctl pairing open'");
                req["open"] = true;
            }
            return req;
        case "pair" when args.Count == 3 && args[2] is "accept" or "reject":
            req["method"] = "pair";
            req["device"] = args[1];
            req["approved"] = args[2] == "accept";
            return req;
        case "unpair" when args.Count == 2:
            req["method"] = "unpair";
            req["device"] = args[1];
            return req;
        case "feature" when args.Count == 4 && args[3] is "on" or "off":
            req["method"] = "feature";
            req["device"] = args[1];
            req["feature"] = args[2];
            req["enabled"] = args[3] == "on";
            return req;
        case "bluetooth-control" when args.Count == 3 && args[2] is "on" or "off":
            req["method"] = "bluetooth_control";
            req["device"] = args[1];
            req["enabled"] = args[2] == "on";
            return req;
        case "snapshot" when args.Count is 2 or 3:
            req["method"] = "snapshot";
            req["device"] = args[1];
            if (args.Count == 3) req["feature"] = args[2];
            return req;
        case "send" when args.Count == 3:
            req["method"] = "send";
            req["device"] = args[1];
            req["path"] = Path.GetFullPath(args[2]);
            return req;
        case "run" when args.Count is 4 or 5:
            req["method"] = "run";
            req["device"] = args[1];
            req["feature"] = args[2];
            req["action"] = args[3];
            req["data"] = args.Count == 5 ? JsonNode.Parse(args[4])!.AsObject() : new JsonObject();
            return req;
        case "phone-app" when args.Count >= 3:
            {
                req["method"] = "run";
                req["device"] = args[1];
                req["feature"] = "scrcpy";
                req["action"] = "start";
                var data = Wire.Object(("app", args[2]), ("control", true));
                for (var i = 3; i < args.Count; i++)
                {
                    switch (args[i])
                    {
                        case "--desktop": data["desktop"] = true; break;
                        case "--dex": data["desktop"] = true; data["desktop_mode"] = "samsung_dex"; break;
                        case "--resizable": data["resizable"] = true; break;
                        case "--screen-off": data["screen_off"] = true; break;
                        default: throw new ArgumentException("Unknown phone-app option: " + args[i]);
                    }
                }
                req["data"] = data;
                return req;
            }
        case "mirror" when args.Count >= 2:
            {
                req["method"] = "run";
                req["device"] = args[1];
                req["feature"] = "scrcpy";
                req["action"] = "start";
                var data = Wire.Object(("control", true));
                for (var i = 2; i < args.Count; i++)
                {
                    switch (args[i])
                    {
                        case "--desktop": data["desktop"] = true; break;
                        case "--dex": data["desktop"] = true; data["desktop_mode"] = "samsung_dex"; break;
                        case "--view-only": data["control"] = false; break;
                        case "--resizable": data["resizable"] = true; break;
                        case "--screen-off": data["screen_off"] = true; break;
                        case "--display" when i + 1 < args.Count: data["desktop_mode"] = args[++i]; break;
                        default: throw new ArgumentException("Unknown mirror option: " + args[i]);
                    }
                }
                req["data"] = data;
                return req;
            }
        case "unlock" when args.Count == 2:
            req["method"] = "run";
            req["device"] = args[1];
            req["feature"] = "unlock";
            req["action"] = "unlock";
            req["data"] = new JsonObject();
            return req;
        case "unlock-setup" when args.Count is 2 or 3:
            req["method"] = "system";
            req["target"] = "unlock";
            req["action"] = "save";
            string secret;
            if (args.Count == 3) secret = args[2];
            else
            {
                Console.Error.Write("Phone PIN/password: ");
                secret = Console.ReadLine() ?? "";
            }
            req["data"] = Wire.Object(("device", args[1]), ("credential", secret));
            return req;
        case "unlock-forget" when args.Count == 2:
            req["method"] = "system";
            req["target"] = "unlock";
            req["action"] = "forget";
            req["data"] = Wire.Object(("device", args[1]));
            return req;
        case "firefox" when args.Count == 1:
            req["method"] = "system";
            req["target"] = "firefox";
            req["action"] = "status";
            return req;
        case "firefox" when args.Count == 4 && args[1] == "restore":
            req["method"] = "system";
            req["target"] = "firefox";
            req["action"] = "restore";
            req["data"] = Wire.Object(("profile", args[2]), ("context", args[3]));
            return req;
        case "auth-enroll" when args.Count == 2:
            req["method"] = "auth_enroll";
            req["device"] = args[1];
            return req;
        case "auth-verify" when args.Count is 2 or 3:
            req["method"] = "auth_verify";
            req["device"] = args[1];
            if (args.Count == 3) req["reason"] = args[2];
            return req;
        case "auth-forget" when args.Count == 2:
            req["method"] = "auth_forget";
            req["device"] = args[1];
            return req;
        case "app-bus" when args.Count >= 2:
            return BuildAppBusRequest(args);
        default:
            throw new ArgumentException("Invalid command. Run unityctl --help");
    }
}

static JsonObject BuildAppBusRequest(List<string> args)
{
    var req = Wire.Object(("version", 1));
    switch (args[1])
    {
        case "list" when args.Count == 2:
            req["method"] = "app_list";
            return req;
        case "register" when args.Count is 3 or 4:
            req["method"] = "app_register";
            req["app_id"] = args[2];
            if (args.Count == 4) req["name"] = args[3];
            return req;
        case "unregister" when args.Count == 3:
            req["method"] = "app_unregister";
            req["app_id"] = args[2];
            return req;
        case "send-info" when args.Count is 4 or 5:
            req["method"] = "app_send_info";
            req["from"] = args[2];
            req["to"] = args[3];
            req["payload"] = args.Count == 5 ? JsonNode.Parse(args[4])!.AsObject() : new JsonObject();
            return req;
        case "call" when args.Count is 5 or 6:
            req["method"] = "app_call";
            req["from"] = args[2];
            req["to"] = args[3];
            req["action"] = args[4];
            req["payload"] = args.Count == 6 ? JsonNode.Parse(args[5])!.AsObject() : new JsonObject();
            return req;
        case "receive" when args.Count == 3:
            req["method"] = "app_receive";
            req["app_id"] = args[2];
            return req;
        case "reply" when args.Count is 4 or 5 && args[3] is "ok" or "fail":
            req["method"] = "app_reply";
            req["call_id"] = args[2];
            req["ok"] = args[3] == "ok";
            if (args.Count == 5)
            {
                if (req.Bool("ok")) req["payload"] = JsonNode.Parse(args[4])!.AsObject();
                else req["error"] = args[4];
            }
            return req;
        default:
            throw new ArgumentException("Invalid app-bus command. Run unityctl --help");
    }
}
