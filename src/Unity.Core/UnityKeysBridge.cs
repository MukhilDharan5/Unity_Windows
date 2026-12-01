using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Unity.Core;

/// <summary>
/// Event-driven bridge between Unity (user session) and the Unity Keys Authentication Broker (UnityKeysSvc).
/// Syncs enrolled phone ECDSA P-256 public keys and services transaction-bound authentication challenges.
/// </summary>
public sealed class UnityKeysBridge : IAsyncDisposable
{
    public const string ProdPipeName = "UnityKeysSvc";

    private const int RequestSize = 9080;
    private const int ResponseSize = 33376;

    private const uint OpPing = 1;
    private const uint OpRegisterTrustedDevice = 11;
    private const uint OpRemoveTrustedDevice = 12;
    private const uint OpUnityBackendWaitChallenge = 14;
    private const uint OpUnityBackendSubmitResponse = 15;

    private readonly UnityHost host;
    private readonly PhoneAuthService auth;
    private readonly string pipeName;
    private CancellationTokenSource? cts;
    private Task? loopTask;

    public bool IsRunning => loopTask is { IsCompleted: false };
    public bool ServiceReachable { get; private set; }
    public string LastStatus { get; private set; } = "Inactive";

    public UnityKeysBridge(UnityHost host, PhoneAuthService auth, string? pipeNameOverride = null)
    {
        this.host = host;
        this.auth = auth;
        this.pipeName = pipeNameOverride ?? ProdPipeName;
    }

