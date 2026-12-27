using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>
/// Moves script payloads, replies and completion values across the platform
/// boundary with bounded frames and controlled temporary staging.
/// </summary>
internal sealed class ScriptValueChannel(HostPort port, string stagingDirectory) : IDisposable
{
    private const int InlineBytes = 32 * 1024;

    private sealed record StagedValue(string? Inline, string? Path, long Length);

    private sealed class StagingFile(string path, FileStream stream) : IDisposable
    {
        internal FileStream Stream { get; } = stream;

        public void Dispose()
        {
            try { Stream.Dispose(); }
            finally
            {
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private sealed class SpillBuffer(int limit, Func<(string Path, FileStream Stream)> createFile) : Stream
    {
        private MemoryStream? memory = new();
        private FileStream? file;
        private string? path;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => file?.Length ?? memory?.Length ?? 0;
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => file?.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (file is null && memory is not null && memory.Length + buffer.Length <= limit)
            {
                memory.Write(buffer);
                return;
            }
            if (file is null)
            {
                var (createdPath, stream) = createFile();
                path = createdPath;
                var existing = memory!.GetBuffer().AsSpan(0, (int)memory.Length);
                stream.Write(existing);
                memory.Dispose();
                memory = null;
                file = stream;
            }
            file.Write(buffer);
        }

        public StagedValue Finish()
        {
            if (file is null)
            {
                var text = Encoding.UTF8.GetString(memory!.GetBuffer(), 0, (int)memory.Length);
                memory.Dispose();
                memory = null;
                return new(text, null, text.Length);
            }
            file.Flush();
            var length = file.Length;
            file.Dispose();
            file = null;
            return new(null, path, length);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                memory?.Dispose();
                memory = null;
                file?.Dispose();
                file = null;
            }
            base.Dispose(disposing);
        }
    }

    private readonly List<string> transfers = [];
    private readonly List<string> streams = [];
    private readonly List<string> stagingFiles = [];

    public string StageBinary(byte[] bytes)
    {
        var transfer = port.StageBinary(bytes);
        transfers.Add(transfer);
        return transfer;
    }

    public async Task<(JsonObject Reply, byte[]? Chunk)> Send(JsonObject request,
        Func<JsonObject, CancellationToken, Task<JsonObject>> call, Action invalidProtocol, CancellationToken token)
    {
        try
        {
            Prepare(request, token);
            var (reply, chunk) = await CallOnce(request, call, token);
            if (!reply.GetBoolean("__minirpStream")) return (reply, chunk);
            if (chunk is not null) throw ProtocolFailure(invalidProtocol, "Invalid chunked script response.");
            using var staging = CreateIncomingFile();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var (part, bytes) = await CallOnce(new JsonObject { ["action"] = "chunk" }, call, token);
                if (!part.GetBoolean("chunk") || bytes is null or { Length: 0 } || bytes.Length > HostPort.ChunkBytes)
                    throw ProtocolFailure(invalidProtocol, "Invalid script output chunk.");
                staging.Stream.Write(bytes, 0, bytes.Length);
                if (part.GetBoolean("chunkDone")) break;
            }
            staging.Stream.Flush();
            staging.Stream.Position = 0;
            JsonNode? parsed;
            try { parsed = JsonNode.Parse(staging.Stream); }
            catch (JsonException) { throw ProtocolFailure(invalidProtocol, "Invalid script response encoding."); }
            if (parsed is not JsonObject message) throw ProtocolFailure(invalidProtocol, "Invalid script response value.");
            return (message, null);
        }
        finally
        {
            ReleaseTransfers();
            DeleteStagingFiles();
        }
    }

    private static IOException ProtocolFailure(Action invalidProtocol, string message)
    {
        invalidProtocol();
        return new IOException(message);
    }

