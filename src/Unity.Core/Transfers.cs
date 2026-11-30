using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Unity.Core;

public sealed record TemporaryTransferFile(string Path, string Name);

public sealed class TransferReceiver : IDisposable
{
    private sealed class Incoming(string? path, string name, long size, string digest, bool keepMemory) : IDisposable
    {
        public string? Path = path;
        public string Name = name, Digest = digest;
        public long Size = size, Count;
        public bool KeepMemory = keepMemory;
        public Stream Content = keepMemory ? new MemoryStream() : new FileStream(path!, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        public IncrementalHash Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public void Dispose() { Content.Dispose(); Hash.Dispose(); if (Path != null && System.IO.File.Exists(Path)) System.IO.File.Delete(Path); }
    }

    private readonly Dictionary<string, Incoming> incoming = [];
    private readonly object transferGate = new();
    private readonly string root;
    private readonly string temporaryRoot;
    // Scoped IDs distinguish cancelled ephemeral requests from ordinary incoming files.
    private readonly string temporaryPrefix = Wire.Id()[..16];
    private readonly Dictionary<string, TaskCompletionSource<ArraySegment<byte>>> temporary = [];
    private readonly Dictionary<string, TaskCompletionSource<TemporaryTransferFile>> temporaryFiles = [];
    private readonly List<string> ownedTemporaryPaths = [];
    private bool disposed;
    private readonly object receiptGate = new();
    private readonly Dictionary<string, string> receipts = [];
    private readonly Dictionary<string, TaskCompletionSource<string>> waiting = [];

    public event Action<string>? Received;

    public TransferReceiver(string root, string? temporaryRoot = null)
    {
        this.root = Path.GetFullPath(root);
        Directory.CreateDirectory(this.root);
        this.temporaryRoot = Path.GetFullPath(temporaryRoot ?? Path.Combine(Path.GetDirectoryName(this.root) ?? this.root, "gallery-temporary"));
        Directory.CreateDirectory(this.temporaryRoot);
    }

    public static void PurgeTemporaryDirectory(string temporaryRoot)
    {
        try
        {
            if (!Directory.Exists(temporaryRoot)) return;
            foreach (var file in Directory.EnumerateFiles(temporaryRoot))
            {
                try { File.Delete(file); } catch { }
            }
        }
        catch { }
    }

    public void Receive(JsonObject data)
    {
        lock (transferGate) ReceiveCore(data);
    }

    private void ReceiveCore(JsonObject data)
    {
        var id = data.Str("id"); Wire.Require(Wire.IsHex(id, 32), "Invalid transfer ID");
        temporary.TryGetValue(id, out var preview);
        temporaryFiles.TryGetValue(id, out var tempFile);
        if (id.StartsWith(temporaryPrefix, StringComparison.Ordinal) &&
            (preview == null || preview.Task.IsCompleted) &&
            (tempFile == null || tempFile.Task.IsCompleted))
        {
            return;
        }
        try
        {
            switch (data.Str("phase"))
            {
                case "begin":
                    Wire.Require(incoming.Count < 8 && !incoming.ContainsKey(id), "Too many transfers or duplicate ID");
                    var name = data.Str("name"); var size = data.Num("size", -1); var hash = data.Str("sha256");
                    Wire.Require(Wire.SafeName(name) && size >= 0 && Wire.IsHex(hash, 64), "Invalid file metadata or Windows file name");
                    if (preview != null) Wire.Require(size <= Wire.MaxFile, "In-memory preview exceeds limit");
                    string? partPath = null;
                    bool keepMemory = preview != null;
                    if (tempFile != null)
                        partPath = Path.Combine(temporaryRoot, "." + id + ".part");
                    else if (!keepMemory)
                        partPath = Path.Combine(root, "." + id + ".part");
                    incoming.Add(id, new Incoming(partPath, name, size, hash, keepMemory));
                    break;
                case "chunk":
                    var chunk = Get(id); Wire.Text(data.Str("data"), 65536);
                    var bytes = Convert.FromBase64String(data.Str("data"));
                    Wire.Require(bytes.Length <= Wire.Chunk && chunk.Count + bytes.Length <= chunk.Size, "File chunk exceeds limit");
                    chunk.Content.Write(bytes); chunk.Hash.AppendData(bytes); chunk.Count += bytes.Length;
                    break;
                case "end":
                    var t = Get(id); incoming.Remove(id);
                    using (t)
                    {
                        Wire.Require(t.Count == t.Size && Convert.ToHexStringLower(t.Hash.GetHashAndReset()) == t.Digest, "File integrity check failed");
                        if (preview != null)
                        {
                            var memory = (MemoryStream)t.Content;
                            preview.TrySetResult(new ArraySegment<byte>(memory.GetBuffer(), 0, (int)memory.Length));
                            break;
                        }
                        ((FileStream)t.Content).Flush(true); t.Content.Dispose();
                        if (tempFile != null)
                        {
                            Directory.CreateDirectory(temporaryRoot);
                            var tempDest = Path.Combine(temporaryRoot, id[..8] + "-" + t.Name);
                            File.Move(t.Path!, tempDest, true);
                            ownedTemporaryPaths.Add(tempDest);
                            tempFile.TrySetResult(new TemporaryTransferFile(tempDest, t.Name));
                            break;
                        }
                        // A unique prefix prevents replacing an existing received file.
                        var destination = Path.Combine(root, id[..8] + "-" + t.Name);
                        File.Move(t.Path!, destination, false);
                        lock (receiptGate)
                        {
                            receipts[id] = destination;
                            while (receipts.Count > 32) receipts.Remove(receipts.First().Key);
                            if (waiting.Remove(id, out var waiter)) waiter.TrySetResult(destination);
                        }
                        Received?.Invoke(destination);
                    }
                    break;
                case "abort":
                    Abort(id);
                    preview?.TrySetCanceled();
                    tempFile?.TrySetCanceled();
                    break;
                default: throw new InvalidDataException("Invalid transfer phase");
            }
        }
        catch { Abort(id); throw; }
    }

