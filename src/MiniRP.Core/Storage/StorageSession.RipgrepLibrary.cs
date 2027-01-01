using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class StorageSession
{
    private async Task SearchLibrary(string url, string file, JsonObject request, bool replace, Results results, CancellationToken ct)
    {
        var opened = Resolve(url, replace ? ResourceAccess.Read | ResourceAccess.Write : ResourceAccess.Read);
        var close = opened.Database is null;
        var args = new JsonObject { ["url"] = url };
        if (close) await Call("library.open", args, ct);
        try
        {
            var db = opened.Database!;
            SearchRecords(db, file, request, replace, results, opened.Managed, ct);
            try
            {
                if (replace && !request.GetBoolean("dryRun"))
                {
                    Check(opened, ResourceAccess.Read | ResourceAccess.Write);
                    await Call("library.commit", args, ct);
                }
                else db.Abort();
            }
            catch
            {
                if (opened.Database == db) db.Abort();
                throw;
            }
        }
        finally
        {
            if (close && !opened.Closed) await Library("close", opened, args, CancellationToken.None);
        }
    }

    // Leave the transaction open for the caller's normal managed/remote commit path.
    private static void SearchRecords(LibraryDb db, string file, JsonObject request, bool replace,
        Results results, Mount? mount, CancellationToken ct, Action<string, JsonObject>? validate = null)
    {
        if (db.HasRestrictedAccess(replace)) throw new UnauthorizedAccessException("Use an authorized Library scope for this Library.");
        var schema = db.Schema().GetObject("stores");
        var stores = request.GetArray("stores").Select(n => JsonValues.GetText(n)).Distinct().ToArray();
        if (stores.Length == 0) stores = schema.Select(s => s.Key).ToArray();
        var pointers = request.GetArray("pointers").Select(n => JsonValues.GetText(n)).ToHashSet(StringComparer.Ordinal);
        var edits = request.GetArray("edits");
        var applied = 0;
        db.Begin(stores, replace ? "readwrite" : "readonly");
        try
        {
            foreach (var store in stores)
            {
                var keyPath = schema[store].GetString("keyPath");
                var options = new JsonObject { ["limit"] = 64 };
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var rows = db.Scan(store, options, ct: ct);
                    foreach (var row in rows)
                    {
                        var key = row!["primaryKey"]!;
                        var record = row["value"];
                        var version = Convert.ToHexStringLower(ContentHash.Compute(Encoding.UTF8.GetBytes(record?.ToJsonString() ?? "null")));
                        var dirty = false;
                        Visit(record, "", updated => record = updated);
                        if (dirty)
                        {
                            if (keyPath.Length > 0) LibraryDb.RequireInlineKey(record, keyPath, key);
                            if (mount is not null && mount.Policy is null && !mount.Keys.Contains(JsonValues.GetText(key)))
                                throw new UnauthorizedAccessException("This state key is read-only.");
                            if (validate is not null)
                            {
                                var update = new JsonObject { ["store"] = store, ["key"] = key.DeepClone(), ["value"] = record?.DeepClone() };
                                validate("put", update);
                                record = update["value"];
                                if (keyPath.Length > 0) LibraryDb.RequireInlineKey(record, keyPath, key);
                            }
                            db.Put(store, keyPath.Length == 0 ? key : null, record);
                        }
                        options["afterKey"] = key.DeepClone();
                        options["afterPrimaryKey"] = key.DeepClone();

                        void Visit(JsonNode? node, string pointer, Action<string> write)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (node is JsonObject obj)
                            {
                                if (!obj.ContainsKey("$minirpBinary"))
                                    foreach (var field in obj.ToArray())
                                        Visit(field.Value, pointer + "/" + Escape(field.Key), value => obj[field.Key] = value);
                            }
                            else if (node is JsonArray array)
                            {
                                for (var i = 0; i < array.Count; i++)
                                    Visit(array[i], pointer + "/" + i, value => array[i] = value);
                            }
                            else if (node is JsonValue scalar && scalar.TryGetValue<string>(out var text) &&
                                (pointers.Count == 0 || pointers.Contains(pointer)))
                            {
                                if (!replace)
                                {
                                    var location = new JsonObject { ["store"] = store, ["key"] = key.DeepClone(),
                                        ["pointer"] = pointer, ["version"] = version };
                                    if (file.Length > 0) location["path"] = file;
                                    results.Search(text, null, location, ct);
                                    return;
                                }
                                var selected = new JsonArray();
                                foreach (var edit in edits.OfType<JsonObject>())
                                {
                                    if (edit.GetString("store") != store || !JsonNode.DeepEquals(edit["key"], key) ||
                                        !edit.ContainsKey("pointer") || edit.GetString("pointer") != pointer) continue;
                                    VerifyVersion(edit, version);
                                    selected.AddNode(edit.DeepClone());
                                }
                                if (selected.Count == 0) return;
                                VerifyVersion(request, version);
                                var (value, changes) = RipgrepEngine.Replace(text, new() { ["edits"] = selected }, ct);
                                applied += selected.Count;
                                results.Changes += changes;
                                write(value);
                                dirty = true;
                            }
                        }
                    }
                    if (rows.Count < 64) break;
                }
            }
            if (replace && (applied == 0 || applied != edits.Count))
                throw new ArgumentException("Each edit must target a visible string by store, key and JSON Pointer.");
        }
        catch { db.Abort(); throw; }
        static string Escape(string name) => name.Replace("~", "~0").Replace("/", "~1");
    }
}
