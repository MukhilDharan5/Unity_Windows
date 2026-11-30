using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Channels;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;

namespace Unity.Core;

/// <summary>TLS 1.3 on both OS generations; never falls back to TLS 1.2.</summary>
public static class TlsTransport
{
    public static string Backend => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Windows Schannel" : "Bouncy Castle TLS 1.3";

    public static async Task<Stream> AcceptAsync(Stream raw, X509Certificate2 certificate, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return await PortableTlsStream.AcceptAsync(raw, certificate, ct).ConfigureAwait(false);
        var tls = new SslStream(raw, false);
        try
        {
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls13,
                ClientCertificateRequired = false, AllowRenegotiation = false, AllowTlsResume = false
            }, ct).ConfigureAwait(false);
            return tls;
        }
        catch { await tls.DisposeAsync(); throw; }
    }

    // Also used by the protocol test peer on Windows 10, where SslStream has no TLS 1.3.
    public static Task<Stream> ConnectAsync(Stream raw, string fingerprint, CancellationToken ct = default) =>
        PortableTlsStream.ConnectAsync(raw, fingerprint, ct);
}

/// <summary>
/// Async adapter for Bouncy Castle's nonblocking TLS API. One bounded input queue
/// applies backpressure; one output pump preserves record order across both directions.
/// All protocol calls are serialized and crypto never holds a lock during network I/O.
/// </summary>
internal sealed class PortableTlsStream : Stream
{
    private sealed record Output(byte[] Bytes, TaskCompletionSource Sent);
    private readonly Stream raw;
    private readonly TlsProtocol protocol;
    private readonly object gate = new();
    private readonly CancellationTokenSource life = new();
    private readonly Channel<byte[]> input = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(4) { SingleWriter = true, SingleReader = true });
    private readonly Channel<Output> output = Channel.CreateBounded<Output>(new BoundedChannelOptions(8) { SingleReader = true });
    private readonly TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim reader = new(1), writer = new(1);
    private byte[]? current;
    private int offset, disposed;
    private Exception? failure;

    private PortableTlsStream(Stream raw, TlsProtocol protocol) { this.raw = raw; this.protocol = protocol; }

    internal static async Task<Stream> AcceptAsync(Stream raw, X509Certificate2 certificate, CancellationToken ct)
    {
        var protocol = new TlsServerProtocol();
        var stream = new PortableTlsStream(raw, protocol);
        try { protocol.Accept(new Server(certificate)); await stream.StartAsync(ct).ConfigureAwait(false); return stream; }
        catch { stream.Dispose(); throw; }
    }
    internal static async Task<Stream> ConnectAsync(Stream raw, string pin, CancellationToken ct)
    {
        Wire.Require(Wire.IsHex(pin, 64), "Invalid certificate fingerprint");
        var protocol = new TlsClientProtocol();
        var stream = new PortableTlsStream(raw, protocol);
        try { protocol.Connect(new Client(pin)); await stream.StartAsync(ct).ConfigureAwait(false); return stream; }
        catch { stream.Dispose(); throw; }
    }
    private async Task StartAsync(CancellationToken ct)
    {
        using var cancel = ct.Register(Dispose);
        Task first;
        lock (gate) first = QueueOutput();
        _ = PumpOutputAsync();
        _ = PumpInputAsync();
        await first.WaitAsync(ct).ConfigureAwait(false);
        await connected.Task.WaitAsync(ct).ConfigureAwait(false);
    }
    // Called under gate, so records enter the channel in their exact TLS order.
    private Task QueueOutput()
    {
        var count = protocol.GetAvailableOutputBytes();
        if (count == 0) return Task.CompletedTask;
        var bytes = new byte[count]; protocol.ReadOutput(bytes, 0, count);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!output.Writer.TryWrite(new(bytes, sent))) throw new IOException("TLS output queue is full");
        return sent.Task;
    }
    private async Task PumpOutputAsync()
    {
        Output? active = null;
        try
        {
            await foreach (var block in output.Reader.ReadAllAsync(life.Token).ConfigureAwait(false))
            {
                active = block;
                await raw.WriteAsync(block.Bytes, life.Token).ConfigureAwait(false);
                await raw.FlushAsync(life.Token).ConfigureAwait(false);
                block.Sent.TrySetResult(); active = null;
            }
        }
        catch (Exception e) { active?.Sent.TrySetException(e); Fail(e); }
        finally { while (output.Reader.TryRead(out var block)) block.Sent.TrySetException(failure ?? new IOException("TLS connection closed")); }
    }
    private async Task PumpInputAsync()
    {
        try
        {
            var buffer = new byte[16 * 1024];
            while (true)
            {
                var count = await raw.ReadAsync(buffer, life.Token).ConfigureAwait(false);
                if (count == 0)
                {
                    lock (gate) if (!protocol.IsClosed) throw new EndOfStreamException("TLS peer closed without close_notify");
                    break;
                }
                byte[]? plaintext = null; Task sent; bool closed;
                lock (gate)
                {
                    protocol.OfferInput(buffer, 0, count);
                    sent = QueueOutput();
                    if (protocol.IsConnected) connected.TrySetResult();
                    var available = protocol.GetAvailableInputBytes();
                    if (available > 0) { plaintext = new byte[available]; protocol.ReadInput(plaintext, 0, available); }
                    closed = protocol.IsClosed;
                }
                await sent.ConfigureAwait(false);
                if (plaintext != null) await input.Writer.WriteAsync(plaintext, life.Token).ConfigureAwait(false);
                if (closed) break;
            }
            input.Writer.TryComplete();
        }
        catch (Exception e) { Fail(e); }
    }
    private void Fail(Exception e)
    {
        Interlocked.CompareExchange(ref failure, e, null);
        connected.TrySetException(e); input.Writer.TryComplete(e); output.Writer.TryComplete(e);
        life.Cancel(); raw.Dispose();
    }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        if (buffer.IsEmpty) return 0;
        using var cancel = ct.Register(Dispose);
        await reader.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (current == null || offset == current.Length)
            {
                if (!await input.Reader.WaitToReadAsync(ct).ConfigureAwait(false)) return 0;
                current = await input.Reader.ReadAsync(ct).ConfigureAwait(false); offset = 0;
            }
            var count = Math.Min(buffer.Length, current.Length - offset);
            current.AsMemory(offset, count).CopyTo(buffer); offset += count; return count;
        }
        finally { reader.Release(); }
    }
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
    {
        using var cancel = ct.Register(Dispose);
        await writer.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (!buffer.IsEmpty)
            {
                var count = Math.Min(buffer.Length, 16 * 1024); Task sent;
                lock (gate)
                {
                    ObjectDisposedException.ThrowIf(disposed != 0, this);
                    protocol.WriteApplicationData(buffer.Span[..count]); sent = QueueOutput();
                }
                await sent.WaitAsync(ct).ConfigureAwait(false); buffer = buffer[count..];
            }
        }
        catch (Exception e) { Fail(e); throw; }
        finally { writer.Release(); }
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref disposed, 1) == 0) Fail(new ObjectDisposedException(nameof(PortableTlsStream)));
        base.Dispose(disposing);
    }
    public override bool CanRead => disposed == 0;
    public override bool CanWrite => disposed == 0;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] b, int o, int c) => ReadAsync(b.AsMemory(o, c)).AsTask().GetAwaiter().GetResult();
    public override void Write(byte[] b, int o, int c) => WriteAsync(b.AsMemory(o, c)).AsTask().GetAwaiter().GetResult();
    public override Task<int> ReadAsync(byte[] b, int o, int c, CancellationToken ct) => ReadAsync(b.AsMemory(o, c), ct).AsTask();
    public override Task WriteAsync(byte[] b, int o, int c, CancellationToken ct) => WriteAsync(b.AsMemory(o, c), ct).AsTask();
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    private sealed class Server(X509Certificate2 certificate) : DefaultTlsServer(new BcTlsCrypto())
    {
        protected override ProtocolVersion[] GetSupportedVersions() => [ProtocolVersion.TLSv13];
        public override TlsCredentials GetCredentials()
        {
            using var rsa = certificate.GetRSAPrivateKey() ?? throw new AuthenticationException("RSA identity required");
            var chain = new Certificate([], [new CertificateEntry(Crypto.CreateCertificate(certificate.RawData), null)]);
            return new BcDefaultTlsCredentialedSigner(new TlsCryptoParameters(m_context), (BcTlsCrypto)Crypto,
                DotNetUtilities.GetRsaKeyPair(rsa).Private, chain,
                SignatureAndHashAlgorithm.GetInstance(Org.BouncyCastle.Tls.HashAlgorithm.Intrinsic, SignatureAlgorithm.rsa_pss_rsae_sha256));
        }
    }
    private sealed class Client(string pin) : DefaultTlsClient(new BcTlsCrypto())
    {
        protected override ProtocolVersion[] GetSupportedVersions() => [ProtocolVersion.TLSv13];
        public override TlsAuthentication GetAuthentication() => new Pin(pin);
    }
    private sealed class Pin(string fingerprint) : TlsAuthentication
    {
        public void NotifyServerCertificate(TlsServerCertificate certificate)
        {
            var actual = SHA256.HashData(certificate.Certificate.GetCertificateAt(0).GetEncoded());
            if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(fingerprint)))
                throw new TlsFatalAlert(AlertDescription.bad_certificate);
        }
        public TlsCredentials? GetClientCredentials(Org.BouncyCastle.Tls.CertificateRequest request) => null;
    }
}
