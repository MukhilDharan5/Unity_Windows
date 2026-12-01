using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Unity.Core;

/// <summary>Phone biometric authentication enrollment (DPAPI) and ECDSA P-256 verification across rotated TLS pins.</summary>
public sealed class PhoneAuthService : IDisposable
{
    public const string EnrollPrefix = "unity-pam-enroll-v1";
    public const string VerifyPrefix = "unity-pam-v1";

    public sealed record Enrollment(string DeviceId, string CredentialId, string PublicKeySpkiBase64, long EnrolledAtMs);
    public sealed record ChallengeAuthResult(
        bool Approved,
        bool BiometricVerified,
        bool DeviceUnavailable,
        string DeviceId,
        string CredentialId,
        string TlsFingerprint,
        string SignatureBase64,
        string Error);

    private readonly UnityHost host;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> pending = [];

    public PhoneAuthService(UnityHost host)
    {
        this.host = host;
        this.host.AuthResponseReceived += OnAuthResponse;
    }

    public Enrollment? GetEnrollment(string deviceId)
    {
        var raw = host.Store.ReadAuthCredential(deviceId);
        if (string.IsNullOrEmpty(raw)) return null;
        return JsonSerializer.Deserialize<Enrollment>(raw);
    }

    public void RemoveEnrollment(string deviceId) => host.Store.ForgetAuthCredential(deviceId);

    public Enrollment ImportEnrollment(string deviceId, string credentialId, string publicKeySpkiBase64, string? challengeNonce = null, string? enrollmentSignatureBase64 = null)
    {
        Wire.Require(host.Store.Find(deviceId) != null, "Pair this phone before enrolling phone authentication");
        Wire.Require(Wire.IsHex(credentialId, 32) || credentialId.Length is > 0 and <= 128 && !credentialId.Any(char.IsControl), "Invalid authentication credential identifier");
        byte[] spki;
        try { spki = Convert.FromBase64String(publicKeySpkiBase64); }
        catch { throw new InvalidDataException("Invalid P-256 SPKI public key"); }
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(spki, out _);
        Wire.Require(key.KeySize == 256, "Phone authentication requires a P-256 ECDSA key");

        if (!string.IsNullOrEmpty(challengeNonce) && !string.IsNullOrEmpty(enrollmentSignatureBase64))
        {
            Wire.Require(VerifyAcrossIdentities(key, EnrollPrefix, deviceId, credentialId, challengeNonce, enrollmentSignatureBase64), "Phone enrollment signature verification failed");
        }

        var record = new Enrollment(deviceId, credentialId, Convert.ToBase64String(spki), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        host.Store.SaveAuthCredential(deviceId, JsonSerializer.Serialize(record));
        return record;
    }

    public async Task<Enrollment> EnrollAsync(string deviceId, CancellationToken ct = default)
    {
        var session = host.Select(deviceId, "authentication");
        var nonce = Wire.Secret();
        var result = await session.CommandAsync("authentication", "enroll", Wire.Object(
            ("version", 1),
            ("nonce", nonce),
            ("tls_fingerprint", host.Store.Fingerprint),
            ("host_name", Environment.MachineName)), timeout: TimeSpan.FromSeconds(60), ct: ct);

        var credentialId = result.Str("credential_id");
        var spkiBase64 = result.Str("public_key");
        var signature = result.Str("signature");
        return ImportEnrollment(deviceId, credentialId, spkiBase64, signature.Length > 0 ? nonce : null, signature.Length > 0 ? signature : null);
    }

    public async Task<JsonObject> VerifyAsync(string deviceId, string reason = "Approve Unity action on Windows", CancellationToken ct = default)
    {
        Wire.Text(reason, 256);
        var enrollment = GetEnrollment(deviceId) ?? throw new InvalidDataException("Phone biometric authentication is not enrolled for this phone");
        var session = host.Select(deviceId, "authentication");
        var requestId = Wire.Id();
        var nonce = Wire.Secret();
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        Wire.Require(pending.Count < 16 && pending.TryAdd(requestId, tcs), "Too many pending authentication requests");
        try
        {
            await session.SendAsync(Wire.Object(
                ("type", "auth_request"),
                ("version", 1),
                ("id", requestId),
                ("credential_id", enrollment.CredentialId),
                ("nonce", nonce),
                ("reason", reason),
                ("host_name", Environment.MachineName),
                ("tls_fingerprint", host.Store.Fingerprint)), ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var response = await tcs.Task.WaitAsync(timeout.Token);
            Wire.Require(response.Bool("approved"), response.Str("error", "Phone authentication denied"));
            Wire.Require(response.Str("credential_id") == enrollment.CredentialId, "Mismatched phone authentication credential");
            var sigBase64 = response.Str("signature");
            Wire.Require(sigBase64.Length > 0, "Missing phone ECDSA signature");
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(enrollment.PublicKeySpkiBase64), out _);
            Wire.Require(VerifyAcrossIdentities(key, VerifyPrefix, deviceId, enrollment.CredentialId, nonce, sigBase64), "Phone ECDSA P-256 signature verification failed");
            return Wire.Object(("verified", true), ("device_id", deviceId), ("credential_id", enrollment.CredentialId));
        }
        finally
        {
            pending.TryRemove(requestId, out _);
        }
    }

    public async Task<ChallengeAuthResult> RequestExternalChallengeAsync(
        string deviceId,
        string requestId,
        string derivedNonce,
        string reason,
        bool requireBiometric,
        string accountName,
        string machineId,
        uint sessionId,
        CancellationToken ct = default)
    {
        var enrollment = GetEnrollment(deviceId);
        if (enrollment == null)
        {
            return new ChallengeAuthResult(false, false, true, deviceId, "", "", "", "Phone biometric authentication is not enrolled");
        }
        DeviceSession session;
        try
        {
            session = host.Select(deviceId, "authentication");
        }
        catch (Exception ex)
        {
            return new ChallengeAuthResult(false, false, true, deviceId, enrollment.CredentialId, "", "", ex.Message);
        }

        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (pending.Count >= 16 || !pending.TryAdd(requestId, tcs))
        {
            return new ChallengeAuthResult(false, false, true, deviceId, enrollment.CredentialId, "", "", "Too many pending authentication requests");
        }
        try
        {
            var pin = host.Store.Fingerprint;
            await session.SendAsync(Wire.Object(
                ("type", "auth_request"),
                ("version", 1),
                ("id", requestId),
                ("credential_id", enrollment.CredentialId),
                ("nonce", derivedNonce),
                ("reason", reason),
                ("host_name", Environment.MachineName),
                ("tls_fingerprint", pin),
                ("account", accountName),
                ("machine_id", machineId),
                ("session_id", (long)sessionId),
                ("require_biometric", requireBiometric)), ct);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, session.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var response = await tcs.Task.WaitAsync(timeout.Token);

            var approved = response.Bool("approved");
            var bio = response.Bool("biometric_verified") || response.Bool("biometric");
            var credId = response.Str("credential_id", enrollment.CredentialId);
            var sig = response.Str("signature");
            var err = response.Str("error");
            return new ChallengeAuthResult(approved, bio, false, deviceId, credId, pin, sig, err);
        }
        catch (OperationCanceledException)
        {
            return new ChallengeAuthResult(false, false, true, deviceId, enrollment.CredentialId, "", "", "Device disconnected or request cancelled");
        }
        catch (Exception ex)
        {
            return new ChallengeAuthResult(false, false, true, deviceId, enrollment.CredentialId, "", "", ex.Message);
        }
        finally
        {
            pending.TryRemove(requestId, out _);
        }
    }

    public bool VerifySignedChallenge(string deviceId, string nonce, string signatureBase64, string? explicitFingerprint = null)
    {
        var enrollment = GetEnrollment(deviceId) ?? throw new InvalidDataException("Phone authentication is not enrolled");
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(enrollment.PublicKeySpkiBase64), out _);
        if (!string.IsNullOrEmpty(explicitFingerprint))
            return host.AcceptsIdentity(explicitFingerprint) && VerifyWithPin(key, VerifyPrefix, deviceId, explicitFingerprint, enrollment.CredentialId, nonce, signatureBase64);
        return VerifyAcrossIdentities(key, VerifyPrefix, deviceId, enrollment.CredentialId, nonce, signatureBase64);
    }

