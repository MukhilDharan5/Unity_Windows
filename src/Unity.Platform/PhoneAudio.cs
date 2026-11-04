using System.Buffers.Binary;
using NAudio.Wave;
using Unity.Core;

namespace Unity.Platform;

/// <summary>Bounded real-time playback. Discard queued old audio instead of accumulating delay.</summary>
public static class PhoneAudio
{
    public static async Task ReceiveAsync(Stream stream, bool mono, Action started, CancellationToken ct)
    {
        var format = new WaveFormat(mono ? 16000 : 48000, 16, mono ? 1 : 2);
        var buffer = new BufferedWaveProvider(format, TimeSpan.FromMilliseconds(120)) { DiscardOnBufferOverflow = true, ReadFully = true };
        await using var output = new WasapiPlayerBuilder().WithLatency(30).WithMmcssThreadPriority().Build();
        var failed = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, e) => { if (e.Exception != null) failed.TrySetResult(e.Exception); };
        output.Init(buffer); output.Play();
        try
        {
            await Wire.WriteAsync(stream, Wire.Object(("type", "ready")), ct);
            var packet = new byte[8 + (mono ? 320 : 1920)]; long previous = -1; bool first = true;
            while (!ct.IsCancellationRequested)
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(5));
                var read = stream.ReadExactlyAsync(packet, deadline.Token).AsTask();
                if (await Task.WhenAny(read, failed.Task) == failed.Task) { deadline.Cancel(); try { await read; } catch { } throw await failed.Task; }
                await read;
                ValidatePacket(packet, ref previous);
                if (buffer.BufferedDuration > TimeSpan.FromMilliseconds(80)) buffer.ClearBuffer();
                buffer.AddSamples(packet.AsSpan(8));
                if (first) { first = false; started(); }
            }
        }
        finally { output.Stop(); buffer.ClearBuffer(); }
    }
    public static void ValidatePacket(ReadOnlySpan<byte> packet, ref long previous)
    {
        Wire.Require(packet.Length is 328 or 1928, "Invalid PCM packet size");
        var sequence = BinaryPrimitives.ReadInt64BigEndian(packet);
        Wire.Require(sequence >= 0 && sequence > previous, "Stale phone audio packet"); previous = sequence;
    }
}
