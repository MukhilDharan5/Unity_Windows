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
    private string? failureMessage;
    private int disposed;

    public static string Bundle => Path.Combine(AppContext.BaseDirectory, "scrcpy");
    public static bool Available => File.Exists(Path.Combine(Bundle, "scrcpy.exe")) && File.Exists(Path.Combine(AppContext.BaseDirectory, "Unity.Bridge.exe"));

    public ScrcpySession(UnityHost host, DeviceSession parent)
    {
        this.host = host;
        Parent = parent;
        life = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
    }

    internal void Fail(string error)
    {
        if (!string.IsNullOrWhiteSpace(error))
            Interlocked.CompareExchange(ref failureMessage, error, null);
        Dispose();
    }

    public Task RunAsync(bool control, TaskCompletionSource<JsonObject> started) =>
        RunAsync(new ScrcpyOptions(Control: control), started);

    public async Task RunAsync(ScrcpyOptions options, TaskCompletionSource<JsonObject> started)
    {
        // Android ScrcpyRequest.parse enforces app vs desktop exclusivity and control for virtual/screen-off modes.
        Wire.Require(!(options.Desktop && options.App.Length > 0), "Choose either an app window or Android Desktop, not both");
        var virtualDisplay = options.App.Length > 0 || options.Desktop;
        var control = options.Control;
        Wire.Require((!virtualDisplay && !options.ScreenOff) || control, "Virtual displays and turning off the phone screen require control enabled");

        Options = options;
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
                        ? options.DesktopMode == "samsung_dex" ? "Unity · Samsung DeX" : "Unity · Phone desktop"
                        : "Unity · Phone screen";

            foreach (var arg in new[]
            {
                "--serial=unity-" + Parent.DeviceId,
                "--no-audio",
                "--force-adb-forward",
                "--tunnel-port=" + ((IPEndPoint)listener.LocalEndpoint).Port,
                "--max-size=" + (virtualDisplay ? "2560" : "1280"),
                "--max-fps=30",
                "--video-bit-rate=4M",
                "--no-clipboard-autosync",
                "--window-title=" + title
            })
            {
                info.ArgumentList.Add(arg);
            }

            if (virtualDisplay)
            {
                var displaySpec = options.Desktop ? "1920x1080/160" : (options.Resizable ? "960x1280/160" : "1080x1920/420");
                info.ArgumentList.Add("--new-display=" + displaySpec);
                info.ArgumentList.Add("--no-power-on");
                info.ArgumentList.Add("--keep-active");
                info.ArgumentList.Add("--display-ime-policy=hide");
                if (!options.Desktop) info.ArgumentList.Add("--no-vd-system-decorations");
                if (options.Resizable) info.ArgumentList.Add("--flex-display");
                if (options.App.Length > 0)
                {
                    Wire.Require(PhoneAppShortcuts.IsSafePackage(options.App), "Invalid phone application package");
                    info.ArgumentList.Add("--start-app=" + options.App);
                }
            }
            else
            {
                info.ArgumentList.Add("--no-cleanup");
            }

            if (options.ScreenOff) info.ArgumentList.Add("--turn-screen-off");
            if (!control) info.ArgumentList.Add("--no-control");

            viewer = Process.Start(info) ?? throw new IOException("scrcpy viewer could not start");
            var stderr = viewer.StandardError.ReadToEndAsync(ct);
            var stdout = viewer.StandardOutput.ReadToEndAsync(ct);
            using var closePipe = ct.Register(() => pipe.Dispose());
            var startup = StartupAsync();
            var exited = viewer.WaitForExitAsync(ct);

            async Task<IOException> ViewerExitedExceptionAsync()
            {
                var errText = "";
                try { errText = (await stderr.WaitAsync(TimeSpan.FromMilliseconds(500))).Trim(); } catch { }
                if (errText.Length > 0) host.Report("scrcpy: " + errText[..Math.Min(512, errText.Length)]);
                var firstLine = errText.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
                return new IOException(firstLine.Length > 0 ? "scrcpy exited: " + firstLine : "scrcpy exited before connecting");
            }

            if (await Task.WhenAny(startup, exited) == exited)
                throw await ViewerExitedExceptionAsync();
            await startup;

            var relays = new List<Task>();
            try
            {
                foreach (var remote in ready)
                {
                    var localWait = listener.AcceptTcpClientAsync(ct).AsTask();
                    if (await Task.WhenAny(localWait, exited, Task.Delay(TimeSpan.FromSeconds(20), ct)) != localWait)
                    {
                        if (exited.IsCompleted) throw await ViewerExitedExceptionAsync();
                        ct.ThrowIfCancellationRequested();
                        throw new TimeoutException("scrcpy viewer did not connect to the local tunnel");
                    }
                    var local = await localWait;
                    local.NoDelay = true;

                    var streamWait = remote.Task;
                    if (await Task.WhenAny(streamWait, exited, Task.Delay(TimeSpan.FromSeconds(20), ct)) != streamWait)
                    {
                        local.Dispose();
                        if (exited.IsCompleted) throw await ViewerExitedExceptionAsync();
                        ct.ThrowIfCancellationRequested();
                        throw new TimeoutException("Phone did not open the scrcpy tunnel stream");
                    }
                    relays.Add(RelayAsync(local, await streamWait, ct));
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
                if (options.Desktop)
                {
                    startData["desktop"] = true;
                    startData["desktop_mode"] = options.DesktopMode == "samsung_dex" ? "samsung_dex" : "android";
                }
                if (virtualDisplay && options.Resizable) startData["resizable"] = true;
                if (options.ScreenOff) startData["screen_off"] = true;

                var command = Parent.CommandAsync("scrcpy", "start", startData, Id, TimeSpan.FromSeconds(60), ct);
                _ = command.ContinueWith(t =>
                {
                    if (t.IsFaulted)
                        Fail(t.Exception!.GetBaseException().Message);
                    else if (t.IsCanceled && Volatile.Read(ref failureMessage) == null)
                        Fail("The phone scrcpy startup command was canceled");
                }, TaskScheduler.Default);
            }
        }
        catch (Exception e)
        {
            var reason = Volatile.Read(ref failureMessage);
            var report = !string.IsNullOrEmpty(reason)
                ? new IOException(reason)
                : e is OperationCanceledException && ct.IsCancellationRequested
                    ? new IOException("scrcpy session was stopped before streaming started")
                    : e;
            started.TrySetException(report);
            host.Report("scrcpy failed: " + report.Message);
            host.PublishLocalState(Parent.DeviceId, "scrcpy", Wire.Object(("state", string.IsNullOrEmpty(reason) && ct.IsCancellationRequested ? "stopped" : "failed"), ("error", report.Message)));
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
