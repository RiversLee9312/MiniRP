using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private static string? MigratePluginData(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return null;
        using (var current = MemoryDb.ReadOnly(path))
            if (!current.HasEntriesTable()) return path;
        using var lease = new FileLease(path, true);
        var stage = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var legacy = MemoryDb.ReadOnly(path))
            {
                if (!legacy.HasEntriesTable()) return path;
                legacy.Execute("BEGIN");
                using (var db = new LibraryDb(stage, true))
                {
                    db.Begin([], "versionchange", 1);
                    db.CreateStore("entries", new());
                    foreach (var (key, record) in Records(legacy, ct)) db.Put("entries", key, record, add: true);
                    db.Commit();
                }
                using (var verify = new LibraryDb(stage, false))
                {
                    verify.Begin(["entries"], "readonly");
                    foreach (var (key, record) in Records(legacy, ct))
                        if (!JsonNode.DeepEquals(record, verify.Get("entries", key)))
                            throw new InvalidDataException("Plugin data migration verification failed.");
                    verify.Commit();
                }
                legacy.Execute("COMMIT");
            }
            using (var legacy = MemoryDb.OpenScratch(path))
            {
                legacy.Query("PRAGMA wal_checkpoint(TRUNCATE)");
                if (legacy.Query("PRAGMA journal_mode=DELETE").Single()["journal_mode"] != "delete")
                    throw new IOException("Close the plugin database before migration.");
            }
            ct.ThrowIfCancellationRequested();
            File.Replace(stage, path, path + ".rollback");
            return path;
        }
        finally { File.Delete(stage); }
    }

    private static IEnumerable<(string Key, JsonObject Record)> Records(MemoryDb legacy, CancellationToken ct)
    {
        var after = "";
        while (true)
        {
            var rows = legacy.Query("""
                SELECT key,content,revision,updated_at FROM entries WHERE key>? AND key NOT GLOB '_context/*'
                    AND key NOT GLOB '_archive/*' AND key NOT GLOB '_history/*' ORDER BY key LIMIT 64
                """, after);
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                after = row["key"];
                yield return (after, new()
                {
                    ["content"] = row["content"], ["revision"] = int.Parse(row["revision"], CultureInfo.InvariantCulture),
                    ["updatedAt"] = row["updated_at"]
                });
            }
            if (rows.Count < 64) yield break;
        }
    }
}

internal sealed partial class StorageSession
{
    private readonly HashSet<string> legacyDataFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Mount> scopedDataFiles = new(StringComparer.Ordinal);

    internal string MountLegacyData(string path, string? container = null, LibraryAccessBinding? accessBinding = null)
    {
        var legacy = MountLibrary("data.library", path, [], database => database.Commit(), accessBinding: accessBinding);
        var file = volumes[legacy];
        legacyDataFiles.Add(file.File);
        if (container is null) return legacy;
        scopedDataFiles[container] = file;
        return container;
    }

    internal bool AccessLegacyData(string method, JsonObject args, CancellationToken ct, out JsonNode? result)
    {
        result = null;
        var url = args.GetString("url");
        if (method.StartsWith("library.", StringComparison.Ordinal) && method is not ("library.open" or "library.close") &&
            handles.TryGetValue(url, out var opened) && legacyDataFiles.Contains(opened.File.File))
        {
            var database = opened.Database ?? throw new InvalidOperationException("Open the library first.");
            var operation = method[8..];
            database.RequireInvocation(args, operation);
            var closeAfter = operation is ("commit" or "abort") && args.GetBoolean("close");
            try
            {
                Check(opened, ResourceAccess.Read);
                result = Transaction(operation, database, args, ct, opened: null);
                if (closeAfter) result = LibraryDb.ClosedInvocationResult(result);
                return true;
            }
            catch
            {
                if (closeAfter) try { CloseLibrary(opened); } catch { }
                throw;
            }
            finally { if (closeAfter) CloseLibrary(opened); }
        }
        if (!scopedDataFiles.TryGetValue(url, out var file)) return false;
        if (method == "containerFS.file" && args.GetString("path") == file.Name)
        {
            result = JsonValue.Create(file.File);
            return true;
        }
        if (method != "containerFS.list" || args.GetString("path").Length != 0) return false;
        var entries = AccessMount(volumes[url], method, args).AsArray();
        entries.AddNode(new JsonObject { ["url"] = file.File, ["name"] = file.Name, ["kind"] = "file" });
        result = entries;
        return true;
    }
}