    public static bool IsUnityKeysInstalled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\UnityKeys", writable: false);
            return key != null;
        }
        catch
        {
            return false;
        }
    }

    public void Start()
    {
        if (cts != null) return;
        cts = new CancellationTokenSource();
        loopTask = Task.Run(() => RunLoopAsync(cts.Token));
    }

    public async Task<bool> PingAsync(CancellationToken ct = default)
    {
        var req = NewRequest(OpPing);
        var resp = await CallPipeAsync(req, 1000, ct);
        ServiceReachable = resp != null && resp[4] != 0;
        return ServiceReachable;
    }

    public async Task SyncEnrolledDevicesAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) return;
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? "";
        foreach (var phone in host.Store.Phones)
        {
            var enrollment = auth.GetEnrollment(phone.Id);
            if (enrollment == null) continue;
            await RegisterDeviceAsync(sid, phone.Id, phone.Name, enrollment.CredentialId,
                enrollment.PublicKeySpkiBase64, enrollment.EnrolledAtMs, ct);
        }
    }

    public async Task<bool> RegisterDeviceAsync(
        string accountSid,
        string deviceId,
        string deviceName,
        string credentialId,
        string publicKeySpkiBase64,
        long registeredUtcMs,
        CancellationToken ct = default)
    {
        var req = NewRequest(OpRegisterTrustedDevice);
        WriteWString(req, 4124, accountSid, 128);

        const int devOff = 7056;
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(devOff, 4), 1);
        WriteWString(req, devOff + 4, deviceId, 65);
        WriteWString(req, devOff + 134, deviceName, 128);
        WriteWString(req, devOff + 390, credentialId, 129);
        WriteAscii(req, devOff + 648, publicKeySpkiBase64, 256);
        BinaryPrimitives.WriteUInt64LittleEndian(req.AsSpan(devOff + 904, 8), (ulong)Math.Max(0, registeredUtcMs));

        var resp = await CallPipeAsync(req, 2000, ct);
        return resp != null && resp[4] != 0;
    }

    public async Task<bool> UnregisterDeviceAsync(string accountSid, string deviceId, CancellationToken ct = default)
    {
        var req = NewRequest(OpRemoveTrustedDevice);
        WriteWString(req, 4124, accountSid, 128);
        WriteWString(req, 7056 + 4, deviceId, 65);
        var resp = await CallPipeAsync(req, 2000, ct);
        return resp != null && resp[4] != 0;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        var sessionId = (uint)Process.GetCurrentProcess().SessionId;
        var synced = false;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!synced)
                {
                    if (await PingAsync(ct))
                    {
                        await SyncEnrolledDevicesAsync(ct);
                        synced = true;
                        LastStatus = "Connected to UnityKeysSvc";
                    }
                    else
                    {
                        LastStatus = IsUnityKeysInstalled() ? "Waiting for UnityKeysSvc" : "Unity Keys not installed";
                        await Task.Delay(5000, ct);
                        continue;
                    }
                }

                // Event-driven long-poll: UnityKeysSvc blocks on a condition variable until a challenge arrives.
                var waitReq = NewRequest(OpUnityBackendWaitChallenge);
                BinaryPrimitives.WriteUInt32LittleEndian(waitReq.AsSpan(12, 4), sessionId);
                if (OperatingSystem.IsWindows())
                {
                    WriteWString(waitReq, 4124, WindowsIdentity.GetCurrent().User?.Value ?? "", 128);
                }

                var resp = await CallPipeAsync(waitReq, 25000, ct);
                if (resp == null)
                {
                    ServiceReachable = false;
                    synced = false;
                    await Task.Delay(2000, ct);
                    continue;
                }

                ServiceReachable = true;
                var txId = BinaryPrimitives.ReadUInt64LittleEndian(resp.AsSpan(32, 8));
                if (txId == 0) continue;

                await HandleChallengeAsync(resp, sessionId, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LastStatus = ex.Message;
                await Task.Delay(2000, ct);
            }
        }
    }

    private async Task HandleChallengeAsync(byte[] waitResp, uint sessionId, CancellationToken ct)
    {
        const int chOff = 2720;
        var txId = BinaryPrimitives.ReadUInt64LittleEndian(waitResp.AsSpan(chOff + 8, 8));
        if (txId == 0) return;

        var requireBio = waitResp[chOff + 20] != 0;
        var requestId = ReadAscii(waitResp, chOff + 40, 65);
        var derivedNonce = ReadAscii(waitResp, chOff + 105, 65);
        var accountName = ReadWString(waitResp, chOff + 426, 256);
        var machineId = ReadWString(waitResp, chOff + 938, 128);
        var reason = ReadWString(waitResp, chOff + 1194, 256);
        if (string.IsNullOrWhiteSpace(reason)) reason = "Approve Windows Unlock via Unity Keys";

        // Find an enrolled, currently connected trusted phone.
        string? targetPhoneId = null;
        foreach (var phone in host.Store.Phones)
        {
            if (auth.GetEnrollment(phone.Id) == null) continue;
            try
            {
                host.Select(phone.Id, "authentication");
                targetPhoneId = phone.Id;
                break;
            }
            catch
            {
                // Try next paired phone.
            }
        }

        PhoneAuthService.ChallengeAuthResult result;
        if (targetPhoneId == null)
        {
            result = new PhoneAuthService.ChallengeAuthResult(
                false, false, true, "", "", "", "", "No connected & enrolled Unity phone available");
        }
        else
        {
            result = await auth.RequestExternalChallengeAsync(
                targetPhoneId, requestId, derivedNonce, reason, requireBio, accountName, machineId, sessionId, ct);
        }

        await SubmitChallengeResponseAsync(txId, sessionId, requestId, result, ct);
    }

    private async Task SubmitChallengeResponseAsync(
        ulong txId,
        uint sessionId,
        string requestId,
        PhoneAuthService.ChallengeAuthResult result,
        CancellationToken ct)
    {
        var req = NewRequest(OpUnityBackendSubmitResponse);
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(12, 4), sessionId);
        if (OperatingSystem.IsWindows())
        {
            WriteWString(req, 4124, WindowsIdentity.GetCurrent().User?.Value ?? "", 128);
        }

        const int drOff = 7968;
        BinaryPrimitives.WriteUInt32LittleEndian(req.AsSpan(drOff, 4), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(req.AsSpan(drOff + 8, 8), txId);
        req[drOff + 16] = result.Approved ? (byte)1 : (byte)0;
        req[drOff + 17] = result.BiometricVerified ? (byte)1 : (byte)0;
        req[drOff + 18] = result.DeviceUnavailable ? (byte)1 : (byte)0;
        WriteAscii(req, drOff + 19, requestId, 65);
        WriteAscii(req, drOff + 84, result.DeviceId, 65);
        WriteAscii(req, drOff + 149, result.CredentialId, 129);
        WriteAscii(req, drOff + 278, result.TlsFingerprint, 65);
        WriteAscii(req, drOff + 343, result.SignatureBase64, 256);
        WriteWString(req, drOff + 600, result.Error, 256);

        await CallPipeAsync(req, 3000, ct);
    }

    private async Task<byte[]?> CallPipeAsync(byte[] request, int timeoutMs, CancellationToken ct)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeoutMs, ct);
            await pipe.WriteAsync(request, ct);
            await pipe.FlushAsync(ct);

            var resp = new byte[ResponseSize];
            var total = 0;
            while (total < resp.Length)
            {
                var n = await pipe.ReadAsync(resp.AsMemory(total, resp.Length - total), ct);
                if (n == 0) return null;
                total += n;
            }
            return resp;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static byte[] NewRequest(uint op)
    {
        var buf = new byte[RequestSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), op);
        return buf;
    }

    private static void WriteWString(byte[] buf, int offset, string value, int maxChars)
    {
        if (string.IsNullOrEmpty(value)) return;
        var chars = value.Length >= maxChars ? value[..(maxChars - 1)] : value;
        Encoding.Unicode.GetBytes(chars, buf.AsSpan(offset, (maxChars - 1) * 2));
    }

    private static string ReadWString(byte[] buf, int offset, int maxChars)
    {
        var span = buf.AsSpan(offset, maxChars * 2);
        var end = 0;
        while (end + 1 < span.Length && (span[end] != 0 || span[end + 1] != 0))
            end += 2;
        return end == 0 ? "" : Encoding.Unicode.GetString(span[..end]);
    }

    private static void WriteAscii(byte[] buf, int offset, string value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value)) return;
        var bytes = Encoding.UTF8.GetBytes(value);
        var count = Math.Min(bytes.Length, maxBytes - 1);
        bytes.AsSpan(0, count).CopyTo(buf.AsSpan(offset, count));
    }

    private static string ReadAscii(byte[] buf, int offset, int maxBytes)
    {
        var span = buf.AsSpan(offset, maxBytes);
        var nul = span.IndexOf((byte)0);
        var len = nul >= 0 ? nul : maxBytes;
        return len == 0 ? "" : Encoding.UTF8.GetString(span[..len]);
    }

    public async ValueTask DisposeAsync()
    {
        if (cts != null)
        {
            cts.Cancel();
            if (loopTask != null)
            {
                try { await loopTask; } catch { }
            }
            cts.Dispose();
            cts = null;
        }
    }
}