    private bool VerifyAcrossIdentities(ECDsa key, string prefix, string deviceId, string credentialId, string nonce, string signatureBase64)
    {
        if (VerifyWithPin(key, prefix, deviceId, host.Store.Fingerprint, credentialId, nonce, signatureBase64))
            return true;
        foreach (var historicalPin in host.Metadata.Identities)
        {
            if (VerifyWithPin(key, prefix, deviceId, historicalPin, credentialId, nonce, signatureBase64))
                return true;
        }
        return false;
    }

    private static bool VerifyWithPin(ECDsa key, string prefix, string deviceId, string pin, string credentialId, string nonce, string signatureBase64)
    {
        byte[] signature;
        try { signature = Convert.FromBase64String(signatureBase64); }
        catch { return false; }
        var payload = Encoding.UTF8.GetBytes($"{prefix}:{deviceId}:{pin}:{credentialId}:{nonce}");
        if (key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            return true;
        return signature.Length == 64 && key.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }

    private void OnAuthResponse(DeviceSession session, JsonObject response)
    {
        var id = response.Str("id");
        if (Wire.IsHex(id, 32) && pending.TryRemove(id, out var tcs))
            tcs.TrySetResult((JsonObject)response.DeepClone());
    }

    public void Dispose()
    {
        host.AuthResponseReceived -= OnAuthResponse;
        foreach (var tcs in pending.Values) tcs.TrySetCanceled();
        pending.Clear();
    }
}
