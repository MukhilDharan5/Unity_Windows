using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Net.Sockets;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Unity.Core;

namespace Unity.Platform;

/// <summary>Receives phone camera JPEG and phone microphone 48 kHz mono PCM into DirectShow shared memory and optional WASAPI output.</summary>
public sealed class PhoneInputService : IDisposable
{
    public const string CameraClsid = "{9A7C2F10-4D3B-4A89-9E5F-0A1B2C3D4E01}";
    public const string MicClsid = "{9A7C2F10-4D3B-4A89-9E5F-0A1B2C3D4E02}";
    public const int CameraWidth = 640;
    public const int CameraHeight = 480;
    public const int CameraBytes = CameraWidth * CameraHeight * 3;
    public const int MicFrameBytes = 960;
    public const int MicSlots = 256;

    private readonly UnityHost host;
    private readonly MemoryMappedFile cameraShm;
    private readonly MemoryMappedViewAccessor cameraView;
    private readonly MemoryMappedFile micShm;
    private readonly MemoryMappedViewAccessor micView;
    private readonly object cameraGate = new();
    private readonly object micGate = new();
    private CancellationTokenSource? cameraLife, micLife;
    private long cameraSeq, micWriteSeq;
    private string activeCameraDevice = "", activeMicDevice = "";

    public event Action<byte[]>? CameraFrameReceived;
    public event Action<double>? MicLevelUpdated;
    public string? SelectedMicSinkDeviceId { get; set; }

    public PhoneInputService(UnityHost host)
    {
        this.host = host;
        cameraShm = MemoryMappedFile.CreateOrOpen("Local\\UnityVirtualCameraV1", 64 + CameraBytes);
        cameraView = cameraShm.CreateViewAccessor(0, 64 + CameraBytes);
        InitCameraHeader(false);

        micShm = MemoryMappedFile.CreateOrOpen("Local\\UnityVirtualMicV1", 64 + MicSlots * MicFrameBytes);
        micView = micShm.CreateViewAccessor(0, 64 + MicSlots * MicFrameBytes);
        InitMicHeader(false);

        TryAutoRegisterVirtualDevices();
    }

    public static bool IsVirtualDevicesRegistered()
    {
        try
        {
            using var camKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{CameraClsid}\InprocServer32");
            using var micKey = Registry.CurrentUser.OpenSubKey($@"Software\Classes\CLSID\{MicClsid}\InprocServer32");
            var camPath = camKey?.GetValue("") as string;
            var micPath = micKey?.GetValue("") as string;
            return !string.IsNullOrEmpty(camPath) && File.Exists(camPath) &&
                   !string.IsNullOrEmpty(micPath) && File.Exists(micPath);
        }
        catch { return false; }
    }

    public static string? LocateVirtualDevicesDll()
    {
        foreach (var candidate in new[]
        {
            Path.Combine(AppContext.BaseDirectory, "UnityVirtualDevices.dll"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "native", "virtual_devices", "UnityVirtualDevices.dll")),
            Path.Combine(Directory.GetCurrentDirectory(), "native", "virtual_devices", "UnityVirtualDevices.dll"),
        })
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static bool TryAutoRegisterVirtualDevices()
    {
        var dll = LocateVirtualDevicesDll();
        if (dll == null) return false;
        return InvokeDllRegistration(dll, register: true);
    }

