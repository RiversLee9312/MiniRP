using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Snapshots share immutable blocks, never a parent lifetime. The same manifest
// and encoded bytes are portable between local storage and workspace archives.
internal static class VersionBlocks
{
    internal const string Extension = ".blocks";
    internal const string Area = "version-blocks";
    internal const int Size = 32768;
    internal const long Limit = 8L << 30;

    internal static string Root(string path) => Directory.GetParent(path)!.Parent!.Parent!.FullName;
    internal static string Blob(string root, string hash) => Path.Combine(root, Area, hash);

    internal sealed record Manifest(long Length, string[] Hashes, string Fingerprint);

    private static void ValidateLength(long length)
    {
        if (length is < 0 or > Limit) throw new InvalidDataException("Invalid snapshot length.");
    }

    internal static Manifest Read(string path)
    {
        if (new FileInfo(path).Length > 20 << 20) throw new InvalidDataException("Oversized snapshot manifest.");
        JsonObject data;
        try { data = StrictJson.Parse(AtomicFile.Read(path)) as JsonObject ?? throw new InvalidDataException("Invalid snapshot."); }
        catch (System.Text.Json.JsonException error) { throw new InvalidDataException("Malformed snapshot manifest.", error); }
        if (data["length"] is not JsonValue size || !size.TryGetValue<long>(out var length) ||
            data["blocks"] is not JsonArray blocks || blocks.Count > Limit / Size)
            throw new InvalidDataException("Invalid snapshot layout.");
        ValidateLength(length);
        var hashes = blocks.Select(node => node is JsonValue value && value.TryGetValue<string>(out var hash)
            ? hash : throw new InvalidDataException("Invalid snapshot hash.")).ToArray();
        var fingerprint = data.GetString("checksum");
        if (data["version"] is not JsonValue version || !version.TryGetValue<int>(out var format) || format != 1 ||
            hashes.Length != (length + Size - 1) / Size || !hashes.All(AgentContainer.IsHash) ||
            fingerprint != Checksum(length, hashes))
            throw new InvalidDataException("Invalid snapshot manifest.");
        return new(length, hashes, fingerprint);
    }

    private static string Checksum(long length, IEnumerable<string> hashes) =>
        AgentContainer.Hash(Encoding.ASCII.GetBytes(length.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            ":" + string.Concat(hashes)));

    internal static void Save(string path, Stream input, CancellationToken ct = default) =>
        SaveAsync(path, input, ct).GetAwaiter().GetResult();

    internal static async Task SaveAsync(string path, Stream input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (input.CanSeek) ValidateLength(input.Length - input.Position);
        var root = Root(path);
        var bytes = new byte[Size];
        var hashes = new List<string>();
        long length = 0;
        while (await input.ReadAtLeastAsync(bytes, Size, false, ct).ConfigureAwait(false) is var count && count > 0)
        {
            ct.ThrowIfCancellationRequested();
            length += count;
            ValidateLength(length);
            bytes.AsSpan(count).Clear();
            var hash = AgentContainer.Hash(bytes);
            await AgentContainer.WriteChunk(Blob(root, hash), bytes, ct).ConfigureAwait(false);
            hashes.Add(hash);
        }
        ct.ThrowIfCancellationRequested();
        var data = new JsonObject { ["version"] = 1, ["length"] = length,
            ["blocks"] = new JsonArray(hashes.Select(h => (JsonNode?)JsonValue.Create(h)).ToArray()),
            ["checksum"] = Checksum(length, hashes) };
        var manifest = data.ToJsonString();
        ct.ThrowIfCancellationRequested();
        AtomicFile.Write(path + Extension, manifest);
    }

    internal static async Task RestoreAsync(string root, Manifest manifest, Stream output, CancellationToken ct,
        Dictionary<string, byte[]>? verified = null)
    {
        ct.ThrowIfCancellationRequested();
        byte[]? buffer = null;
        var remaining = manifest.Length;
        foreach (var hash in manifest.Hashes)
        {
            ct.ThrowIfCancellationRequested();
            var path = Blob(root, hash);
            if (verified is null || !verified.TryGetValue(path, out var bytes))
            {
                bytes = buffer ??= new byte[Size];
                await AgentContainer.ReadChunk(path, hash, bytes, ct).ConfigureAwait(false);
                // Bound the shared working set to 4 MiB even for multi-gigabyte exports.
                if (verified is { Count: < 128 })
                {
                    verified.Add(path, bytes);
                    buffer = null;
                }
            }
            var count = (int)Math.Min(Size, remaining);
            await output.WriteAsync(bytes.AsMemory(0, count), ct).ConfigureAwait(false);
            remaining -= count;
        }
    }

    internal static FileStream Open(string path, CancellationToken ct = default) =>
        OpenAsync(path, ct).GetAwaiter().GetResult();

    internal static async Task<FileStream> OpenAsync(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // A read must not update the revision directory's mtime. Maintenance
        // uses that timestamp for expiry and itself reads historical assets.
        var temporary = Path.Combine(Directory.GetParent(path)!.Parent!.FullName, JsonValues.NewId() + ".tmp");
        var output = new FileStream(temporary, FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.DeleteOnClose);
        try
        {
            await RestoreAsync(Root(path), Read(path + Extension), output, ct).ConfigureAwait(false);
            output.Position = 0;
            return output;
        }
        catch
        {
            output.Dispose();
            throw;
        }
    }
}
