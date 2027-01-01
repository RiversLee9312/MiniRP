using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private const string StateStore = "state";

    private static JsonObject Record(string key, JsonObject value, int revision) =>
        new() { ["key"] = key, ["value"] = value.DeepClone(), ["revision"] = revision };

    // Keep the transfer path stable for existing room, session and preset archives.
    internal static void EnsureStateLibrary(string path)
    {
        var records = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var existing = File.Exists(path);
        if (existing)
        {
            using var legacy = MemoryDb.ReadOnly(path);
            if (!legacy.HasEntriesTable()) return;
            foreach (var row in legacy.Query("SELECT key,content,revision FROM entries"))
                records.Add(row["key"], Record(row["key"], JsonValues.ParseObject(row["content"]),
                    int.Parse(row["revision"], System.Globalization.CultureInfo.InvariantCulture)));
        }

        using var lease = new FileLease(path, true);
        var stage = path + "." + WorkspaceIds.New();
        try
        {
            using (var db = new LibraryDb(stage, true))
            {
                db.Begin([], "versionchange", 1);
                db.CreateStore(StateStore, new());
                foreach (var (key, record) in records) db.Put(StateStore, key, record);
                db.Commit();
            }
            using (var verify = new LibraryDb(stage, false))
            {
                verify.Begin([StateStore], "readonly");
                foreach (var (key, record) in records)
                    if (!JsonNode.DeepEquals(record, verify.Get(StateStore, key)))
                        throw new InvalidDataException("State Library migration failed.");
                verify.Commit();
            }
            if (existing)
            {
                using (var legacy = MemoryDb.OpenScratch(path))
                {
                    legacy.Query("PRAGMA wal_checkpoint(TRUNCATE)");
                    if (legacy.Query("PRAGMA journal_mode=DELETE").Single()["journal_mode"] != "delete")
                        throw new IOException("Close the state database before migration.");
                }
                File.Replace(stage, path, path + ".rollback");
            }
            else File.Move(stage, path);
        }
        finally { File.Delete(stage); }
    }

    private JsonObject State(PluginPackage package, JsonObject environment, JsonObject args)
    {
        lock (PackageGate)
        {
            RequireScope(package, environment.GetString("preset"));
            var key = args.GetString("key");
            var declaration = FindDeclaration(package, "stateEntries", "key", key);
            var scope = declaration.GetString("scope");
            var path = ScopedDatabase("structured", package.StorageKey, environment, scope);
            EnsureStateLibrary(path);
            using var db = new LibraryDb(path, false);
            db.Begin([StateStore], "readonly");
            var record = db.Get(StateStore, key) as JsonObject ?? Record(key, declaration.GetObject("initial"), 0);
            db.Commit();
            record["scope"] = scope;
            return record;
        }
    }

    private string StateContainer(StorageSession session, PluginPackage package, JsonObject environment, string scope, CancellationToken ct)
    {
        lock (PackageGate)
        {
            RequireScope(package, environment.GetString("preset"));
            var path = ScopedDatabase("structured", package.StorageKey, environment, scope);
            var entries = package.Manifest.GetArray("stateEntries").OfType<JsonObject>()
                .Where(item => item.GetString("scope") == scope).ToDictionary(item => item.GetString("key"), StringComparer.Ordinal);
            var legacyPath = ScopedDatabase("data", package.StorageKey, environment, scope);
            var migrated = MigratePluginData(legacyPath, ct);
            var binding = LibraryAccessBinding.Available(scope, DatabaseScope(environment, scope));
            if (entries.Count == 0) return migrated is not null ? session.MountLegacyData(migrated, accessBinding: binding) :
                throw new UnauthorizedAccessException("No state entries or legacy data in this scope.");
            EnsureStateLibrary(path);
            using var db = new LibraryDb(path, false);
            db.Begin([StateStore], "readonly");
            var missing = entries.Where(pair => db.Get(StateStore, pair.Key) is null).ToArray();
            db.Commit();
            if (missing.Length > 0)
            {
                using var lease = new FileLease(path, true);
                using var writer = new LibraryDb(path, true);
                writer.Begin([StateStore], "readwrite");
                foreach (var (key, entry) in missing)
                    writer.Put(StateStore, key, Record(key, entry.GetObject("initial"), 0), true);
                writer.Commit();
            }
            var container = session.MountLibrary("state.library", path, entries.Keys.ToHashSet(StringComparer.Ordinal),
                library => CommitState(package, environment, path, entries, library),
                accessBinding: binding);
            return migrated is null ? container : session.MountLegacyData(migrated, container, binding);
        }
    }

    private void CommitState(PluginPackage package, JsonObject environment, string path,
        Dictionary<string, JsonObject> entries, LibraryDb writer)
    {
        lock (PackageGate)
        {
            RequireScope(package, environment.GetString("preset"));
            var notices = new List<JsonObject>();
            var committed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                // A separate reader sees only the previously committed revision.
                using (var previous = new LibraryDb(path, false))
                {
                    previous.Begin([StateStore], "readonly");
                    foreach (var (key, entry) in entries)
                    {
                        var before = previous.Get(StateStore, key)!.AsObject();
                        var next = writer.Get(StateStore, key) as JsonObject;
                        if (JsonNode.DeepEquals(before, next)) continue;
                        if (next?["value"] is not JsonObject value || JsonValues.Serialize(value).Length > 32768)
                            throw new ArgumentException("State value must be a JSON object up to 32,768 characters.");
                        var revision = before.GetInt32("revision");
                        if (next.GetInt32("revision", -1) != revision)
                            throw new InvalidOperationException("State changed. Read the current revision.");
                        var changed = !JsonNode.DeepEquals(value, before["value"]);
                        var record = Record(key, value, changed ? checked(revision + 1) : revision);
                        writer.Put(StateStore, key, record);
                        if (!changed) continue;
                        record["name"] = "state.changed";
                        record["previous"] = before["value"]?.DeepClone();
                        record["scope"] = entry.GetString("scope");
                        record["package"] = package.PackageName;
                        record["signer"] = package.Signer;
                        var handler = package.Bind(entry.GetString("onChange"));
                        if (handler.Length > 0 && !EnqueueRoute(package, handler, record,
                            (JsonObject)environment.DeepClone(), committed.Task))
                            throw new InvalidOperationException("Plugin event queue is full. The state was not changed.");
                        notices.Add(record);
                    }
                    previous.Commit();
                }
                writer.Commit();
                committed.SetResult(true);
            }
            finally { committed.TrySetResult(false); }
            foreach (var notice in notices) stateChanged?.Invoke(notice);
        }
    }
}
