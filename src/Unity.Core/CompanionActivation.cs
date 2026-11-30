using System.IO.Pipes;
using System.Text.Json.Nodes;

namespace Unity.Core;

/// <summary>Launch-only same-user IPC; it never exposes phone state or remote controls.</summary>
public sealed class CompanionActivation(string root, Action<JsonObject> launch) : IAsyncDisposable
{
    private readonly CancellationTokenSource life = new();
    private Task? server;
    public static string PipeName(string root) => LocalApi.PipeName(root) + ".Launch";
    public void Start() => server ??= Task.Run(ServeAsync);
    public static async Task SendAsync(string root, JsonObject request, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var pipe = new NamedPipeClientStream(".", PipeName(root), PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token); await Wire.WriteAsync(pipe, request, timeout.Token);
        Wire.Require((await Wire.ReadAsync(pipe, timeout.Token)).Bool("ok"), "Unity could not open the requested window");
    }
    private async Task ServeAsync()
    {
        while (!life.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName(root), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(life.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(life.Token); timeout.CancelAfter(TimeSpan.FromSeconds(3));
                var request = await Wire.ReadAsync(pipe, timeout.Token);
                Wire.Require(request.Str("app") is "unity" or "phone" or "messages" or "gallery" or "wellbeing" or "apps" or "devices" or "phone_app", "Unknown window");
                Wire.Text(request.Str("recipient"), 64); Wire.Text(request.Str("device"), 32);
                Wire.Text(request.Str("package"), 256); Wire.Text(request.Str("desktop_mode"), 32);
                launch(request); await Wire.WriteAsync(pipe, Wire.Object(("ok", true)), timeout.Token);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidDataException) { }
        }
    }
    public async ValueTask DisposeAsync()
    {
        life.Cancel(); if (server != null) { try { await server; } catch (OperationCanceledException) { } } life.Dispose();
    }
}
