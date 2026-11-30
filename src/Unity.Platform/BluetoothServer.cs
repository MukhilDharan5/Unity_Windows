using Unity.Core;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Radios;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace Unity.Platform;

public sealed class BluetoothServer(UnityHost host) : IDisposable
{
    private readonly List<(RfcommServiceProvider Provider, StreamSocketListener Listener)> services = [];
    private readonly CancellationTokenSource life = new();
    private readonly SemaphoreSlim restart = new(1);
    private Radio? radio;
    private Task? recovery;
    private readonly object lifecycle = new();
    private volatile bool advertising;
    public event Action? Changed;
    public string Status { get; private set; } = "Not started";
    public async Task StartAsync()
    {
        lock (lifecycle) recovery ??= RecoverAsync();
        await RebuildAsync();
    }
    private async Task RecoverAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try { while (await timer.WaitForNextTickAsync(life.Token)) if (!advertising) await RebuildAsync(); }
        catch (OperationCanceledException) { }
    }
    private void RadioChanged(Radio sender, object args)
    {
        // A rapid off/on sequence may be observed after the radio is already On.
        // The previous SDP registrations no longer prove that listeners are live.
        advertising = false; _ = RebuildAsync();
    }
    public async Task RestartAsync() { advertising = false; await RebuildAsync(); }
    private async Task RebuildAsync()
    {
        await restart.WaitAsync();
        try
        {
            if (life.IsCancellationRequested) return;
            if (advertising && radio?.State == RadioState.On) return;
            DisposeServices();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(timeout.Token);
            if (adapter == null || !adapter.IsClassicSupported) throw new IOException("No Bluetooth Classic adapter");
            var currentRadio = await adapter.GetRadioAsync().AsTask(timeout.Token);
            if (radio != currentRadio) { if (radio != null) radio.StateChanged -= RadioChanged; radio = currentRadio; if (radio != null) radio.StateChanged += RadioChanged; }
            if (radio != null && radio.State != RadioState.On) throw new IOException("Turn on Bluetooth in Windows Settings");
            for (int index = 1; index <= 3; index++)
            {
                var type = index == 1 ? "hello" : index == 2 ? "audio_hello" : "screen_hello";
                var uuid = Guid.Parse($"ab049870-6fb6-4d30-9b3c-19077027100{index}");
                var provider = await RfcommServiceProvider.CreateAsync(RfcommServiceId.FromUuid(uuid)).AsTask(timeout.Token);
                var listener = new StreamSocketListener();
                lock (lifecycle) { if (life.IsCancellationRequested) { listener.Dispose(); return; } services.Add((provider, listener)); }
                listener.ConnectionReceived += async (_, args) =>
                {
                    try { using var socket = args.Socket; using var duplex = new Duplex(socket.InputStream.AsStreamForRead(), socket.OutputStream.AsStreamForWrite());
                        await host.AcceptStreamAsync(duplex, "bluetooth", type, life.Token); }
                    catch (Exception e) { host.Report("Bluetooth: " + e.Message); }
                };
                await listener.BindServiceNameAsync(provider.ServiceId.AsString(), SocketProtectionLevel.BluetoothEncryptionWithAuthentication).AsTask(timeout.Token);
                using var writer = new DataWriter(); writer.WriteByte(0x25); var name = "Unity " + (index == 1 ? "Control" : index == 2 ? "Audio" : "Screen");
                writer.WriteByte((byte)name.Length); writer.WriteString(name); provider.SdpRawAttributes[0x100] = writer.DetachBuffer();
                lock (lifecycle) { if (life.IsCancellationRequested) return; provider.StartAdvertising(listener, false); }
            }
            advertising = true;
            Status = string.Join(":", BitConverter.GetBytes(adapter.BluetoothAddress).Take(6).Reverse().Select(b => b.ToString("X2")));
            host.Report("Bluetooth RFCOMM listening for Unity data, audio and screen connections");
        }
        catch (Exception e)
        {
            DisposeServices();
            var status = "Unavailable: " + e.Message;
            if (!life.IsCancellationRequested && Status != status) { Status = status; host.Report("Bluetooth " + Status); }
        }
        finally { restart.Release(); Changed?.Invoke(); }
    }
    private void DisposeServices() { lock (lifecycle) { advertising = false; foreach (var (provider, listener) in services) { try { provider.StopAdvertising(); } catch { } listener.Dispose(); } services.Clear(); } }
    public void Dispose() { life.Cancel(); if (radio != null) radio.StateChanged -= RadioChanged; DisposeServices(); }
    private sealed class Duplex(Stream input, Stream output) : Stream
    {
        private int disposed;
        public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] b, int o, int c) => input.Read(b, o, c);
        public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken ct = default) => input.ReadAsync(b, ct);
        public override void Write(byte[] b, int o, int c) => output.Write(b, o, c);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken ct = default) => output.WriteAsync(b, ct);
        public override void Flush() => output.Flush(); public override Task FlushAsync(CancellationToken ct) => output.FlushAsync(ct);
        public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException(); public override void SetLength(long n) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref disposed, 1) == 0)
            {
                try { input.Dispose(); }
                finally { output.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
