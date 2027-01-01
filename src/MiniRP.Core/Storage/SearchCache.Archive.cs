using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class SearchCache
{
    // ---- archive support ----

    internal static void ValidateFile(string path)
    {
        LibraryDb db;
        try { db = new LibraryDb(path, false); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid search cache Library.", error); }
        using (db)
        {
        var schema = db.Schema().GetObject("stores");
        if (!schema.ContainsKey(QueriesStore) || !schema.ContainsKey(PagesStore) || !schema.ContainsKey(AssetsStore) ||
            schema.Count != 3)
            throw new InvalidDataException("Invalid search cache Library schema.");
        if (db.ReadObservation() is null) throw new InvalidDataException("Missing search cache observation journal.");
        db.Begin([QueriesStore, PagesStore, AssetsStore], "readonly");
        try
        {
            foreach (var store in new[] { QueriesStore, PagesStore, AssetsStore })
            {
                var policy = CachePolicy.Stores[store];
                var options = new JsonObject { ["limit"] = 256 };
                while (true)
                {
                    var rows = db.Scan(store, options);
                    foreach (var row in rows.OfType<JsonObject>())
                    {
                        if (store == AssetsStore && row["value"] is JsonObject asset)
                            _ = ReadAssetRecord(row.GetString("primaryKey"), asset);
                        LibraryRecordSchema.Validate(row["value"], policy.Schema, store);
                    }
                    if (rows.Count < 256) break;
                    options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                    options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                }
            }
            db.Commit();
        }
        catch { db.Abort(); throw; }
        }
    }

    internal static IEnumerable<string> Hashes(string path)
    {
        if (!File.Exists(path)) yield break;
        using var db = new LibraryDb(path, false);
        var schema = db.Schema().GetObject("stores");
        if (!schema.ContainsKey(AssetsStore)) yield break;
        db.Begin([AssetsStore], "readonly");
        try
        {
            var options = new JsonObject { ["limit"] = 256 };
            while (true)
            {
                var rows = db.Scan(AssetsStore, options);
                foreach (var row in rows.OfType<JsonObject>())
                {
                    if (row["value"] is not JsonObject record || record["hash"] is not JsonValue hash ||
                        !hash.TryGetValue<string>(out var value)) throw new InvalidDataException("Invalid search cache Asset record.");
                    ResearchAssets.ValidHash(value);
                    yield return value;
                }
                if (rows.Count < 256) break;
                options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
            }
            db.Commit();
        }
        finally { db.Dispose(); }
    }

    internal static bool TryCopyHash(string root, string preset, string hash, string destination, CancellationToken ct)
    {
        var candidates = new List<string>();
        var presetPath = PresetLocation(root, preset);
        if (File.Exists(presetPath)) candidates.Add(presetPath);
        var directory = System.IO.Path.Combine(root, "conversations", WorkspaceIds.Require(preset));
        if (Directory.Exists(directory))
            foreach (var room in Directory.EnumerateDirectories(directory, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var path = System.IO.Path.Combine(room, FileName);
                if (File.Exists(path)) candidates.Add(path);
            }
        foreach (var path in candidates)
        {
            ct.ThrowIfCancellationRequested();
            using var db = new LibraryDb(path, false);
            if (!db.Schema().GetObject("stores").ContainsKey(AssetsStore)) continue;
            db.Begin([AssetsStore], "readonly");
            try
            {
                var options = new JsonObject { ["limit"] = 256 };
                while (true)
                {
                    var rows = db.Scan(AssetsStore, options);
                    foreach (var row in rows.OfType<JsonObject>())
                    {
                        if (row["value"] is JsonObject record && record["hash"] is JsonValue h && h.TryGetValue<string>(out var value) && value == hash &&
                            record["content"] is JsonValue content && content.TryGetValue<string>(out var text))
                        {
                            var bytes = Utf8.GetBytes(text);
                            if (ResearchAssets.Hash(bytes) != hash) throw new InvalidDataException("Search cache Asset checksum mismatch.");
                            using (var output = File.Create(destination)) output.Write(bytes);
                            db.Commit();
                            return true;
                        }
                    }
                    if (rows.Count < 256) break;
                    options["afterKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                    options["afterPrimaryKey"] = rows[^1]!["primaryKey"]!.DeepClone();
                }
                db.Commit();
            }
            finally { db.Dispose(); }
        }
        return false;
    }

    internal static PluginRuntime.AssetContent? OpenPublished(string root, string preset, string room, string url, JsonObject record)
    {
        var path = room.Length > 0 ? RoomLocation(root, preset, room) : PresetLocation(root, preset);
        if (!File.Exists(path)) return null;
        try
        {
            using var db = new LibraryDb(path, false);
            if (!db.Schema().GetObject("stores").ContainsKey(AssetsStore)) return null;
            db.ConfigurePolicy(CachePolicy, HostRole);
            db.Begin([AssetsStore], "readonly");
            var value = db.Get(AssetsStore, url);
            db.Commit();
            if (value is null) return null;
            var asset = ReadAssetRecord(url, value);
            if (record.GetString("hash") is { Length: > 0 } hash && hash != asset.Hash) return null;
            var bytes = Utf8.GetBytes(asset.Content);
            var page = asset.Page;
            var metadata = ResearchAssets.ReadStoredUrlsStored(asset.Metadata);
            var name = page ? metadata.GetString("title") : "search-result.json";
            return new(page ? "text/markdown" : "application/json", bytes.Length,
                _ => OneChunk(bytes), Name: page ? name + ".md" : name, Writable: false);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException or IOException)
        {
            return null;
        }
    }

    private static async IAsyncEnumerable<byte[]> OneChunk(byte[] bytes)
    {
        await Task.Yield();
        yield return bytes;
    }
}
