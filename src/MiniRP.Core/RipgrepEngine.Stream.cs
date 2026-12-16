using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Digests;

namespace MiniRP.Core;

internal static partial class RipgrepEngine
{
    private static Edit ReadRange(JsonObject edit, string replacement, bool binary, int length)
    {
        var start = Integer(edit, "start", -1, 0, length);
        var end = Integer(edit, "end", -1, 0, length);
        if (start < 0 || end < start) throw new ArgumentOutOfRangeException(nameof(edit));
        var expect = edit.ContainsKey("expect") ? Value(edit["expect"], binary, "expect") : null;
        if (expect is not null && expect.Length != end - start)
            throw new InvalidOperationException("Range does not match expect.");
        return new(start, end, replacement, expect);
    }

    private static void SortRanges(List<Edit> ranges)
    {
        ranges.Sort((a,b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
        for (var i = 1; i < ranges.Count; i++)
            if (ranges[i].Start < ranges[i-1].End || ranges[i].Start == ranges[i-1].Start) throw new InvalidOperationException("Edit ranges conflict.");
    }

    internal static bool CanStreamRanges(JsonObject request) =>
        request["edits"] is JsonArray { Count: > 0 } edits &&
        edits.All(item => item is JsonObject edit && !edit.ContainsKey("find") &&
            !edit.ContainsKey("store") && !edit.ContainsKey("pointer") && !edit.ContainsKey("key"));

    // The caller publishes the candidate only after the full input hash, every
    // range and the final encoder flush succeed. No seek or second pass is needed.
    internal static async Task<int> WriteRanges(PluginRuntime.AssetContent content, Stream output, JsonObject args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var edits = args.GetArray("edits");
        var binary = edits.Any(edit => edit?["expect"] is JsonObject || edit?["replace"] is JsonObject);
        var ranges = new List<Edit>(edits.Count);
        foreach (var edit in edits.OfType<JsonObject>())
        {
            if (edit.ContainsKey("regex") || edit.ContainsKey("caseSensitive") || edit.ContainsKey("all"))
                throw new ArgumentException("Match options require find.");
            var replacement = edit.ContainsKey("replace") ? Value(edit["replace"], binary, "replace") : "";
            ranges.Add(ReadRange(edit, replacement, binary, int.MaxValue));
        }
        SortRanges(ranges);
        var hash = new Sha256Digest();
        async IAsyncEnumerable<byte[]> Chunks([EnumeratorCancellation] CancellationToken token)
        {
            await foreach (var chunk in content.Chunks(token).WithCancellation(token))
            {
                token.ThrowIfCancellationRequested();
                hash.BlockUpdate(chunk, 0, chunk.Length);
                yield return chunk;
            }
        }
        await using var stream = new AssetStream(content with { Chunks = Chunks }, ct, limit: null);
        var (input, preamble) = await stream.OpenReader(args, binary, true, ct);
        using var reader = input;
        if (!preamble.IsEmpty) await output.WriteAsync(preamble, ct);
        await using var writer = new StreamWriter(output, reader.CurrentEncoding, 32768, leaveOpen: true);
        var buffer = new char[32768];
        var position = 0;
        foreach (var edit in ranges)
        {
            await Advance(edit.Start, null);
            await Advance(edit.End, edit);
            await writer.WriteAsync(edit.Value.AsMemory(), ct);
        }
        while (await reader.ReadAsync(buffer.AsMemory(), ct) is var read && read > 0)
            await writer.WriteAsync(buffer.AsMemory(0, read), ct);
        await writer.FlushAsync(ct);
        var version = Convert.ToHexStringLower(ContentHash.Finish(hash));
        StorageSession.VerifyVersion(args, version);
        foreach (var edit in edits) StorageSession.VerifyVersion(edit, version);
        return ranges.Count;

        async Task Advance(int end, Edit? removed)
        {
            while (position < end)
            {
                var count = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, end - position)), ct);
                if (count == 0) throw new ArgumentOutOfRangeException(nameof(args));
                if (removed is null) await writer.WriteAsync(buffer.AsMemory(0, count), ct);
                else if (removed.Expect is { } expected &&
                    !buffer.AsSpan(0, count).SequenceEqual(expected.AsSpan(position - removed.Start, count)))
                    throw new InvalidOperationException("Range does not match expect.");
                position += count;
            }
        }
    }
}
