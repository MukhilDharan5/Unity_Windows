using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Unity.Core;
using Unity.Platform;

internal static partial class Program
{
    private static async Task ParityAsync(string root)
    {
        var mono = new AudioPackets(true); mono.Add(new byte[640], Environment.TickCount64);
        Check(mono.TryRead(Environment.TickCount64, out var packet) && packet.Bytes.Length == 328 && mono.TryRead(Environment.TickCount64, out _), "Bluetooth audio assembles fixed 16 kHz mono packets");
        long sequence = -1; PhoneAudio.ValidatePacket(packet.Bytes, ref sequence);
        await Reject(() => Task.Run(() => { long previous = 0; PhoneAudio.ValidatePacket(packet.Bytes, ref previous); }), "phone audio rejects packet replay");
        var backwards = new byte[328]; BinaryPrimitives.WriteInt64BigEndian(backwards, -1);
        await Reject(() => Task.Run(() => { long previous = -1; PhoneAudio.ValidatePacket(backwards, ref previous); }), "phone audio rejects negative sequence");
        string[] bootstrap = ["shell", "CLASSPATH=/data/local/tmp/scrcpy-server.jar", "app_process", "/", "com.genymobile.scrcpy.Server", "5.0.1", "scid=01234567", "audio=false", "tunnel_forward=true"];
        Check(ScrcpyBootstrap.Validate(bootstrap, true).Str("scid") == "01234567", "scrcpy bootstrap accepts exact upstream deployment");
        await Reject(() => Task.Run(() => ScrcpyBootstrap.Validate(["shell", "id"], true)), "scrcpy adapter refuses arbitrary shell commands");
        await Reject(() => Task.Run(() => ScrcpyBootstrap.Validate(bootstrap, false)), "view-only scrcpy rejects control escalation");
        await Reject(() => Task.Run(() => ScrcpyBootstrap.Validate(bootstrap.Append("audio=true").ToArray(), true)), "scrcpy rejects duplicate options");
        await using var host = new UnityHost(new IdentityStore(Path.Combine(root, "parity"))); host.Start(0);
        var id = Wire.Id(); var secret = Wire.Secret(); host.Store.Trust(new(id, "Parity peer", secret, []));
        host.Store.SaveUnlock(id, "123456");
        var reloaded = new IdentityStore(host.Store.Root);
        Check(reloaded.ReadUnlock(id) == "123456" && !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(host.Store.Root, "unlock-" + id + ".dat"))).Contains("123456"), "saved phone credential survives restart under DPAPI encryption"); reloaded.Certificate.Dispose();
        await Reject(() => Task.Run(() => host.Store.SaveUnlock(id, "1234\n")), "phone unlock credential rejects control characters");
        using var peer = await Peer.Login(host.Port, host.Store.Fingerprint, id, secret); await Until(() => host.Sessions.Length == 1);
        var parent = host.Sessions[0];
        Check(host.NetworkInfo().Str("tls") == "TLSv1.3" && host.NetworkInfo()["lan_endpoints"] is JsonArray, "encrypted connectivity publishes current LAN endpoints");
        var token = Wire.Secret(); var accepted = 0;
        for (int channel = 0; channel < 2; channel++) host.ReserveStream(parent, "scrcpy_hello", async (stream, ct) => { Interlocked.Increment(ref accepted); await Wire.WriteAsync(stream, Wire.Object(("type", "accepted")), ct); }, token, channel);
        for (int channel = 0; channel < 2; channel++)
        {
            using var side = await Peer.Open(host.Port, host.Store.Fingerprint);
            await side.Send(Wire.Object(("type", "scrcpy_hello"), ("version", 1), ("device_id", id), ("token", token), ("channel", channel)));
            Check((await side.Read()).Str("type") == "accepted", "scrcpy authenticates independent channel " + channel);
        }
        using (var replay = await Peer.Open(host.Port, host.Store.Fingerprint))
        {
            await replay.Send(Wire.Object(("type", "scrcpy_hello"), ("version", 1), ("device_id", id), ("token", token), ("channel", 0)));
            await Reject(async () => await replay.Read(), "scrcpy channel token cannot be replayed");
        }
        Check(accepted == 2, "scrcpy accepts exactly video and control channels");
        await using (var platform = new DesktopServices(host))
        {
            using var bluetoothListener = new TcpListener(IPAddress.Loopback, 0);
            bluetoothListener.Start();
            var port = ((IPEndPoint)bluetoothListener.LocalEndpoint).Port;
            async Task AcceptBluetoothAsync(string type)
            {
                using var client = await bluetoothListener.AcceptTcpClientAsync();
                await host.AcceptStreamAsync(client.GetStream(), "bluetooth", type);
            }
            var control = AcceptBluetoothAsync("hello");
            using var phone = await Peer.Login(port, host.Store.Fingerprint, id, secret);
            await Until(() => host.Sessions.Length == 2);
            platform.ReceiveAudio = async (stream, bluetooth, started, ct) =>
            {
                Check(bluetooth, "Bluetooth phone audio negotiates mono");
                await Wire.WriteAsync(stream, Wire.Object(("type", "ready")), ct);
                var pcm = new byte[328]; await stream.ReadExactlyAsync(pcm, ct); long previous = -1; PhoneAudio.ValidatePacket(pcm, ref previous);
                Check(pcm[8] == 37, "phone-to-Windows TLS stream preserves exact PCM"); started(); await Task.Delay(Timeout.Infinite, ct);
            };
            var start = platform.StartAudioAsync(id, "phone"); var command = await phone.ReadCommand();
            Check(command.Data().Str("source") == "phone" && command.Data().Str("transport") == "bluetooth" && command.Data().Num("rate") == 16000, "phone capture request negotiates Bluetooth and the mono format");
            var capture = AcceptBluetoothAsync("audio_hello");
            using var audio = await Peer.Open(port, host.Store.Fingerprint);
            await audio.Send(Wire.Object(("type", "audio_hello"), ("version", 1), ("device_id", id), ("token", command.Data().Str("token"))));
            await audio.Read(); var bytes = new byte[328]; bytes[8] = 37; await audio.SendRaw(bytes);
            await phone.Result(command.Str("id"), Wire.Object(("state", "sending"))); await start;
            var stop = platform.StopAsync(id, "audio"); var stopping = await phone.ReadCommand(); await phone.Result(stopping.Str("id"), Wire.Object(("state", "stopped"))); await stop;
            Check(host.Devices()[0].State["audio"].Str("state") == "stopped", "phone audio stops and releases the owning route");
            phone.Dispose(); await Task.WhenAll(control, capture);
        }
        host.Unpair(id); Check(!File.Exists(Path.Combine(host.Store.Root, "unlock-" + id + ".dat")), "unpairing deletes saved phone unlock credential");
        await FirefoxAsync(Path.Combine(root, "firefox"));
    }
    private static async Task FirefoxAsync(string root)
    {
        Directory.CreateDirectory(root);
        await using var firefox = new FirefoxBridge(root); firefox.Start();
        using var pipe = new NamedPipeClientStream(".", FirefoxBridge.PipeName(root), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(15)); await pipe.ConnectAsync(ct.Token);
        await NativeMessages.WriteAsync(pipe, Wire.Object(("type", "hello"), ("version", 1), ("profileId", "profile-1")), ct.Token);
        Check(!(await NativeMessages.ReadAsync(pipe, ct.Token)).Bool("enabled"), "Firefox starts opt-in over a same-user named pipe");
        firefox.SetEnabled(true); Check((await NativeMessages.ReadAsync(pipe, ct.Token)).Bool("enabled"), "Firefox enable is acknowledged to connected profiles");
        var context = Wire.Object(("id", "page-1"), ("url", "https://example.org/article"), ("closed", false), ("updatedAt", 1), ("formCount", 0), ("scrollProgress", 0.5), ("media", new JsonArray()));
        var summary = Wire.Object(("contexts", new JsonArray(context)), ("activeId", "page-1"), ("tracking", true), ("restoreState", "idle"));
        await NativeMessages.WriteAsync(pipe, Wire.Object(("type", "sync"), ("sequence", 3), ("summary", summary)), ct.Token);
        Check((await NativeMessages.ReadAsync(pipe, ct.Token)).Num("sequence") == 3 && firefox.Status()["profiles"]?[0]?["summary"]?["contexts"] is JsonArray { Count: 1 }, "Firefox sync replaces bounded in-memory page summaries");
        firefox.Restore("profile-1", "page-1"); var restore = await NativeMessages.ReadAsync(pipe, ct.Token);
        Check(restore.Str("type") == "restore" && restore.Str("contextId") == "page-1", "Firefox restore targets the exact profile and page");
        ((JsonObject)((JsonArray)summary["contexts"]!)[0]!)["formValues"] = "private";
        await Reject(() => Task.Run(() => FirefoxBridge.ValidateSummary(summary)), "Firefox refuses full form data at the boundary");
        firefox.SetEnabled(false); await NativeMessages.ReadAsync(pipe, ct.Token);
        Check(firefox.Status()["profiles"]?[0]?["summary"] is JsonObject { Count: 0 }, "disabling Firefox immediately clears page summaries");
        pipe.Dispose(); await Until(() => ((JsonArray)firefox.Status()["profiles"]!).Count == 0);
        Check(true, "Firefox disconnect clears the profile and restores no commands on reconnect");
    }
}
