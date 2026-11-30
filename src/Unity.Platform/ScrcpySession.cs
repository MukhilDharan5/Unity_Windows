using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Unity.Core;

namespace Unity.Platform;

/// <summary>The upstream viewer owns video/input. Unity supplies authenticated, one-use tunnels.</summary>
public sealed class ScrcpySession : IDisposable
{
    public sealed record ScrcpyOptions(
        bool Control = true,
        string App = "",
        string Title = "",
        bool Desktop = false,
        string DesktopMode = "",
        bool Resizable = false,
        bool ScreenOff = false);

    private readonly UnityHost host;
    public DeviceSession Parent { get; }
    public string Id { get; } = Wire.Id();
    public ScrcpyOptions Options { get; private set; } = new();
    private readonly CancellationTokenSource life;
    private Process? viewer;
    private string? token;
    private int disposed;

    public static string Bundle => Path.Combine(AppContext.BaseDirectory, "scrcpy");
    public static bool Available => File.Exists(Path.Combine(Bundle, "scrcpy.exe")) && File.Exists(Path.Combine(AppContext.BaseDirectory, "Unity.Bridge.exe"));

    public ScrcpySession(UnityHost host, DeviceSession parent)
    {
        this.host = host;
        Parent = parent;
        life = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
    }

    public Task RunAsync(bool control, TaskCompletionSource<JsonObject> started) =>
        RunAsync(new ScrcpyOptions(Control: control), started);