    public static bool TryUnregisterVirtualDevices()
    {
        var dll = LocateVirtualDevicesDll();
        if (dll == null) return false;
        return InvokeDllRegistration(dll, register: false);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibrary(string lpFileName);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string procName);
    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr hModule);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DllRegDelegate();

    private static bool InvokeDllRegistration(string dllPath, bool register)
    {
        var mod = LoadLibrary(dllPath);
        if (mod == IntPtr.Zero) return false;
        try
        {
            var proc = GetProcAddress(mod, register ? "DllRegisterServer" : "DllUnregisterServer");
            if (proc == IntPtr.Zero) return false;
            var fn = Marshal.GetDelegateForFunctionPointer<DllRegDelegate>(proc);
            return fn() >= 0;
        }
        catch { return false; }
        finally { FreeLibrary(mod); }
    }

    public static IReadOnlyList<(string Id, string Name, bool IsVirtualCable)> VirtualAudioSinks()
    {
        var list = new List<(string Id, string Name, bool IsVirtualCable)>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                var virtualCable = dev.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) ||
                    dev.FriendlyName.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase) ||
                    dev.FriendlyName.Contains("Virtual", StringComparison.OrdinalIgnoreCase);
                list.Add((dev.ID, dev.FriendlyName, virtualCable));
            }
        }
        catch { }
        return list.OrderByDescending(x => x.IsVirtualCable).ThenBy(x => x.Name).ToArray();
    }

    public async Task<JsonObject> StartCameraAsync(string deviceId, string lens = "back", CancellationToken ct = default)
    {
        Wire.Require(lens is "back" or "front", "Choose back or front phone camera");
        if (cameraLife != null) await StopCameraAsync(deviceId, sendStop: true);

        var session = host.Select(deviceId, "camera", "lan");
        var life = new CancellationTokenSource();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? token = null;
        token = host.ReserveStream(session, "input_hello", async (stream, streamCt) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(life.Token, streamCt);
            await Wire.WriteAsync(stream, Wire.Object(("type", "ready")), linked.Token);
            InitCameraHeader(true);
            try
            {
                var header = new byte[4];
                while (!linked.Token.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(header, linked.Token);
                    var len = BinaryPrimitives.ReadUInt32BigEndian(header);
                    Wire.Require(len is > 16 and <= Wire.MaxFrame, "Invalid phone camera frame size");
                    var jpeg = new byte[len];
                    await stream.ReadExactlyAsync(jpeg, linked.Token);
                    _ = Wire.Jpeg(jpeg, 1920, 1920 * 1080, Wire.MaxFrame);
                    WriteCameraJpegFrame(jpeg);
                    CameraFrameReceived?.Invoke(jpeg);
                    ready.TrySetResult();
                }
            }
            catch (OperationCanceledException) { }
            catch (EndOfStreamException) { }
            finally
            {
                InitCameraHeader(false);
                host.PublishLocalState(deviceId, "camera", Wire.Object(("state", "stopped"), ("lens", lens)));
            }
        });

        lock (cameraGate) { cameraLife = life; activeCameraDevice = deviceId; }
        host.PublishLocalState(deviceId, "camera", Wire.Object(("state", "starting"), ("lens", lens)));

        try
        {
            var res = await session.CommandAsync("camera", "start", Wire.Object(
                ("token", token), ("lens", lens), ("transport", "lan")), timeout: TimeSpan.FromSeconds(15), ct: ct);
            await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(5), ct));
            host.PublishLocalState(deviceId, "camera", Wire.Object(("state", "streaming"), ("lens", lens)));
            return res;
        }
        catch
        {
            host.RemoveStream(token);
            await StopCameraAsync(deviceId, sendStop: false);
            throw;
        }
    }

    public async Task<JsonObject> StopCameraAsync(string deviceId, bool sendStop = true)
    {
        CancellationTokenSource? life;
        lock (cameraGate)
        {
            life = cameraLife;
            cameraLife = null;
            activeCameraDevice = "";
        }
        life?.Cancel();
        life?.Dispose();
        InitCameraHeader(false);
        host.PublishLocalState(deviceId, "camera", Wire.Object(("state", "stopped")));
        if (!sendStop) return Wire.Object(("state", "stopped"));
        try
        {
            var session = host.Select(deviceId, "camera", "auto");
            return await session.CommandAsync("camera", "stop", timeout: TimeSpan.FromSeconds(5));
        }
        catch { return Wire.Object(("state", "stopped")); }
    }

    public async Task<JsonObject> StartMicrophoneAsync(string deviceId, CancellationToken ct = default)
    {
        if (micLife != null) await StopMicrophoneAsync(deviceId, sendStop: true);
        var session = host.Select(deviceId, "microphone", "lan");
        var life = new CancellationTokenSource();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = host.ReserveStream(session, "input_hello", async (stream, streamCt) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(life.Token, streamCt);
            await Wire.WriteAsync(stream, Wire.Object(("type", "ready")), linked.Token);
            InitMicHeader(true);

            WasapiPlayer? sinkOut = null;
            BufferedWaveProvider? sinkBuffer = null;
            try
            {
                if (!string.IsNullOrEmpty(SelectedMicSinkDeviceId))
                {
                    using var enumerator = new MMDeviceEnumerator();
                    var target = enumerator.GetDevice(SelectedMicSinkDeviceId);
                    sinkBuffer = new BufferedWaveProvider(new WaveFormat(48000, 16, 1), TimeSpan.FromMilliseconds(250)) { DiscardOnBufferOverflow = true };
                    sinkOut = new WasapiPlayerBuilder().WithDevice(target).WithLatency(20).WithMmcssThreadPriority().Build();
                    sinkOut.Init(sinkBuffer);
                    sinkOut.Play();
                }

                var packet = new byte[8 + MicFrameBytes];
                long prevSeq = -1;
                while (!linked.Token.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(packet, linked.Token);
                    var seq = BinaryPrimitives.ReadInt64BigEndian(packet);
                    Wire.Require(seq > prevSeq, "Phone microphone packet sequence regressed");
                    prevSeq = seq;
                    WriteMicFrame(packet.AsSpan(8, MicFrameBytes));
                    sinkBuffer?.AddSamples(packet, 8, MicFrameBytes);
                    MicLevelUpdated?.Invoke(ComputeRms(packet.AsSpan(8, MicFrameBytes)));
                    ready.TrySetResult();
                }
            }
            catch (OperationCanceledException) { }
            catch (EndOfStreamException) { }
            finally
            {
                sinkOut?.Stop();
                sinkOut?.Dispose();
                InitMicHeader(false);
                MicLevelUpdated?.Invoke(0);
                host.PublishLocalState(deviceId, "microphone", Wire.Object(("state", "stopped")));
            }
        });

        lock (micGate) { micLife = life; activeMicDevice = deviceId; }
        host.PublishLocalState(deviceId, "microphone", Wire.Object(("state", "starting")));

        try
        {
            var res = await session.CommandAsync("microphone", "start", Wire.Object(
                ("token", token), ("transport", "lan"), ("rate", 48000), ("channels", 1), ("frames", 480), ("format", "s16le")),
                timeout: TimeSpan.FromSeconds(15), ct: ct);
            await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(5), ct));
            host.PublishLocalState(deviceId, "microphone", Wire.Object(("state", "streaming")));
            return res;
        }
        catch
        {
            host.RemoveStream(token);
            await StopMicrophoneAsync(deviceId, sendStop: false);
            throw;
        }
    }

    public async Task<JsonObject> StopMicrophoneAsync(string deviceId, bool sendStop = true)
    {
        CancellationTokenSource? life;
        lock (micGate)
        {
            life = micLife;
            micLife = null;
            activeMicDevice = "";
        }
        life?.Cancel();
        life?.Dispose();
        InitMicHeader(false);
        MicLevelUpdated?.Invoke(0);
        host.PublishLocalState(deviceId, "microphone", Wire.Object(("state", "stopped")));
        if (!sendStop) return Wire.Object(("state", "stopped"));
        try
        {
            var session = host.Select(deviceId, "microphone", "auto");
            return await session.CommandAsync("microphone", "stop", timeout: TimeSpan.FromSeconds(5));
        }
        catch { return Wire.Object(("state", "stopped")); }
    }

    public void WriteCameraJpegFrame(byte[] jpegBytes)
    {
        using var ms = new MemoryStream(jpegBytes);
        using var src = new Bitmap(ms);
        using var scaled = new Bitmap(CameraWidth, CameraHeight, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(scaled))
        {
            g.Clear(Color.FromArgb(22, 28, 36));
            var scale = Math.Min((double)CameraWidth / Math.Max(1, src.Width), (double)CameraHeight / Math.Max(1, src.Height));
            var w = (int)Math.Round(src.Width * scale);
            var h = (int)Math.Round(src.Height * scale);
            var x = (CameraWidth - w) / 2;
            var y = (CameraHeight - h) / 2;
            g.DrawImage(src, x, y, w, h);
        }

        // DirectShow RGB24 (biHeight > 0) uses bottom-up scanlines.
        var bits = scaled.LockBits(new Rectangle(0, 0, CameraWidth, CameraHeight), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var dst = new byte[CameraBytes];
            var stride = CameraWidth * 3;
            for (var row = 0; row < CameraHeight; row++)
            {
                var srcRow = bits.Scan0 + row * bits.Stride;
                var dstOffset = (CameraHeight - 1 - row) * stride;
                Marshal.Copy(srcRow, dst, dstOffset, stride);
            }
            lock (cameraGate)
            {
                cameraView.WriteArray(64, dst, 0, dst.Length);
                cameraSeq++;
                cameraView.Write(12, (uint)(CameraWidth * 3)); // stride
                cameraView.Write(16, 1u); // active = 1
                cameraView.Write(24, cameraSeq);
                cameraView.Write(32, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            }
        }
        finally { scaled.UnlockBits(bits); }
    }

    public void WriteMicFrame(ReadOnlySpan<byte> pcm960)
    {
        if (pcm960.Length != MicFrameBytes) return;
        var slot = (int)(micWriteSeq % MicSlots);
        var buf = pcm960.ToArray();
        lock (micGate)
        {
            micView.WriteArray(64 + slot * MicFrameBytes, buf, 0, MicFrameBytes);
            micWriteSeq++;
            micView.Write(12, 1u); // active = 1
            micView.Write(16, micWriteSeq);
        }
    }

    private void InitCameraHeader(bool active)
    {
        lock (cameraGate)
        {
            cameraView.Write(0, 0x55564331u);
            cameraView.Write(4, (uint)CameraWidth);
            cameraView.Write(8, (uint)CameraHeight);
            cameraView.Write(12, (uint)(CameraWidth * 3));
            cameraView.Write(16, active ? 1u : 0u);
        }
    }

    private void InitMicHeader(bool active)
    {
        lock (micGate)
        {
            micView.Write(0, 0x55564D31u);
            micView.Write(4, 48000u);
            micView.Write(8, (ushort)1);
            micView.Write(10, (ushort)16);
            micView.Write(12, active ? 1u : 0u);
        }
    }

    private static double ComputeRms(ReadOnlySpan<byte> pcm)
    {
        double sum = 0;
        var samples = pcm.Length / 2;
        for (var i = 0; i < samples; i++)
        {
            var s = BinaryPrimitives.ReadInt16LittleEndian(pcm.Slice(i * 2, 2)) / 32768.0;
            sum += s * s;
        }
        return samples > 0 ? Math.Min(1.0, Math.Sqrt(sum / samples) * 2.5) : 0;
    }

    public void Dispose()
    {
        cameraLife?.Cancel();
        micLife?.Cancel();
        cameraLife?.Dispose();
        micLife?.Dispose();
        cameraView.Dispose();
        cameraShm.Dispose();
        micView.Dispose();
        micShm.Dispose();
    }
}
