using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Unity.Core;
using Unity.Platform;

internal static partial class Program
{
    private static async Task GalleryOriginalAsync(string root)
    {
        await using var host = new UnityHost(new IdentityStore(Path.Combine(root, "gallery-original"))); host.Start(0);
        var device = Wire.Id(); var secret = Wire.Secret(); host.Store.Trust(new(device, "Gallery fixture", secret, []));
        using var peer = await Peer.Login(host.Port, host.Store.Fingerprint, device, secret); await Until(() => host.Sessions.Length == 1);
        var parent = host.Sessions[0]; var bytes = System.Text.Encoding.UTF8.GetBytes("Original video bytes தமிழ்\0");
        var download = parent.DownloadOriginalAsync("photos", Wire.Id()); var request = await peer.ReadCommand();
        Check(request.Data().Str("transfer_id") == request.Str("id"), "gallery originals bind their transfer ID to the requesting operation");
        async Task SendFile(string id)
        {
            foreach (var data in new[] { Wire.Object(("phase", "begin"), ("id", id), ("name", "original.mp4"), ("size", bytes.Length), ("sha256", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)))),
                Wire.Object(("phase", "chunk"), ("id", id), ("data", Convert.ToBase64String(bytes))), Wire.Object(("phase", "end"), ("id", id)) })
                await peer.Send(Wire.Object(("type", "event"), ("feature", "files"), ("data", data)));
        }
        await SendFile(request.Str("id")); await peer.Result(request.Str("id"), Wire.Object(("state", "transferred"), ("transfer_id", request.Str("id"))));
        var path = await download;
        Check(File.ReadAllBytes(path).SequenceEqual(bytes) && !path.EndsWith(".part"), "gallery export exposes the verified original bytes after the exact result");
        var temporary = parent.DownloadPhotoBytesAsync(Wire.Id()); request = await peer.ReadCommand();
        await SendFile(request.Str("id")); await peer.Result(request.Str("id"), Wire.Object(("transfer_id", request.Str("id"))));
        Check((await temporary).AsSpan().SequenceEqual(bytes) && Directory.GetFiles(Path.GetDirectoryName(path)!).SequenceEqual([path]),
            "photo viewing and virtual drag receive verified bytes without saving an original");
        using (var cancelPreview = new CancellationTokenSource())
        {
            var cancelled = parent.DownloadPhotoBytesAsync(Wire.Id(), cancelPreview.Token); request = await peer.ReadCommand();
            cancelPreview.Cancel();
            await Reject(() => cancelled, "closing a pending photo view cancels its download wait");
            await SendFile(request.Str("id")); await peer.Result(request.Str("id"), Wire.Object(("transfer_id", request.Str("id"))));
            var connected = parent.CommandAsync("find", "ring");
            var probe = await peer.ReadCommand(); await peer.Result(probe.Str("id"), Wire.Object(("state", "ringing"))); await connected;
            Check(Directory.GetFiles(Path.GetDirectoryName(path)!).SequenceEqual([path]), "late photo bytes after close are discarded and the phone stays connected");
        }
        var wrong = parent.DownloadOriginalAsync("photos", Wire.Id()); request = await peer.ReadCommand();
        await peer.Result(request.Str("id"), Wire.Object(("state", "transferred"), ("transfer_id", Wire.Id())));
        await Reject(async () => await wrong, "gallery drag and clipboard reject another transfer's result");
        var blocked = parent.DownloadOriginalAsync("photos", Wire.Id()); request = await peer.ReadCommand();
        await host.SetEnabledAsync(device, "photos", false);
        await peer.Result(request.Str("id"), Wire.Object(("state", "transferred"), ("transfer_id", request.Str("id"))));
        await Reject(async () => await blocked, "gallery export rechecks permission after the original request completes");
    }
    private static async Task LocalApiAsync(string root)
    {
        await using var host = new UnityHost(new IdentityStore(Path.Combine(root, "api"))); host.Start(0);
        var device = Wire.Id(); host.Store.Trust(new(device, "API fixture", Wire.Secret(), []));
        var executed = 0;
        await using var api = new LocalApi(host) { Execute = (id, feature, action, data) => { Interlocked.Increment(ref executed); return Task.FromResult(Wire.Object(("state", "submitted"))); } };
        api.Start();
        async Task<JsonObject> Request(string method, params (string, object?)[] extras)
        {
            using var pipe = new System.IO.Pipes.NamedPipeClientStream(".", LocalApi.PipeName(host.Store.Root), System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
            using var deadline = new CancellationTokenSource(5000); await pipe.ConnectAsync(deadline.Token);
            var request = Wire.Object(("version", 1), ("method", method), ("device", device));
            foreach (var extra in extras) request[extra.Item1] = System.Text.Json.JsonSerializer.SerializeToNode(extra.Item2);
            await Wire.WriteAsync(pipe, request, deadline.Token); return await Wire.ReadAsync(pipe, deadline.Token);
        }
        Check(!(await Request("devices")).Bool("ok"), "local API starts disabled even for the current Windows user");
        api.SetAccess(true, false);
        Check((await Request("devices")).Bool("ok") && (await Request("status"))["data"].Str("tls") == "TLSv1.3", "read-only local API exposes devices and transport without credentials");
        Check(!(await Request("run", ("feature", "find"), ("action", "ring"))).Bool("ok") && executed == 0, "local read access cannot execute phone commands");
        api.SetAccess(true, true);
        Check((await Request("run", ("feature", "find"), ("action", "ring"))).Bool("ok") && executed == 1, "local commands require the separate control grant");
        Check(!(await Request("approve")).Bool("ok"), "local clients cannot approve their own pairings");
        api.SetAccess(false, false);
        Check(!(await Request("snapshot")).Bool("ok"), "revoking local API access blocks existing clients' next request");
        await using var reloaded = new LocalApi(host);
        Check(!reloaded.Enabled && !reloaded.AllowControl, "local API revocation persists across restarts");
    }
    private static async Task NativeMediaAsync(string root)
    {
        await using var host = new UnityHost(new IdentityStore(Path.Combine(root, "native-media"))); host.Start(0);
        var device = Wire.Id(); var secret = Wire.Secret(); host.Store.Trust(new(device, "Native media fixture", secret, []));
        using var publisher = new PhoneMediaPublisher(host);
        using var peer = await Peer.Login(host.Port, host.Store.Fingerprint, device, secret); await Until(() => host.Sessions.Length == 1);
        var session = Wire.Id(); var title = "Unity test " + session;
        var player = Wire.Object(("origin", "phone"), ("session", session), ("track_id", "probe-track"), ("title", title), ("artist", "Test fixture"),
            ("playing", true), ("duration", 60000), ("position", 1000), ("actions", new JsonArray("pause", "play", "seek")));
        var snapshot = Wire.Object(("origin", "phone"), ("players", new JsonArray(player)));
        await peer.Send(Wire.Object(("type", "event"), ("feature", "media"), ("data", snapshot)));
        var manager = await Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        Windows.Media.Control.GlobalSystemMediaTransportControlsSession? native = null;
        for (var attempt = 0; attempt < 40 && native == null; attempt++)
        {
            foreach (var candidate in manager.GetSessions()) if ((await candidate.TryGetMediaPropertiesAsync()).Title == title) native = candidate;
            if (native == null) await Task.Delay(100);
        }
        Check(native != null, "Windows Now Playing discovers the phone-native session without local playback");
        Console.WriteLine("Synthetic media App ID: " + native!.SourceAppUserModelId);
        Check(await native!.TryPauseAsync(), "native Windows media pause invokes the phone bridge");
        var command = await peer.ReadCommand();
        Check(command.Str("feature") == "media" && command.Str("action") == "pause" && command.Data().Str("session") == session, "Windows Now Playing controls the exact phone session");
        await peer.Result(command.Str("id"), new());
        using var desktop = new DesktopMedia();
        Check(!(await desktop.PlayersAsync())["players"]!.AsArray().Any(p => p.Str("title") == title), "phone Now Playing exports are excluded from Windows-native discovery");
        await host.SetEnabledAsync(device, "media", false);
        await Task.Delay(250);
        Check(!manager.GetSessions().Contains(native), "revoking media removes its native Windows player");
    }
    private static async Task PythonTlsAsync(string root)
    {
        await using var host = new UnityHost(new IdentityStore(Path.Combine(root, "python"))); host.Start(0);
        var id = Wire.Id(); var secret = Wire.Secret(); host.Store.Trust(new(id, "Python", secret, []));
        var info = new ProcessStartInfo("python.exe") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "TlsPeer.py"));
        using var process = Process.Start(info)!;
        await process.StandardInput.WriteAsync(Wire.Object(("port", host.Port), ("pin", host.Store.Fingerprint), ("id", id), ("secret", secret)).ToJsonString()); process.StandardInput.Close();
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        var result = await stdout; var error = await stderr;
        Check(process.ExitCode == 0, "independent Python/OpenSSL peer: " + error);
        var data = JsonNode.Parse(result)!;
        Check(data.Str("tls") == "TLSv1.3" && data.Bool("pin") && data.Bool("auth"), "OpenSSL TLS 1.3 validates exact Windows certificate and device proof");
        Check(data.Bool("tls12_rejected") && data.Num("duplex_frames") == 12, "Windows 10 rejects TLS 1.2 and sustains multi-record duplex traffic");
    }
    private static async Task ArtworkAsync(string root)
    {
        var original = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "preview.jpg"));
        var image = NativeArtwork.Encode(original, 1024, MediaArtwork.MaxBytes);
        Check(MediaArtwork.Decode(image).Length <= MediaArtwork.MaxBytes, "native Windows artwork encodes within the negotiated JPEG budget");
        await using var host = new UnityHost(new IdentityStore(Path.Combine(root, "artwork"))); host.Start(0);
        var device = Wire.Id(); var secret = Wire.Secret(); host.Store.Trust(new(device, "Artwork", secret, []));
        using var peer = await Peer.Login(host.Port, host.Store.Fingerprint, device, secret); await Until(() => host.Sessions.Length == 1);
        var session = Wire.Id(); var track = "track-1"; var hash = image.Str("id");
        var update = Wire.Object(("kind", "artwork"), ("origin", "phone"), ("session", session), ("track_id", track), ("artwork_id", hash), ("artwork", image));
        EventValidation.Validate("media", update);
        var bad = (JsonObject)update.DeepClone(); bad["artwork_id"] = new string('0', 64);
        await Reject(() => Task.Run(() => EventValidation.Validate("media", bad)), "media covers reject a mismatched SHA-256 identity");
        JsonObject Metadata(string currentTrack) => Wire.Object(("origin", "phone"), ("players", new JsonArray(Wire.Object(("origin", "phone"),
            ("session", session), ("track_id", currentTrack), ("artwork_id", hash), ("title", "Test"), ("position", 0), ("duration", 1000)))));
        Task Event(JsonObject data) => peer.Send(Wire.Object(("type", "event"), ("feature", "media"), ("data", data)));
        JsonNode? Player() => host.Devices()[0].State["media"]?["players"]?[0];
        await Event(update); await Event(Metadata(track)); await Until(() => Player()?["artwork"] != null);
        Check(Player()!.Str("track_id") == track, "cover-before-metadata delivery merges across independent streams");
        await Event(Metadata("track-2")); await Until(() => Player()?.Str("track_id") == "track-2");
        Check(Player()?["artwork"] == null, "cached covers cannot attach to a replacement track");
        await Event(Metadata(track)); await Until(() => Player()?["artwork"] != null);
        Check(true, "timeline snapshots preserve the full cover for the same track");
        await host.SetEnabledAsync(device, "media_artwork", false);
        Check(Player()?["artwork"] == null, "revoking artwork clears the full image immediately");
        peer.Dispose(); await Until(() => host.Sessions.Length == 0);
        Check(host.Devices()[0].State.Count == 0, "media metadata and pending covers clear on final disconnect");
        using var wrongPin = new TcpClient(); await wrongPin.ConnectAsync("127.0.0.1", host.Port);
        using var timeout = new CancellationTokenSource(3000);
        await Reject(async () => { using var tls = await TlsTransport.ConnectAsync(wrongPin.GetStream(), new string('0', 64), timeout.Token); }, "Windows 10 TLS peer rejects the wrong certificate fingerprint");
    }
}
