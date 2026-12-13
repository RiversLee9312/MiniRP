namespace MiniRP.Core;

// Adapt the authorized Asset stream to the framework's incremental text and binary readers.
internal sealed class AssetStream : Stream
{
    private readonly IAsyncEnumerator<byte[]> source;
    private readonly long? limit;
    private ReadOnlyMemory<byte> pending;
    private long received;
    private bool ended;
    private ReadOnlyMemory<byte> replay;

    internal async Task<StreamReader> OpenText(System.Text.Json.Nodes.JsonObject args, CancellationToken ct)
    {
        var sample = new byte[args.ContainsKey("encoding") ? 4 : AssetText.SampleSize + 1];
        var count = await ReadAsync(sample.AsMemory(), ct);
        var (encoding, skip) = AssetText.Resolve(sample.AsSpan(0, count), args);
        replay = sample.AsMemory(skip, count - skip);
        return new StreamReader(this, encoding, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
    }

    public AssetStream(PluginRuntime.AssetContent asset, CancellationToken ct, long? limit = MessageAttachments.MaxAssetBytes)
    {
        if (asset.Length > limit)
            throw new IOException("The Asset exceeds the supported size for this operation.");
        this.limit = limit;
        source = asset.Chunks(ct).GetAsyncEnumerator(ct);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var written = Math.Min(buffer.Length, replay.Length);
        replay[..written].CopyTo(buffer);
        replay = replay[written..];
        buffer = buffer[written..];
        while (!buffer.IsEmpty && !ended)
        {
            if (pending.IsEmpty)
            {
                if (!await source.MoveNextAsync()) { ended = true; break; }
                pending = source.Current;
                received += pending.Length;
                if (received > limit)
                    throw new IOException("The Asset exceeds the supported size for this operation.");
            }
            var count = Math.Min(buffer.Length, pending.Length);
            pending[..count].CopyTo(buffer);
            pending = pending[count..];
            buffer = buffer[count..];
            written += count;
        }
        return written;
    }

    public override ValueTask DisposeAsync() => source.DisposeAsync();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