    public async Task RunAsync(ScrcpyOptions options, TaskCompletionSource<JsonObject> started)
    {
        Options = options;
        var control = options.Control;
        var ct = life.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            Wire.Require(Available, "Install Unity’s bundled scrcpy components with scripts/setup-scrcpy.ps1 and rebuild");
            Wire.Require(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(Bundle, "scrcpy-server"), ct))) == ScrcpyBootstrap.ServerHash, "scrcpy server checksum mismatch");
            listener.Start(2);
            var bootstrap = "UnityScrcpy-" + Wire.Id();
            await using var pipe = new NamedPipeServerStream(bootstrap, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            var ready = new TaskCompletionSource<Stream>[control ? 2 : 1];
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var reserved = Wire.Secret();
            token = reserved;
            for (int i = 0; i < ready.Length; i++)
            {
                var channel = i;
                ready[i] = new(TaskCreationOptions.RunContinuationsAsynchronously);
                host.ReserveStream(Parent, "scrcpy_hello", async (stream, cancellation) =>
                {
                    if (!ready[channel].TrySetResult(stream)) throw new IOException("Duplicate scrcpy stream");
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, ct);
                    await done.Task.WaitAsync(linked.Token);
                }, reserved, i);
            }

            var info = new ProcessStartInfo(Path.Combine(Bundle, "scrcpy.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            info.Environment["ADB"] = Path.Combine(AppContext.BaseDirectory, "Unity.Bridge.exe");
            info.Environment["SCRCPY_SERVER_PATH"] = Path.Combine(Bundle, "scrcpy-server");
            info.Environment["UNITY_SCRCPY_BOOTSTRAP"] = bootstrap;
            info.Environment["UNITY_SCRCPY_SERIAL"] = "unity-" + Parent.DeviceId;
            info.Environment["UNITY_SCRCPY_CONTROL"] = control ? "true" : "false";

            var title = !string.IsNullOrWhiteSpace(options.Title)
                ? options.Title
                : options.App.Length > 0
                    ? $"Unity · {options.App}"
                    : options.Desktop
                        ? options.DesktopMode == "samsung_dex" ? "Unity · Samsung DeX" : "Unity · Android Desktop"
                        : "Unity · Phone screen";

            foreach (var arg in new[]
            {
                "--serial=unity-" + Parent.DeviceId,
                "--no-audio",
                "--force-adb-forward",
                "--tunnel-port=" + ((IPEndPoint)listener.LocalEndpoint).Port,
                "--max-size=1280",
                "--max-fps=30",
                "--video-bit-rate=4M",
                "--no-cleanup",
                "--no-clipboard-autosync",
                "--window-title=" + title
            })
            {
                info.ArgumentList.Add(arg);
            }

            if (!control) info.ArgumentList.Add("--no-control");
            if (options.ScreenOff) info.ArgumentList.Add("--turn-screen-off");
            if (options.Desktop)
            {
                info.ArgumentList.Add("--new-display=1920x1080/160");
                info.ArgumentList.Add("--display-ime-policy=hide");
            }
            if (options.Resizable) info.ArgumentList.Add("--flex-display");
            if (options.App.Length > 0)
            {
                Wire.Require(PhoneAppShortcuts.IsSafePackage(options.App), "Invalid phone application package");
                info.ArgumentList.Add("--start-app=" + options.App);
            }

            viewer = Process.Start(info) ?? throw new IOException("scrcpy viewer could not start");
            var stderr = viewer.StandardError.ReadToEndAsync(ct);
            var stdout = viewer.StandardOutput.ReadToEndAsync(ct);
            using var closePipe = ct.Register(() => pipe.Dispose());
            var startup = StartupAsync();
            var exited = viewer.WaitForExitAsync(ct);
            if (await Task.WhenAny(startup, exited) == exited)
            {
                var errText = "";
                try { errText = (await stderr.WaitAsync(TimeSpan.FromMilliseconds(500))).Trim(); } catch { }
                if (errText.Length > 0) host.Report("scrcpy: " + errText[..Math.Min(512, errText.Length)]);
                throw new IOException(errText.Length > 0 ? "scrcpy exited: " + errText.Split('\n')[0].Trim() : "scrcpy exited before connecting");
            }
            await startup;
            var relays = new List<Task>();
            try
            {
                foreach (var remote in ready)
                {
                    var local = await listener.AcceptTcpClientAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(20), ct);
                    local.NoDelay = true;
                    var stream = await remote.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
                    relays.Add(RelayAsync(local, stream, ct));
                }
                listener.Stop();
                var state = Wire.Object(
                    ("state", "streaming"),
                    ("session_id", Id),
                    ("control", control),
                    ("app", options.App),
                    ("desktop", options.Desktop),
                    ("desktop_mode", options.DesktopMode),
                    ("resizable", options.Resizable),
                    ("screen_off", options.ScreenOff));
                Parent.CompleteStreamStart(Id, state);
                host.PublishLocalState(Parent.DeviceId, "scrcpy", state);
                started.TrySetResult(state);
                await await Task.WhenAny(relays.Append(exited));
            }
            finally
            {
                done.TrySetResult();
                life.Cancel();
                try { await Task.WhenAll(relays); } catch { }
            }

            async Task StartupAsync()
            {
                await pipe.WaitForConnectionAsync(ct).WaitAsync(TimeSpan.FromSeconds(15), ct);
                var request = await Wire.ReadAsync(pipe, ct).WaitAsync(TimeSpan.FromSeconds(5), ct);
                Wire.Require(request.Str("version") == ScrcpyBootstrap.Version && request.Str("type") == "start" &&
                    System.Text.RegularExpressions.Regex.IsMatch(request.Str("scid"), "^[0-7][0-9a-f]{7}$"),
                    "Invalid scrcpy bootstrap");
                var startData = Wire.Object(
                    ("request_id", Id),
                    ("token", reserved),
                    ("scid", request.Str("scid")),
                    ("version", ScrcpyBootstrap.Version),
                    ("control", control));
                if (options.App.Length > 0) startData["app"] = options.App;
                if (options.Desktop) startData["desktop"] = true;
                if (options.DesktopMode.Length > 0) startData["desktop_mode"] = options.DesktopMode;
                if (options.Resizable) startData["resizable"] = true;
                if (options.ScreenOff) startData["screen_off"] = true;
                if (request.Str("new_display").Length > 0) startData["new_display"] = request.Str("new_display");

                var command = Parent.CommandAsync("scrcpy", "start", startData, Id, TimeSpan.FromSeconds(60), ct);
                _ = command.ContinueWith(t =>
                {
                    if (t.IsFaulted)
                    {
                        started.TrySetException(t.Exception!.GetBaseException());
                        life.Cancel();
                    }
                }, TaskScheduler.Default);
            }
        }
        catch (Exception e)
        {
            started.TrySetException(e);
            host.PublishLocalState(Parent.DeviceId, "scrcpy", Wire.Object(("state", ct.IsCancellationRequested ? "stopped" : "failed"), ("error", ct.IsCancellationRequested ? "" : e.Message)));
        }
        finally
        {
            listener.Stop();
            Dispose();
            try { await Parent.CommandAsync("scrcpy", "stop", Wire.Object(("session_id", Id)), timeout: TimeSpan.FromSeconds(3)); } catch { }
        }
    }

    private static async Task RelayAsync(TcpClient local, Stream remote, CancellationToken ct)
    {
        using (local)
        using (ct.Register(() => local.Dispose()))
        {
            var stream = local.GetStream();
            var a = stream.CopyToAsync(remote, 16384, ct);
            var b = remote.CopyToAsync(stream, 16384, ct);
            await await Task.WhenAny(a, b);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        life.Cancel();
        if (token != null) host.RemoveStream(token);
        try { if (viewer is { HasExited: false }) viewer.Kill(true); } catch { }
        viewer?.Dispose();
    }
}
