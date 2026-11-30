using System.Buffers.Binary;
using System.Text;
using Unity.Core;
using Unity.Platform;

internal static partial class Program
{
    private static async Task ScrcpyViewerAsync(string root)
    {
        Environment.SetEnvironmentVariable("SDL_VIDEODRIVER", "dummy"); Environment.SetEnvironmentVariable("SDL_RENDER_DRIVER", "software");
        await using var host = new UnityHost(new IdentityStore(root)); host.Start(0, false);
        var id = Wire.Id(); var secret = Wire.Secret(); host.Store.Trust(new(id, "Synthetic scrcpy phone", secret, []));
        await using var services = new DesktopServices(host);
        using var peer = await Peer.Login(host.Port, host.Store.Fingerprint, id, secret); await Until(() => host.Sessions.Length == 1);
        foreach (var control in new[] { false, true })
        {
            var start = services.StartScrcpyAsync(host.Sessions[0], control);
            var command = await peer.ReadCommand();
            Check(command.Str("feature") == "scrcpy" && command.Data().Bool("control") == control, "real upstream viewer requests " + (control ? "controlled" : "view-only") + " phone capture");
            var token = command.Data().Str("token");
            using var video = await Peer.Open(host.Port, host.Store.Fingerprint);
            await video.Send(Wire.Object(("type", "scrcpy_hello"), ("version", 1), ("device_id", id), ("token", token), ("channel", 0)));
            await video.SendRaw([0]);
            using var input = control ? await Peer.Open(host.Port, host.Store.Fingerprint) : null;
            if (input != null) await input.Send(Wire.Object(("type", "scrcpy_hello"), ("version", 1), ("device_id", id), ("token", token), ("channel", 1)));
            var header = new byte[80]; Encoding.UTF8.GetBytes("Unity synthetic phone").CopyTo(header, 0);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(64), 0x68323634); BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(68), 0x80000000);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(72), 128); BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(76), 128); await video.SendRaw(header);
            var frame = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "scrcpy.h264")); var frameHeader = new byte[12];
            BinaryPrimitives.WriteUInt64BigEndian(frameHeader, 1UL << 61); BinaryPrimitives.WriteInt32BigEndian(frameHeader.AsSpan(8), frame.Length);
            await video.SendRaw(frameHeader); await video.SendRaw(frame);
            await start.WaitAsync(TimeSpan.FromSeconds(20)); await Task.Delay(1200);
            Check(host.Devices()[0].State["scrcpy"].Str("state") == "streaming", "upstream scrcpy stays live with an actual H.264 fixture");
            services.StopScrcpy(id); var stop = await peer.ReadCommand();
            Check(stop.Str("action") == "stop", "closing Windows viewer releases Android capture");
            await peer.Result(stop.Str("id"), Wire.Object(("state", "stopped")));
            await Until(() => host.Devices()[0].State["scrcpy"].Str("state") == "stopped");
            await Task.Delay(100);
        }

        // Verify Android error propagation preserves exact reason instead of masking as TaskCanceledException.
        var failStart = services.StartScrcpyAsync(host.Sessions[0], new ScrcpySession.ScrcpyOptions(Control: true, App: "org.mozilla.firefox", Resizable: true));
        var failCmd = await peer.ReadCommand();
        Check(failCmd.Str("feature") == "scrcpy" && failCmd.Data().Str("app") == "org.mozilla.firefox" &&
            !failCmd.Data().Bool("desktop") && failCmd.Data()["new_display"] == null && failCmd.Data().Bool("resizable"),
            "app launch scrcpy command omits new_display and desktop to satisfy Android ScrcpyRequest.parse");
        await peer.Send(Wire.Object(("type", "result"), ("id", failCmd.Str("id")), ("ok", false), ("data", Wire.Object()), ("error", "Start Shizuku and allow Unity")));
        try
        {
            await failStart;
            throw new Exception("FAIL expected scrcpy failure error");
        }
        catch (Exception ex)
        {
            Check(ex.Message.Contains("Start Shizuku and allow Unity", StringComparison.Ordinal) &&
                !ex.Message.Contains("canceled", StringComparison.OrdinalIgnoreCase),
                "Android scrcpy startup failure preserves exact error message instead of TaskCanceledException");
        }
    }
}
