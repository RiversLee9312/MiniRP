using System.Runtime.CompilerServices;
using AssetContent = MiniRP.Core.PluginRuntime.AssetContent;

namespace MiniRP.Core;

internal static class LibraryAssetAccess
{
    // Detect the format by content so renaming a file or changing its MIME does
    // not turn a restricted Library into a readable byte stream.
    internal static AssetContent Protect(AssetContent asset) => asset with { Chunks = token => Read(asset, token) };

    private static async IAsyncEnumerable<byte[]> Read(AssetContent asset, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var input = asset.Chunks(ct).GetAsyncEnumerator(ct);
        var header = new byte[72];
        var pending = new List<byte[]>();
        var size = 0;
        var headerMatches = true;
        while (size < header.Length && await input.MoveNextAsync())
        {
            if (input.Current.Length == 0) continue;
            pending.Add(input.Current);
            var length = Math.Min(header.Length - size, input.Current.Length);
            input.Current.AsSpan(0, length).CopyTo(header.AsSpan(size));
            size += length;
            var prefix = Math.Min(size, 16);
            headerMatches = header.AsSpan(0, prefix).SequenceEqual("SQLite format 3\0"u8[..prefix]);
            if (!headerMatches) break;
        }

        if (!headerMatches || size < header.Length || !LibraryDb.IsLibraryHeader(header))
        {
            foreach (var chunk in pending) yield return chunk;
            if (!headerMatches || size == header.Length)
                while (await input.MoveNextAsync()) yield return input.Current;
            yield break;
        }

        var path = Path.Combine(Path.GetTempPath(), "minirp-library-read-" + WorkspaceIds.New());
        try
        {
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                foreach (var chunk in pending) await Write(chunk);
                while (await input.MoveNextAsync()) await Write(input.Current);

                async ValueTask Write(ReadOnlyMemory<byte> chunk)
                {
                    if (output.Length + chunk.Length > MessageAttachments.MaxAssetBytes) throw new IOException("The Library is too large.");
                    await output.WriteAsync(chunk, ct);
                }
            }
            asset.Authorize?.Invoke();
            LibraryDb.RequireRawAccess(path);
            await foreach (var chunk in PluginAssetStore.ReadFile(path, ct))
            {
                asset.Authorize?.Invoke();
                yield return chunk;
            }
        }
        finally { File.Delete(path); }
    }
}
