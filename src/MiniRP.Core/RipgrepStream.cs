using System.Runtime.CompilerServices;
using Org.BouncyCastle.Crypto.Digests;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class RipgrepStream
{
    internal static async Task<JsonObject?> TrySearch(PluginRuntime.AssetContent asset, JsonObject args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Supports(args) || (args["pattern"] is JsonValue && asset.Text.Length > 0)) return null;
        await using var stream = new AssetStream(asset, ct, limit: null);
        var prefix = new byte[16]; var size = 0;
        while (size < prefix.Length)
        {
            var count = await stream.ReadAsync(prefix.AsMemory(size), ct);
            if (count == 0) break;
            size += count;
        }
        if (prefix.AsSpan(0, size).StartsWith("SQLite format 3\0"u8)) return null;
        return args["pattern"] is JsonValue
            ? await SearchText(Read(), args, ct)
            : await Search(Read(), args, ct);

        async IAsyncEnumerable<byte[]> Read([EnumeratorCancellation] CancellationToken cancellation = default)
        {
            if (size > 0) yield return prefix[..size];
            while (true)
            {
                var data = new byte[65536];
                var count = await stream.ReadAsync(data, cancellation);
                if (count == 0) yield break;
                yield return count == data.Length ? data : data[..count];
            }
        }
    }
    // Exact byte literals use KMP so a match may cross any stream chunk without
    // retaining the file or converting it to a JSON array.
    internal static bool Supports(JsonObject args) => !args.GetBoolean("regex") &&
        (args["pattern"] is JsonValue || args["pattern"] is JsonObject &&
            (!args.ContainsKey("caseSensitive") || args.GetBoolean("caseSensitive")) &&
            args.GetInt32("before") == 0 && args.GetInt32("after") == 0);

    internal static async Task<JsonObject> Search(IAsyncEnumerable<byte[]> chunks, JsonObject args, CancellationToken ct)
    {
        var encoded = args.GetObject("pattern").GetString("base64");
        var pattern = Convert.FromBase64String(encoded);
        if (pattern.Length is 0 or > 1048576) throw new ArgumentException("Binary literal must contain 1 to 1,048,576 bytes.");
        var limit = args.GetInt32("limit", 100); var offset = args.GetInt32("offset");
        if (limit is < 1 or > 10000 || offset < 0) throw new ArgumentException("Invalid search page.");
        var mode = args.GetString("mode", "matches");
        if (mode is not ("matches" or "count" or "files")) throw new ArgumentException("Invalid search mode.");
        var failure = new int[pattern.Length];
        for (int i = 1, j = 0; i < pattern.Length; i++)
        {
            while (j > 0 && pattern[i] != pattern[j]) j = failure[j - 1];
            if (pattern[i] == pattern[j]) j++;
            failure[i] = j;
        }
        var lines = new long[pattern.Length]; var columns = new long[pattern.Length];
        var hash = new Sha256Digest();
        var results = new JsonArray();
        long position = 0, line = 1, column = 1; var matched = 0; var total = 0;
        await foreach (var chunk in chunks.WithCancellation(ct))
        {
            ct.ThrowIfCancellationRequested(); hash.BlockUpdate(chunk, 0, chunk.Length);
            foreach (var value in chunk)
            {
                if ((position & 65535) == 0) ct.ThrowIfCancellationRequested();
                var slot = (int)(position % pattern.Length); lines[slot] = line; columns[slot] = column;
                while (matched > 0 && value != pattern[matched]) matched = failure[matched - 1];
                if (value == pattern[matched]) matched++;
                if (matched == pattern.Length)
                {
                    var start = position + 1 - pattern.Length;
                    if (mode == "matches" && total >= offset && results.Count < limit)
                    {
                        var index = (int)(start % pattern.Length);
                        results.Add((JsonNode)new JsonObject { ["start"] = start, ["end"] = position + 1,
                            ["line"] = lines[index], ["column"] = columns[index],
                            ["match"] = new JsonObject { ["$minirpBinary"] = "bytes", ["base64"] = encoded } });
                    }
                    total = checked(total + 1); matched = 0;
                }
                position++;
                if (value == (byte)'\n') { line++; column = 1; } else column++;
            }
        }
        var version = Convert.ToHexStringLower(ContentHash.Finish(hash));
        if (args.ContainsKey("version") && args.GetString("version") != version) throw new IOException("The resource changed. Search again before editing.");
        foreach (var match in results.OfType<JsonObject>()) match["version"] = version;
        var output = new JsonObject { ["matches"] = results, ["total"] = total };
        if (mode == "files") { output["fileCount"] = total > 0 ? 1 : 0; output["files"] = total > 0 && offset == 0 ? new JsonArray(new JsonObject { ["count"] = total }) : []; }
        else if (mode == "matches" && (long)offset + results.Count < total) output["nextOffset"] = offset + results.Count;
        return output;
    }
    // Decode incrementally and measure positions in UTF-16 code units, as the JS API does.
    internal static async Task<JsonObject> SearchText(IAsyncEnumerable<byte[]> chunks, JsonObject args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Share validation with the in-memory path before consuming any input.
        _ = RipgrepEngine.Search("", args, ct);
        var pattern = args.GetString("pattern");
        var sensitive = !args.ContainsKey("caseSensitive") || args.GetBoolean("caseSensitive");
        static char Fold(char value)
        {
            var upper = char.ToUpperInvariant(value);
            return value >= 128 && upper < 128 ? value : upper;
        }
        var needle = sensitive ? pattern.ToCharArray() : pattern.Select(Fold).ToArray();
        var limit = args.GetInt32("limit", 100); var offset = args.GetInt32("offset");
        var before = args.GetInt32("before"); var after = args.GetInt32("after");
        var mode = args.GetString("mode", "matches");
        var failure = new int[needle.Length];
        for (int i = 1, j = 0; i < needle.Length; i++)
        {
            while (j > 0 && needle[i] != needle[j]) j = failure[j - 1];
            if (needle[i] == needle[j]) j++;
            failure[i] = j;
        }
        var hash = new Sha256Digest();
        async IAsyncEnumerable<byte[]> HashChunks([EnumeratorCancellation] CancellationToken cancellation = default)
        {
            await foreach (var chunk in chunks.WithCancellation(cancellation)) { hash.BlockUpdate(chunk, 0, chunk.Length); yield return chunk; }
        }
        var content = new PluginRuntime.AssetContent("application/octet-stream", null, HashChunks);
        await using var stream = new AssetStream(content, ct, limit: null);
        using var reader = await stream.OpenText(args, ct);
        var buffer = new char[32768];
        var lines = new long[needle.Length]; var columns = new long[needle.Length];
        var originals = sensitive ? null : new char[needle.Length];
        var results = new JsonArray();
        var context = mode == "matches" && (before > 0 || after > 0);
        var previous = new Queue<(long Line, string Text)>();
        var pending = new List<(JsonObject Item, long Line)>();
        var current = context ? new System.Text.StringBuilder() : null;
        // A multi-line match can finish many lines after its starting line.
        var retained = before == 0 ? 0 : checked(before + pattern.Count(c => c == '\n'));
        long position = 0, line = 1, column = 1; var matched = 0; var total = 0;
        void FinishLine()
        {
            if (!context) return;
            var text = current!.ToString(); current.Clear();
            foreach (var entry in pending)
                if (line > entry.Line && line <= entry.Line + after) entry.Item.GetArray("after").Add((JsonNode?)JsonValue.Create(text));
            pending.RemoveAll(entry => line >= entry.Line + after);
            if (retained > 0)
            {
                previous.Enqueue((line, text));
                while (previous.Count > retained) previous.Dequeue();
            }
        }
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), ct);
            if (count == 0) break;
            for (var n = 0; n < count; n++)
            {
                if ((position & 65535) == 0) ct.ThrowIfCancellationRequested();
                var value = buffer[n]; var slot = (int)(position % needle.Length);
                lines[slot] = line; columns[slot] = column;
                if (originals is not null) originals[slot] = value;
                var compare = sensitive ? value : Fold(value);
                while (matched > 0 && compare != needle[matched]) matched = failure[matched - 1];
                if (compare == needle[matched]) matched++;
                if (matched == needle.Length)
                {
                    var start = position + 1 - needle.Length;
                    if (mode == "matches" && total >= offset && results.Count < limit)
                    {
                        var index = (int)(start % needle.Length);
                        var actual = pattern;
                        if (originals is not null)
                        {
                            var chars = new char[needle.Length];
                            for (var i = 0; i < chars.Length; i++) chars[i] = originals[(index + i) % chars.Length];
                            actual = new string(chars);
                        }
                        var item = new JsonObject { ["start"] = start, ["end"] = position + 1,
                            ["line"] = lines[index], ["column"] = columns[index], ["match"] = actual };
                        if (context)
                        {
                            var left = new JsonArray(); var right = new JsonArray();
                            foreach (var row in previous)
                            {
                                if (row.Line >= lines[index] - before && row.Line < lines[index]) left.Add((JsonNode?)JsonValue.Create(row.Text));
                            }
                            item["before"] = left; item["after"] = right;
                            if (after > 0) pending.Add((item, line));
                        }
                        results.Add((JsonNode)item);
                    }
                    total = checked(total + 1); matched = 0;
                }
                position++;
                if (value == '\n') { FinishLine(); line++; column = 1; }
                else { current?.Append(value); column++; }
            }
        }
        FinishLine();
        var version = Convert.ToHexStringLower(ContentHash.Finish(hash));
        if (args.ContainsKey("version") && args.GetString("version") != version) throw new IOException("The resource changed. Search again before editing.");
        foreach (var match in results.OfType<JsonObject>()) match["version"] = version;
        var output = new JsonObject { ["matches"] = results, ["total"] = total };
        if (mode == "files") { output["fileCount"] = total > 0 ? 1 : 0; output["files"] = total > 0 && offset == 0 ? new JsonArray(new JsonObject { ["count"] = total }) : []; }
        else if (mode == "matches" && (long)offset + results.Count < total) output["nextOffset"] = offset + results.Count;
        return output;
    }

}
