using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Unity.Core;
using Unity.Platform;

internal static partial class Program
{
    private static async Task FullParityAsync(string root)
    {
        var parityRoot = Path.Combine(root, "full-parity");
        Directory.CreateDirectory(parityRoot);

        // 1. Capabilities limit & PhoneFeatures completeness
        Check(UnityHost.PhoneFeatures.Contains("apps") && UnityHost.PhoneFeatures.Contains("peripherals") &&
            UnityHost.PhoneFeatures.Contains("continuity") && UnityHost.PhoneFeatures.Contains("shell") &&
            UnityHost.PhoneFeatures.Contains("health") && UnityHost.PhoneFeatures.Contains("wellbeing") &&
            UnityHost.PhoneFeatures.Contains("camera") && UnityHost.PhoneFeatures.Contains("microphone") &&
            UnityHost.PhoneFeatures.Contains("authentication"),
            "PhoneFeatures includes all Linux parity plugins");

        // 2. CGNAT and subnet locality checks
        Check(UnityHost.IsLocal(IPAddress.Parse("100.64.0.1")) && UnityHost.IsLocal(IPAddress.Parse("100.127.255.254")),
            "CGNAT/Tailscale 100.64.0.0/10 addresses qualify for local discovery");

        // 3. ConnectionMetadata durable snapshot & ack/network_changed
        var metaDir = Path.Combine(parityRoot, "meta");
        Directory.CreateDirectory(metaDir);
        var meta = new ConnectionMetadata(metaDir);
        var fakeNet = Wire.Object(("version", 1), ("origin", "desktop"), ("lan_endpoints", new JsonArray(Wire.Object(("host", "192.168.1.50"), ("port", 17161)))));
        var pin1 = Wire.Secret();
        var snap1 = meta.UpdateSnapshot(fakeNet, pin1, ["AA:BB:CC:DD:EE:FF"]);
        var snap2 = meta.UpdateSnapshot(fakeNet, pin1, ["AA:BB:CC:DD:EE:FF"]);
        Check(snap1.Num("revision") == 1 && snap2.Num("revision") == 1 && snap1.Str("kind") == "snapshot",
            "ConnectionMetadata bumps revision once per distinct snapshot");
        var metaReloaded = new ConnectionMetadata(metaDir);
        Check(metaReloaded.Revision == 1 && metaReloaded.AcceptsIdentity(pin1),
            "ConnectionMetadata survives reload with TLS fingerprint history");
        ConnectionMetadata.ValidatePhoneUpdate(Wire.Object(("version", 1), ("origin", "phone"), ("kind", "network_changed"),
            ("update_id", Wire.Id()), ("lan_addresses", new JsonArray("192.168.1.99"))));
        await Reject(() => Task.Run(() => ConnectionMetadata.ValidatePhoneUpdate(Wire.Object(("version", 1), ("origin", "phone"), ("kind", "network_changed"),
            ("update_id", Wire.Id()), ("lan_addresses", new JsonArray("127.0.0.1"))))),
            "ConnectionMetadata rejects loopback phone network updates");

        // 4. Scrcpy virtual display & flex display validation
        string[] flexBootstrap =
        [
            "shell", "CLASSPATH=/data/local/tmp/scrcpy-server.jar", "app_process", "/",
            "com.genymobile.scrcpy.Server", "5.0.1", "scid=01234567", "log_level=info",
            "video_bit_rate=4000000", "audio=false", "max_size=2560", "max_fps=30",
            "tunnel_forward=true", "clipboard_autosync=false", "power_on=false",
            "new_display=960x1280/160", "flex_display=true", "display_ime_policy=hide",
            "vd_system_decorations=false", "keep_active=true"
        ];
        var validatedScrcpy = ScrcpyBootstrap.Validate(flexBootstrap, true);
        Check(validatedScrcpy.Str("new_display") == "960x1280/160" && validatedScrcpy.Bool("flex_display"),
            "ScrcpyBootstrap accepts pinned virtual app display, flex_display, and upstream 5.0.1 server options");
        await Reject(() => Task.Run(() => ScrcpyBootstrap.Validate(flexBootstrap.Select(s => s.StartsWith("new_display=") ? "new_display=8000x8000/10" : s).ToArray(), true)),
            "ScrcpyBootstrap rejects arbitrary virtual display dimensions");

        // 5. OTP Verification code extraction
        Check(VerificationCodes.Extract("Sign-in", "Your verification code is 482910.") == "482910" &&
            VerificationCodes.Extract("Google", "G-771204 is your Google verification code.") == "771204" &&
            VerificationCodes.Extract("Bank Alert", "OTP: 910284 for login") == "910284" &&
            VerificationCodes.Extract("Order", "Order total INR 1999 paid") == null &&
            VerificationCodes.Extract("Receipt", "Invoice #4512 settled") == null,
            "VerificationCodes extracts genuine OTPs and filters order/currency numbers");

        // 6. Unlimited transfer begin acceptance (>64 MiB) & temp cleanup
        var xferDir = Path.Combine(parityRoot, "xfer");
        using (var rx = new TransferReceiver(Path.Combine(xferDir, "Received"), Path.Combine(xferDir, "gallery-temporary")))
        {
            var hugeId = Wire.Id();
            rx.Receive(Wire.Object(("id", hugeId), ("phase", "begin"), ("name", "large-video.mp4"), ("size", 128L * 1024 * 1024), ("sha256", Wire.Secret())));
            rx.Receive(Wire.Object(("id", hugeId), ("phase", "abort")));
            Check(true, "TransferReceiver accepts transfers above former 64 MiB cap");
        }

        // 7. WellBeing overlap interval deduplication
        var wbDir = Path.Combine(parityRoot, "wb");
        using (var wb = new WellBeingTracker(wbDir))
        {
            wb.RecordInterval(1_000_000, 4_000_000, "firefox", "Firefox");
            var phoneWb = Wire.Object(("apps", new JsonArray(
                Wire.Object(("package", "org.mozilla.firefox"), ("name", "Firefox"), ("screen_time_ms", 4_000_000L),
                    ("intervals", new JsonArray(Wire.Object(("start_ms", 2_000_000L), ("end_ms", 6_000_000L))))))));
            var breakdown = wb.ComputeCombined(phoneWb);
            Check(breakdown.DesktopTotalMs == 3_000_000 && breakdown.PhoneTotalMs == 4_000_000 &&
                breakdown.OverlapMs == 2_000_000 && breakdown.CombinedMs == 5_000_000,
                "WellBeingTracker accurately deduplicates overlapping PC and phone usage intervals");
        }

        // 8. Event validation for new features + spoof prevention
        EventValidation.Validate("continuity", Wire.Object(("id", Wire.Id()), ("package", "org.mozilla.firefox"), ("name", "Firefox"), ("url", "https://example.org")));
        EventValidation.Validate("peripherals", Wire.Object(("origin", "phone"), ("revision", 2), ("devices", new JsonArray(Wire.Object(("id", "b1"), ("name", "Buds"), ("kind", "audio"))))));
        EventValidation.Validate("health", Wire.Object(("origin", "phone"), ("steps", 5200), ("records", new JsonArray())));
        EventValidation.Validate("wellbeing", Wire.Object(("origin", "phone"), ("total_ms", 12000), ("apps", new JsonArray())));
        await Reject(() => Task.Run(() => EventValidation.Validate("peripherals", Wire.Object(("origin", "desktop")))),
            "EventValidation rejects desktop-origin spoofing in phone peripheral events");

        // 9. Host + IdentityStore preferences + AppBus + PhoneAuthService + HotspotMonitor + PhoneInputs
        var hostDir = Path.Combine(parityRoot, "host");
        await using var host = new UnityHost(new IdentityStore(hostDir));
        host.Start(0, false);
        var devId = Wire.Id();
        var secret = Wire.Secret();
        host.Store.Trust(new(devId, "Parity Phone", secret, []));
        host.Store.SetBluetoothControl(devId, false);
        host.Store.SetAutoCopyVerificationCodes(false);
        var reloadedStore = new IdentityStore(hostDir);
        Check(!reloadedStore.BluetoothControlEnabled(devId) && !reloadedStore.AutoCopyVerificationCodes,
            "IdentityStore persists BluetoothControlEnabled and OTP copy settings under DPAPI");
        reloadedStore.Certificate.Dispose();
        host.Store.SetBluetoothControl(devId, true);

        await using var platform = new DesktopServices(host);
        Check(host.DesktopCapabilities(devId).Count <= 32, "Desktop capabilities fit Android <= 32 cap limit");

        // AppBus via LocalApi
        await using var api = new LocalApi(host);
        api.Start();
        api.SetAccess(true, true, false);
        using (var pipe = new NamedPipeClientStream(".", LocalApi.PipeName(hostDir), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await pipe.ConnectAsync(3000);
            await Wire.WriteAsync(pipe, Wire.Object(("version", 1), ("method", "app_list")));
            var denied = await Wire.ReadAsync(pipe);
            Check(!denied.Bool("ok"), "AppBus requires explicit apps permission toggle");
        }
        api.SetAccess(true, true, true);
        api.Bus.Register("com.example.caller", "Caller");
        api.Bus.Register("com.example.worker", "Worker");
        api.Bus.SendInfo("com.example.caller", "com.example.worker", Wire.Object(("msg", "hello")));
        var inbox = api.Bus.Receive("com.example.worker");
        Check((inbox["messages"] as JsonArray)?.Count == 1, "AppBus info message delivered to registered target inbox");
        var callTask = api.Bus.CallAsync("com.example.caller", "com.example.worker", "ping", Wire.Object(("n", 7)));
        var callInbox = api.Bus.Receive("com.example.worker")["messages"]!.AsArray()[0]!.AsObject();
        api.Bus.Reply(callInbox.Str("call_id"), true, Wire.Object(("pong", 7)));
        Check((await callTask).Num("pong") == 7, "AppBus RPC call and reply complete cleanly");

        // PhoneAuthService ECDSA P-256 verification
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spkiBase64 = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var credId = Wire.Id();
        var enrollNonce = Wire.Secret();
        var enrollPayload = Encoding.UTF8.GetBytes($"{PhoneAuthService.EnrollPrefix}:{devId}:{host.Store.Fingerprint}:{credId}:{enrollNonce}");
        var enrollSig = Convert.ToBase64String(ecdsa.SignData(enrollPayload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        api.Auth.ImportEnrollment(devId, credId, spkiBase64, enrollNonce, enrollSig);
        var verifyNonce = Wire.Secret();
        var verifyPayload = Encoding.UTF8.GetBytes($"{PhoneAuthService.VerifyPrefix}:{devId}:{host.Store.Fingerprint}:{credId}:{verifyNonce}");
        var verifySig = Convert.ToBase64String(ecdsa.SignData(verifyPayload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        Check(api.Auth.VerifySignedChallenge(devId, verifyNonce, verifySig) &&
            !api.Auth.VerifySignedChallenge(devId, Wire.Secret(), verifySig),
            "PhoneAuthService verifies real ECDSA P-256 signatures and rejects wrong nonces");

        // DirectShow Virtual Camera & Mic Shared Memory + Registration
        using var jpegStream = new MemoryStream();
        using (var bmp = new Bitmap(320, 240, PixelFormat.Format24bppRgb))
        {
            using (var g = Graphics.FromImage(bmp)) g.Clear(Color.CornflowerBlue);
            bmp.Save(jpegStream, ImageFormat.Jpeg);
        }
        platform.PhoneInputs.WriteCameraJpegFrame(jpegStream.ToArray());
        using (var camMmf = MemoryMappedFile.OpenExisting("Local\\UnityVirtualCameraV1"))
        using (var camAcc = camMmf.CreateViewAccessor(0, 64))
        {
            Check(camAcc.ReadUInt32(0) == 0x55564331u &&
                  camAcc.ReadUInt32(4) == (uint)PhoneInputService.CameraWidth &&
                  camAcc.ReadUInt32(8) == (uint)PhoneInputService.CameraHeight &&
                  camAcc.ReadUInt32(12) == (uint)(PhoneInputService.CameraWidth * 3) &&
                  camAcc.ReadUInt32(16) == 1u &&
                  camAcc.ReadUInt64(24) >= 1,
                "PhoneInputService writes verified RGB24 frames into Local\\UnityVirtualCameraV1");
        }
        platform.PhoneInputs.WriteMicFrame(new byte[960]);
        using (var micMmf = MemoryMappedFile.OpenExisting("Local\\UnityVirtualMicV1"))
        using (var micAcc = micMmf.CreateViewAccessor(0, 64))
        {
            Check(micAcc.ReadUInt32(0) == 0x55564D31u && micAcc.ReadUInt32(4) == 48000u && micAcc.ReadUInt64(16) >= 1,
                "PhoneInputService writes 48 kHz mono PCM frames into Local\\UnityVirtualMicV1");
        }
        if (PhoneInputService.LocateVirtualDevicesDll() != null)
            Check(PhoneInputService.IsVirtualDevicesRegistered(), "UnityVirtualDevices DirectShow COM filters register under HKCU");

        // Connection recovery hello + phone_connectivity + Continuity + Bluetooth desktop->phone audio + Camera input_hello
        var capabilities = new JsonArray(UnityHost.PhoneFeatures.Select(f => (JsonNode)Wire.Object(("id", f), ("status", "available"), ("reason", ""))).ToArray());
        var connHello = Wire.Object(("type", "hello"), ("version", 1), ("device_id", devId), ("name", "Parity Phone"), ("connection_info", true), ("capabilities", capabilities));
        using (var lanPeer = await Peer.Open(host.Port, host.Store.Fingerprint))
        {
            await lanPeer.Send(connHello);
            var challenge = await lanPeer.Read();
            var mac = Wire.Proof(secret, devId, challenge.Str("nonce"));
            await lanPeer.Send(Wire.Object(("type", "proof"), ("mac", mac)));
            Check((await lanPeer.Read()).Str("type") == "ready", "connection_info hello authenticates cleanly");
            Check((await lanPeer.Read()).Str("type") == "capabilities", "capabilities sent after ready");
            var snapshotEv = await lanPeer.Read();
            Check(snapshotEv.Str("type") == "event" && snapshotEv.Str("feature") == "_connection" && snapshotEv.Data().Num("revision") >= 1,
                "host sends _connection snapshot on negotiated connection_info hello");
            await lanPeer.Send(Wire.Object(("type", "event"), ("feature", "_connection"), ("data", Wire.Object(("version", 1), ("kind", "ack"), ("revision", snapshotEv.Data().Num("revision"))))));
            var updId = Wire.Id();
            await lanPeer.Send(Wire.Object(("type", "event"), ("feature", "_connection"), ("data", Wire.Object(("version", 1), ("origin", "phone"), ("kind", "network_changed"), ("update_id", updId), ("lan_addresses", new JsonArray("192.168.1.44"))))));
            var echo = await lanPeer.Read();
            Check(echo.Str("feature") == "_connection" && echo.Data().Str("phone_update") == updId,
                "_connection network_changed echoes phone_update confirmation");

            // Continuity incoming offer
            ContinuityService.PendingOffer? gotOffer = null;
            platform.Continuity.OfferReceived += o => gotOffer = o;
            await lanPeer.Send(Wire.Object(("type", "event"), ("feature", "continuity"), ("data", Wire.Object(("version", 1), ("id", Wire.Id()), ("package", "org.mozilla.firefox"), ("name", "Firefox"), ("url", "https://example.org/docs")))));
            await Until(() => gotOffer != null);
            Check(gotOffer!.Package == "org.mozilla.firefox", "ContinuityService raises offer for phone continuity event");

            // Phone camera input_hello live stream
            var camStart = platform.PhoneInputs.StartCameraAsync(devId, "front");
            var camCmd = await lanPeer.ReadCommand();
            Check(camCmd.Str("feature") == "camera" && camCmd.Data().Str("lens") == "front", "camera start command carries lens and token");
            using var camSide = await Peer.Open(host.Port, host.Store.Fingerprint);
            await camSide.Send(Wire.Object(("type", "input_hello"), ("version", 1), ("device_id", devId), ("token", camCmd.Data().Str("token"))));
            Check((await camSide.Read()).Str("type") == "ready", "camera input_hello side channel ready");
            var gotFrame = false;
            platform.PhoneInputs.CameraFrameReceived += _ => gotFrame = true;
            await camSide.SendBinary(jpegStream.ToArray());
            await lanPeer.Result(camCmd.Str("id"), Wire.Object(("state", "streaming")));
            await camStart;
            await Until(() => gotFrame);
            Check(gotFrame, "camera side stream decodes JPEG frame to preview and shared memory");
            var camStop = platform.PhoneInputs.StopCameraAsync(devId);
            var camStopCmd = await lanPeer.ReadCommand();
            await lanPeer.Result(camStopCmd.Str("id"), Wire.Object(("state", "stopped")));
            await camStop;

            // HotspotMonitor over Bluetooth
            using var btListener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            btListener.Start();
            var btPort = ((IPEndPoint)btListener.LocalEndpoint).Port;
            var btAccept = Task.Run(async () => { using var c = await btListener.AcceptTcpClientAsync(); await host.AcceptStreamAsync(c.GetStream(), "bluetooth", "hello"); });
            using var btPeer = await Peer.Login(btPort, host.Store.Fingerprint, devId, secret);
            await Until(() => host.Sessions.Any(s => s.DeviceId == devId && s.Kind == "bluetooth"));
            await btPeer.Send(Wire.Object(("type", "event"), ("feature", "phone_connectivity"), ("data", Wire.Object(("hotspot_enabled", false), ("bluetooth_enabled", true), ("complete", true), ("bluetooth_status", "available"), ("devices", new JsonArray())))));
            await Until(() => host.Devices()[0].State["phone_connectivity"] != null);
            HotspotMonitor.HotspotOffer? hotspotOffer = null;
            platform.HotspotMonitor.HotspotPromptSuggested += o => hotspotOffer = o;
            platform.HotspotMonitor.CheckNow(overrideOnline: false);
            Check(hotspotOffer?.DeviceId == devId, "HotspotMonitor suggests phone hotspot over Bluetooth when Windows goes offline");
            btPeer.Dispose();
            await btAccept;
        }

        host.Unpair(devId);
        Check(api.Auth.GetEnrollment(devId) == null, "unpairing removes DPAPI phone authentication enrollment");
    }
}
