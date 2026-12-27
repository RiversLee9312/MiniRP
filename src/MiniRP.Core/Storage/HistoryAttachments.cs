using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class HistoryAttachments
{
    internal const string Store = "attachments";
    internal const string Records = "_history/attachments/";
    internal const int ChunkSize = 64 * 1024;
    private const string Bytes = "_history/attachment-bytes/";

    internal static bool Retain(MemoryDb db, string url, JsonObject file, FileInfo source, CancellationToken ct)
    {
        if (db.Get(Records + url) is not null) return true;
        if (!source.Exists || source.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;

        using var input = source.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = input.Length;
        if (length is <= 0 or > MessageAttachments.MaxAssetBytes)
            throw new InvalidDataException("Invalid attachment size.");
        var record = new JsonObject
        {
            ["assetUrl"] = AssetUrlValue.Write(url), ["name"] = file.GetString("name"),
            ["mimeType"] = MessageAttachments.Mime(file), ["length"] = length
        };
        db.WriteHistoryAttachment(Records + url, JsonValues.Serialize(record), Bytes + url + "/", input, length, ct);
        return true;
    }

    internal static JsonObject? Read(MemoryDb db, string url) =>
        db.Get(Records + url) is { } record ? JsonValues.ParseObject(record) : null;

    internal static PluginRuntime.AssetContent? Open(MemoryDb db, string url, string text, Action authorize)
    {
        if (Read(db, url) is not { } record) return null;
        var length = record["length"]!.GetValue<long>();
        return new(record.GetString("mimeType"), length,
            ct => ReadChunks(db, Bytes + url + "/", length, authorize, ct),
            Name: record.GetString("name"), Text: text, Authorize: authorize);
    }

    private static async IAsyncEnumerable<byte[]> ReadChunks(MemoryDb db, string prefix, long remaining,
        Action authorize, [EnumeratorCancellation] CancellationToken ct)
    {
        for (var index = 0; remaining > 0; index++)
        {
            await Task.Yield();
            authorize();
            byte[]? chunk = null;
            db.ScanBinary("SELECT key,content FROM entries WHERE key=?", (_, bytes, binary) =>
            {
                if (binary && bytes.Length == Math.Min(remaining, ChunkSize)) chunk = bytes.ToArray();
            }, ct, prefix + index);
            if (chunk is null) throw new InvalidDataException("The archived attachment is incomplete.");
            remaining -= chunk.Length;
            yield return chunk;
        }
    }
}