    private Incoming Get(string id) => incoming.GetValueOrDefault(id) ?? throw new InvalidDataException("Unknown transfer");
    private void Abort(string id) { if (incoming.Remove(id, out var t)) t.Dispose(); }

    internal (string Id, Task<ArraySegment<byte>> Contents) ReserveTemporary()
    {
        lock (transferGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Wire.Require(temporary.Count + temporaryFiles.Count < 8, "Too many originals are loading");
            var id = temporaryPrefix + Wire.Id()[..16];
            var completion = new TaskCompletionSource<ArraySegment<byte>>(TaskCreationOptions.RunContinuationsAsynchronously);
            temporary.Add(id, completion);
            return (id, completion.Task);
        }
    }

    internal (string Id, Task<TemporaryTransferFile> File) ReserveTemporaryFile()
    {
        lock (transferGate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Wire.Require(temporary.Count + temporaryFiles.Count < 8, "Too many originals are loading");
            var id = temporaryPrefix + Wire.Id()[..16];
            var completion = new TaskCompletionSource<TemporaryTransferFile>(TaskCreationOptions.RunContinuationsAsynchronously);
            temporaryFiles.Add(id, completion);
            return (id, completion.Task);
        }
    }

    internal void ReleaseTemporary(string id)
    {
        lock (transferGate)
        {
            if (temporary.Remove(id, out var completion)) completion.TrySetCanceled();
            if (temporaryFiles.Remove(id, out var fileCompletion)) fileCompletion.TrySetCanceled();
            Abort(id);
        }
    }

    public async Task<string> WaitForVerifiedAsync(string id, CancellationToken ct)
    {
        Wire.Require(Wire.IsHex(id, 32), "Invalid original-file transfer ID");
        TaskCompletionSource<string> source;
        lock (receiptGate)
        {
            if (receipts.TryGetValue(id, out var path)) return path;
            Wire.Require(waiting.Count < 8 && !waiting.ContainsKey(id), "Too many pending downloads");
            waiting[id] = source = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try { return await source.Task.WaitAsync(ct); }
        finally { lock (receiptGate) waiting.Remove(id); }
    }

    public void Dispose()
    {
        lock (transferGate)
        {
            disposed = true;
            foreach (var t in incoming.Values) t.Dispose();
            incoming.Clear();
            foreach (var completion in temporary.Values) completion.TrySetCanceled();
            temporary.Clear();
            foreach (var completion in temporaryFiles.Values) completion.TrySetCanceled();
            temporaryFiles.Clear();
            foreach (var p in ownedTemporaryPaths)
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
            ownedTemporaryPaths.Clear();
        }
        lock (receiptGate)
        {
            foreach (var waiter in waiting.Values) waiter.TrySetException(new IOException("The original download connection ended"));
            waiting.Clear();
            receipts.Clear();
        }
    }

    public static async Task<JsonObject> SendAsync(DeviceSession session, string path, CancellationToken ct = default)
    {
        var chunkSize = session.Kind == "bluetooth" ? Wire.BluetoothChunk : Wire.Chunk;
        // One open, deny writes: the bytes hashed are the exact bytes transmitted.
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, chunkSize, true);
        Wire.Require(Wire.SafeName(Path.GetFileName(path)), "File has an invalid Windows name");
        var digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct));
        file.Position = 0;
        var id = Wire.Id();
        return await session.FileCommandAsync(id, async send =>
        {
            try
            {
                await send("begin", Wire.Object(("id", id), ("name", Path.GetFileName(path)), ("size", file.Length), ("sha256", digest)));
                var buffer = new byte[chunkSize];
                int count;
                while ((count = await file.ReadAsync(buffer, ct)) > 0)
                    await send("chunk", Wire.Object(("id", id), ("data", Convert.ToBase64String(buffer, 0, count))));
                await send("end", Wire.Object(("id", id)));
            }
            catch { try { await send("abort", Wire.Object(("id", id))); } catch { } throw; }
        }, ct);
    }
}
