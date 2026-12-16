using System.Text.Json.Nodes;
using AssetContent = MiniRP.Core.PluginRuntime.AssetContent;

namespace MiniRP.Core;

internal sealed class AssetReaders(TimeProvider clock) : IAsyncDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, Reader> readers = new(StringComparer.Ordinal);
    private bool disposed;

    public JsonObject Open(AssetContent content)
    {
        content.Authorize?.Invoke();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (readers.Count >= 16) throw new InvalidOperationException("Too many open asset streams.");
            var id = JsonValues.NewId();
            var reader = new Reader(content);
            readers.Add(id, reader);
            _ = Expire(id, reader.Token);
            return new() { ["handle"] = id, ["mimeType"] = content.MimeType, ["length"] = content.Length, ["name"] = content.Name };
        }
    }

    private async Task Expire(string id, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(5), clock, token);
            await Close(id);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public async Task<byte[]?> Pull(string id, CancellationToken ct)
    {
        Reader reader;
        lock (gate) reader = readers.GetValueOrDefault(id) ?? throw new IOException("Asset stream is closed.");
        try
        {
            reader.Content.Authorize?.Invoke();
            var bytes = await reader.Pull(ct);
            reader.Content.Authorize?.Invoke();
            if (bytes is not null) return bytes;
            await Close(id);
            return null;
        }
        catch { await Close(id); throw; }
    }

    public AssetContent Content(string id)
    {
        lock (gate) return readers.GetValueOrDefault(id)?.Content ?? throw new IOException("Asset stream is closed.");
    }

    public ValueTask Close(string id)
    {
        Reader? reader;
        lock (gate) readers.Remove(id, out reader);
        return reader?.DisposeAsync() ?? ValueTask.CompletedTask;
    }

    public Task Revoke(string generation)
    {
        KeyValuePair<string, Reader>[] revoked;
        lock (gate)
        {
            revoked = readers.Where(item => item.Value.Generation == generation).ToArray();
            foreach (var item in revoked) readers.Remove(item.Key);
        }
        return Task.WhenAll(revoked.Select(item => item.Value.DisposeAsync().AsTask()));
    }

    public async ValueTask DisposeAsync()
    {
        Reader[] remaining;
        lock (gate)
        {
            disposed = true;
            remaining = readers.Values.ToArray();
            readers.Clear();
        }
        await Task.WhenAll(remaining.Select(reader => reader.DisposeAsync().AsTask()));
    }

    private sealed class Reader(AssetContent content) : IAsyncDisposable
    {
        private readonly SemaphoreSlim gate = new(1);
        private readonly CancellationTokenSource lifetime = new();
        private IAsyncEnumerator<byte[]>? stream;
        private bool disposed;
        public string Generation => content.Generation;
        public AssetContent Content => content;
        public CancellationToken Token => lifetime.Token;

        public async Task<byte[]?> Pull(CancellationToken token)
        {
            await gate.WaitAsync(token);
            try
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                lifetime.Token.ThrowIfCancellationRequested();
                using var cancellation = token.Register(lifetime.Cancel);
                stream ??= content.Chunks(lifetime.Token).GetAsyncEnumerator(lifetime.Token);
                return await stream.MoveNextAsync() ? stream.Current : null;
            }
            finally { gate.Release(); }
        }

        public async ValueTask DisposeAsync()
        {
            await lifetime.CancelAsync();
            await gate.WaitAsync();
            try
            {
                disposed = true;
                if (stream is not null) await stream.DisposeAsync();
            }
            finally { gate.Release(); lifetime.Dispose(); }
        }
    }
}
