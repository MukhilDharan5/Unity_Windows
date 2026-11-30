using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Unity.Core;

internal static partial class Program
{
    private static async Task CommunicationsUiAsync(string root, string executable, bool wpf = false)
    {
        var stateRoot = Path.Combine(root, "native-communications");
        var store = new IdentityStore(stateRoot); var device = Wire.Id(); var secret = Wire.Secret(); var pin = store.Fingerprint;
        store.Trust(new(device, "Fixture phone", secret, [])); store.Certificate.Dispose();
        if (wpf) File.WriteAllText(Path.Combine(stateRoot, "appearance.txt"), "1");
        var reservation = new TcpListener(IPAddress.Loopback, 0); reservation.Start(); var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executable)! };
        foreach (var argument in new[] { wpf ? "--offscreen" : "--background", "--no-bluetooth", "--port", port.ToString(), "--state-dir", stateRoot }) start.ArgumentList.Add(argument);
        using var app = Process.Start(start)!;
        try
        {
            Peer? connected = null;
            for (var attempt = 0; attempt < 100 && connected == null; attempt++)
            {
                if (app.HasExited) throw new IOException("Native app exited: " + File.ReadAllText(Path.Combine(stateRoot, "unity.log")));
                try { connected = await Peer.Login(port, pin, device, secret); } catch (SocketException) { await Task.Delay(100); }
            }
            using var peer = connected ?? throw new TimeoutException("Native Unity did not start");
            var writer = new SemaphoreSlim(1);
            async Task Send(JsonObject value) { await writer.WaitAsync(); try { await peer.Send(value); } finally { writer.Release(); } }
            var contact = Wire.Object(("id", "1"), ("name", "Ada Example"), ("number", "+15550100"), ("starred", true),
                ("fields", new JsonArray(Wire.Object(("mime", "vnd.android.cursor.item/email_v2"), ("value", "ada@example.invalid")), Wire.Object(("mime", "vnd.android.cursor.item/phone_v2"), ("value", "+15550100")))),
                ("accounts", new JsonArray(Wire.Object(("rawId", "1"), ("writable", true), ("writableKnown", true)))), ("groups", new JsonArray()));
            var conversation = Wire.Object(("id", "42"), ("address", "+15550100"), ("name", "Ada Example"), ("unread", false), ("preview", "Hello from the fixture"), ("timestamp", 1700000000000L));
            var sms = Wire.Object(("source", "unity_messages"), ("revision", 1), ("integration_state", "connected"), ("messages_state", Wire.Object(("epoch", "fixture"), ("available", true))));
            var phone = Wire.Object(("source", "unity_phone"), ("integration_state", "connected"), ("calls", new JsonArray()), ("phone_state", Wire.Object(("calls", new JsonArray()), ("endpoints", new JsonArray()))));
            await Send(Wire.Object(("type", "event"), ("feature", "sms"), ("data", sms)));
            await Send(Wire.Object(("type", "event"), ("feature", "call_control"), ("data", phone)));
            using var stop = new CancellationTokenSource();
            long draftVersion = 0; string draftBody = ""; var submissions = new List<string>();
            var serve = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    JsonObject request;
                    try { request = await peer.Read(); } catch (OperationCanceledException) { continue; }
                    if (request.Str("type") == "ping") { await Send(Wire.Object(("type", "pong"))); continue; }
                    if (request.Str("type") != "command") continue;
                    var method = request.Data().Str("method");
                    if (method == "setDraft")
                    {
                        var args = request.Data()["args"]!; Wire.Require(args.Num("expectedVersion") == draftVersion, "Fixture draft version mismatch");
                        draftBody = args.Str("body"); draftVersion++;
                    }
                    if (method == "sendSms")
                    {
                        submissions.Add(request.Data()["args"].Str("nonce"));
                        if (submissions.Count == 1)
                        {
                            // Model a committed submission whose acknowledgement was lost.
                            draftBody = ""; draftVersion++;
                            await Send(Wire.Object(("type", "result"), ("id", request.Str("id")), ("ok", false), ("data", new JsonObject()), ("error", "Unconfirmed submission fixture"))); continue;
                        }
                    }
                    JsonNode result = method switch
                    {
                        "getPhoneSettings" => Wire.Object(("theme", "system"), ("defaultPhone", true), ("speedDials", new JsonObject())),
                        "getSimAccounts" => new JsonArray(Wire.Object(("id", "sim1"), ("label", "SIM one"), ("enabled", true))),
                        "getContacts" or "searchContacts" or "getFavoriteContacts" => Wire.Object(("items", new JsonArray(contact.DeepClone()))),
                        "getContact" => contact.DeepClone(),
                        "getContactPhoto" or "getCallPhoto" => new JsonObject(),
                        "getRecentCalls" => Wire.Object(("items", new JsonArray())),
                        "listSubscriptions" => new JsonArray(Wire.Object(("id", 1), ("label", "SIM one"))),
                        "listConversations" => Wire.Object(("items", new JsonArray(conversation.DeepClone()))),
                        "resolveConversation" => conversation.DeepClone(),
                        "listMessages" => Wire.Object(("items", new JsonArray(Wire.Object(("id", "99"), ("type", 2), ("status", 0), ("body", "Hello from the fixture"), ("timestamp", 1700000000000L))))),
                        "getDraft" or "setDraft" => Wire.Object(("body", draftBody), ("version", draftVersion)),
                        "sendSms" => Wire.Object(("state", "sending"), ("duplicate", true), ("threadId", "42")),
                        _ => Wire.Object(("submitted", true))
                    };
                    await Send(Wire.Object(("type", "result"), ("id", request.Str("id")), ("ok", true), ("data", Wire.Object(("method", method), ("result", result)))));
                }
            });
            async Task Native(string phase)
            {
                var powershell = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WindowStyle = ProcessWindowStyle.Hidden };
                foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(AppContext.BaseDirectory, wpf ? "wpf-communications-ui.ps1" : "communications-ui.ps1"), "-ProcessId", app.Id.ToString(), "-Phase", phase }) powershell.ArgumentList.Add(arg);
                using var process = Process.Start(powershell)!; var output = process.StandardOutput.ReadToEndAsync(); var errors = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(55));
                Check(process.ExitCode == 0, "native " + phase + " UI: " + await output + await errors);
            }
            await CompanionActivation.SendAsync(stateRoot, Wire.Object(("app", "phone"), ("device", device))); await Native("phone");
            await CompanionActivation.SendAsync(stateRoot, Wire.Object(("app", "messages"), ("device", device), ("recipient", "+15550100"))); await Native("messages");
            await Native("send");
            Check(submissions.Count == 2 && submissions[0] == submissions[1], "native uncertain send requires an explicit retry and reuses the persisted submission nonce");
            await CompanionActivation.SendAsync(stateRoot, Wire.Object(("app", "unity"))); await Native("shell");
            if (wpf) { await Native("lifecycle"); await CompanionActivation.SendAsync(stateRoot, Wire.Object(("app", "unity"))); }
            stop.Cancel(); peer.Dispose(); try { await serve; } catch (IOException) { } catch (ObjectDisposedException) { }
            if (wpf)
            {
                using var fresh = await Peer.Login(port, pin, device, secret);
                await fresh.Send(Wire.Object(("type", "ping")));
                Check((await fresh.Read()).Str("type") == "pong", "WPF still accepts new authenticated connections after theme changes and reopening windows");
            }
            await Native("disconnected");
            var log = File.ReadAllText(Path.Combine(stateRoot, "unity.log"));
            if (wpf && log.Contains("Exception")) Console.WriteLine("WPF fixture diagnostics:\n" + log);
            Check(!log.Contains("Exception") && !log.Contains("already a child"), "native communications windows have no logged XAML or lifecycle exceptions");
            if (wpf) Check(log.Split("WPF services initialized", StringSplitOptions.None).Length == 2, "WPF device services initialize exactly once");
        }
        catch
        {
            var diagnostic = Path.Combine(stateRoot, "unity.log");
            if (wpf && File.Exists(diagnostic)) Console.WriteLine("WPF fixture log:\n" + File.ReadAllText(diagnostic));
            throw;
        }
        finally { if (!app.HasExited) { app.Kill(true); await app.WaitForExitAsync(); } }
    }
}