    private async Task<(JsonObject Reply, byte[]? Chunk)> CallOnce(JsonObject request,
        Func<JsonObject, CancellationToken, Task<JsonObject>> call, CancellationToken token)
    {
        var upload = port.ReserveBinary();
        request["upload"] = upload;
        JsonObject reply;
        byte[]? chunk = null;
        var abandoned = false;
        try
        {
            try { reply = await call(request, token); }
            catch (Exception error) when (error is OperationCanceledException or HostPort.PlatformError { TimedOut: true })
            {
                abandoned = true;
                port.AbandonBinary(upload);
                throw;
            }
        }
        finally
        {
            if (!abandoned) chunk = port.TakeBinary(upload);
        }
        return (reply, chunk);
    }

    private void Prepare(JsonObject request, CancellationToken token)
    {
        if (request["payloadValue"] is { } payloadNode)
        {
            token.ThrowIfCancellationRequested();
            request.Remove("payloadValue");
            var staged = SerializeNode(payloadNode);
            if (staged.Path is null) request["payload"] = staged.Inline;
            else
            {
                request["payload"] = "";
                request["payloadTransfer"] = RegisterStream(staged.Path);
                request["payloadBytes"] = staged.Length;
            }
        }
        else if (request["payload"] is JsonValue payloadValue && payloadValue.TryGetValue<string>(out var payload) &&
                 Encoding.UTF8.GetByteCount(payload) > InlineBytes)
        {
            token.ThrowIfCancellationRequested();
            var staged = SerializeString(payload);
            request["payload"] = "";
            request["payloadTransfer"] = RegisterStream(staged.Path!);
            request["payloadBytes"] = staged.Length;
        }
        if (request["replies"] is not JsonArray replies) return;
        for (var index = 0; index < replies.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (replies[index] is not JsonObject reply) continue;
            var staged = SerializeNode(reply);
            if (staged.Path is null) continue;
            var envelope = new JsonObject
            {
                ["__minirpReplyTransfer"] = RegisterStream(staged.Path),
                ["__minirpReplyBytes"] = staged.Length
            };
            if (reply["transfer"] is JsonValue transferValue &&
                transferValue.TryGetValue<string>(out var transfer) && transfer.Length > 0)
                envelope["transfer"] = transfer;
            replies[index] = envelope;
        }
    }

    private StagedValue SerializeNode(JsonNode? value)
    {
        using var buffer = new SpillBuffer(InlineBytes, CreateOutboundFile);
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JsonValues.Options.Encoder }))
        {
            if (value is null) writer.WriteNullValue();
            else value.WriteTo(writer, JsonValues.Options);
        }
        return buffer.Finish();
    }

    private StagedValue SerializeString(string text)
    {
        using var buffer = new SpillBuffer(InlineBytes, CreateOutboundFile);
        using (var writer = new StreamWriter(buffer, new UTF8Encoding(false), 4096, leaveOpen: true))
            writer.Write(text);
        return buffer.Finish();
    }

    private (string Path, FileStream Stream) CreateOutboundFile()
    {
        Directory.CreateDirectory(stagingDirectory);
        var path = Path.Combine(stagingDirectory, "transfer-" + WorkspaceIds.New());
        stagingFiles.Add(path);
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536, FileOptions.SequentialScan);
        return (path, stream);
    }

    private StagingFile CreateIncomingFile()
    {
        Directory.CreateDirectory(stagingDirectory);
        var path = Path.Combine(stagingDirectory, "incoming-" + WorkspaceIds.New());
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.SequentialScan);
        return new(path, stream);
    }

    private string RegisterStream(string path)
    {
        var id = port.StageStream(path);
        streams.Add(id);
        return id;
    }

    private void ReleaseTransfers()
    {
        foreach (var transfer in transfers) port.ReleaseBinary(transfer);
        transfers.Clear();
        foreach (var stream in streams) port.ReleaseBinary(stream);
        streams.Clear();
    }

    private void DeleteStagingFiles()
    {
        foreach (var path in stagingFiles)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        stagingFiles.Clear();
    }

    public void Dispose()
    {
        ReleaseTransfers();
        DeleteStagingFiles();
        try
        {
            if (Directory.Exists(stagingDirectory) && !Directory.EnumerateFileSystemEntries(stagingDirectory).Any())
                Directory.Delete(stagingDirectory);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
