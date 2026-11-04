using System.IO.Pipes;
using Unity.Core;

internal static class FirefoxHost
{
    public static async Task RunAsync(string[] args)
    {
        Wire.Require(args.Length < 2 || args[1] == "session-continuity@local.invalid", "Unexpected Firefox extension");
        var root = Environment.GetEnvironmentVariable("UNITY_FIREFOX_STATE_DIR") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UnityWindows");
        using var pipe = new NamedPipeClientStream(".", FirefoxBridge.PipeName(root), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000);
        using var ct = new CancellationTokenSource();
        async Task Copy(Stream source, Stream target) { while (!ct.IsCancellationRequested) await NativeMessages.WriteAsync(target, await NativeMessages.ReadAsync(source, ct.Token), ct.Token); }
        var input = Copy(Console.OpenStandardInput(), pipe); var output = Copy(pipe, Console.OpenStandardOutput());
        try { await await Task.WhenAny(input, output); } finally { ct.Cancel(); pipe.Dispose(); }
    }
}
