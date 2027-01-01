using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Object store and index names are always bound values. No caller supplies SQL or a table name.
internal sealed partial class LibraryDb : IDisposable
{
    internal const int Format = 0x4D52504C;
    private const string TermsSchema = "CREATE TABLE terms(store TEXT NOT NULL,name TEXT NOT NULL,term TEXT NOT NULL,key TEXT NOT NULL,original TEXT NOT NULL,PRIMARY KEY(store,name,term,key))";
    private const string TermsByRecord = "CREATE INDEX terms_record ON terms(store,key)";
    private readonly MemoryDb db;
    private bool writable;
    private AgentSessionLibrary? session;
    private string? temporaryPath;
    private LibraryPolicy? policy;
    private string? policyRole;
    private long discardedChanges;
    private Action<LibraryDb, string>? committingHook;
    private bool trusted;

    private long RawChangeCount() =>
        long.Parse(db.Query("SELECT total_changes() AS changes").Single()["changes"]);

    internal T Host<T>(Func<T> action)
    {
        var previousPolicy = policy;
        var previousRole = policyRole;
        var previousTrusted = trusted;
        policy = null;
        policyRole = null;
        trusted = true;
        try { return action(); }
        finally { policy = previousPolicy; policyRole = previousRole; trusted = previousTrusted; }
    }

    internal void Host(Action action) => Host(() => { action(); return true; });

    // A rejected operation must not retain partial rows, indexes or changes
    // from this call inside the surrounding real transaction.
    private void ExecuteAtomically(Action operation)
    {
        const string savepoint = "minirp_operation";
        var before = RawChangeCount();
        db.Execute("SAVEPOINT " + savepoint);
        try
        {
            operation();
            db.Execute("RELEASE " + savepoint);
        }
        catch
        {
            try
            {
                try { db.Execute("ROLLBACK TO " + savepoint); }
                finally { try { db.Execute("RELEASE " + savepoint); } catch { } }
            }
            catch { }
            var after = RawChangeCount();
            if (after > before) discardedChanges += after - before;
            throw;
        }
    }

    internal MemoryDb Connection => db;

    internal LibraryDb(string file, bool writable) : this(writable ? MemoryDb.OpenScratch(file) : MemoryDb.ReadOnly(file), writable) { }

    private LibraryDb(MemoryDb connection, bool writable, bool embedded = false)
    {
        db = connection;
        this.writable = writable;
        try
        {
            db.Execute("PRAGMA trusted_schema=OFF");
            if (embedded) return;
            var format = int.Parse(db.Query("PRAGMA application_id").Single()["application_id"]);
            if (format == Format)
            {
                if (db.Query("SELECT 1 FROM sqlite_schema WHERE type IN ('view','trigger') LIMIT 1").Count != 0)
                    throw new InvalidDataException("A library cannot contain views or triggers.");
                return;
            }
            if (!writable || format != 0 || db.Query("SELECT 1 FROM sqlite_schema LIMIT 1").Count != 0)
                throw new InvalidDataException("Expected a MiniRP library.");
            db.Execute("BEGIN IMMEDIATE");
            db.Execute($"PRAGMA application_id={Format}");
            db.Execute("CREATE TABLE stores(name TEXT PRIMARY KEY, options TEXT NOT NULL, next_key INTEGER NOT NULL DEFAULT 1)");
            db.Execute("CREATE TABLE records(id INTEGER PRIMARY KEY, store TEXT NOT NULL, key TEXT NOT NULL, original TEXT NOT NULL, value TEXT NOT NULL, UNIQUE(store,key))");
            db.Execute("CREATE TABLE indexes(store TEXT NOT NULL,name TEXT NOT NULL,options TEXT NOT NULL,PRIMARY KEY(store,name))");
            db.Execute(TermsSchema + " WITHOUT ROWID");
            db.Execute(TermsByRecord);
            db.Execute("CREATE VIRTUAL TABLE fulltext USING fts5(body,tokenize='trigram')");
            db.Execute("COMMIT");
        }
        catch { db.Dispose(); throw; }
    }

    internal static LibraryDb ReadImage(byte[] bytes) => new(MemoryDb.FromImage(bytes), false);
    internal static LibraryDb EditImage(byte[] bytes) => new(MemoryDb.FromImage(bytes, writable: true), true);
    internal byte[] Image()
    {
        if (policy is not null)
            throw new UnauthorizedAccessException("Raw library bytes are unavailable for a managed Library.");
        return db.Image();
    }
    internal long SizeBytes => long.Parse(db.Query("PRAGMA page_size").Single()["page_size"]) *
        long.Parse(db.Query("PRAGMA page_count").Single()["page_count"]);

    internal static LibraryDb Projection(string store, bool writable, Action<LibraryDb> populate)
    {
        var db = new LibraryDb(":memory:", true);
        try
        {
            db.LimitProjectionSize();
            db.Begin([], "versionchange", 1);
            db.CreateStore(store, new());
            populate(db);
            db.Commit();
            if (!writable) db.SealReadOnly();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal void SealReadOnly()
    {
        db.Execute("PRAGMA query_only=ON");
        writable = false;
    }

    // Limit transient projections without serializing them to measure their size.
    internal void LimitProjectionSize()
    {
        var pageSize = int.Parse(db.Query("PRAGMA page_size").Single()["page_size"]);
        db.Execute($"PRAGMA max_page_count={MessageAttachments.MaxAssetBytes / pageSize}");
    }

    // Published overlays can be atomically replaced while the reader is open.
    // Keep one immutable file per reader and let normal orphan GC reclaim a crash.
    internal static async Task<LibraryDb> ReadSnapshot(string directory, PluginRuntime.AssetContent source, CancellationToken ct)
    {
        var path = await AssetCodecs.Stage(directory, source, AgentAssetStorage.FilePrefix, MessageAttachments.MaxAssetBytes, ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            using (var input = File.OpenRead(path))
            {
                var header = new byte[Math.Min(input.Length, 100)];
                input.ReadExactly(header);
                MemoryDb.RequireHeader(header);
            }
            return new LibraryDb(path, false) { temporaryPath = path };
        }
        catch { File.Delete(path); throw; }
    }

    internal static async Task<byte[]> ReadBytes(PluginRuntime.AssetContent asset, int limit, CancellationToken ct)
    {
        using var bytes = new MemoryStream();
        await foreach (var chunk in asset.Chunks(ct))
        {
            ct.ThrowIfCancellationRequested();
            if (bytes.Length + chunk.Length > limit) throw new InvalidDataException("The library is too large.");
            bytes.Write(chunk);
        }
        return bytes.ToArray();
    }

    internal static byte[] Document(string store, JsonObject document) =>
        Documents(store, [("root", document)]);

    internal static byte[] Documents(string store, IEnumerable<(string Key, JsonObject Value)> records)
    {
        using var library = new LibraryDb(":memory:", true);
        library.Begin([], "versionchange", 1);
        library.CreateStore(store, new());
        foreach (var (key, value) in records) library.Put(store, key, value);
        library.Commit();
        return library.db.Image();
    }

    internal static JsonObject ReadDocument(string store, byte[] bytes)
    {
        using var library = ReadImage(bytes);
        library.Begin([store], "readonly");
        var record = library.Get(store, "root") as JsonObject ?? throw new InvalidDataException("Missing library document.");
        library.Commit();
        return record;
    }

    internal JsonObject Schema()
    {
        var canInspect = trusted || InvocationUpgrading && Invocation?.IsActive == true;
        var stores = new JsonObject();
        foreach (var row in db.Query("SELECT name,options FROM stores ORDER BY name"))
        {
            var managed = PolicyStore(row["name"]);
            if (policy is not null && (managed is null || !managed.AllowsRead(policyRole!))) continue;
            var spec = JsonValues.ParseObject(row["options"]);
            if (managed is not null) ProjectManagedFields(spec, managed, policyRole!);
            spec["access"] ??= AllowTableAccess();
            if (!canInspect && RuleDenied(spec["access"]?["read"])) continue;
            if (spec["fields"] is JsonObject fields)
            {
                foreach (var (name, field) in fields.ToArray())
                {
                    if (field is not JsonObject declaration) continue;
                    if (!canInspect && RuleDenied(declaration["access"]?["read"]))
                    {
                        fields.Remove(name);
                        if (TopField(spec.GetString("keyPath")) == name) spec.Remove("keyPath");
                        continue;
                    }
                    declaration["access"] ??= AllowFieldAccess();
                    declaration["optional"] ??= false;
                    declaration["unique"] ??= name == spec.GetString("keyPath");
                    if (!declaration.ContainsKey("constraints")) declaration["constraints"] = null;
                }
            }
            spec["indexes"] = new JsonObject();
            stores[row["name"]] = spec;
        }
        foreach (var row in db.Query("SELECT store,name,options FROM indexes ORDER BY store,name"))
        {
            if (!stores.ContainsKey(row["store"])) continue;
            var indexOptions = JsonValues.ParseObject(row["options"]);
            var indexedField = TopField(indexOptions.GetString("keyPath"));
            if (!PolicyAllowsFieldRead(row["store"], indexedField)) continue;
            var spec = stores[row["store"]]!.AsObject();
            if (!canInspect && spec["fields"] is JsonObject visibleFields && !visibleFields.ContainsKey(indexedField) &&
                StoreOptions(row["store"]).GetObject("fields").ContainsKey(indexedField)) continue;
            indexOptions["kind"] ??= indexOptions.ContainsKey("dimensions") ? "vector" : "key";
            if (indexOptions.GetString("kind") == "key")
            {
                indexOptions["unique"] ??= false;
                indexOptions["multiEntry"] ??= false;
            }
            spec["indexes"]![row["name"]] = indexOptions;
        }
        return new() { ["version"] = transaction is Transaction.Schema schema ? schema.Version : Version,
            ["stores"] = stores, ["access"] = ReadLibraryAccess() };
    }

    internal void CreateStore(string store, JsonObject options)
    {
        Require(store, true, true);
        db.Execute("INSERT INTO stores(name,options) VALUES(?,?)", store, JsonValues.Serialize(options));
    }

    internal void DeleteStore(string store)
    {
        Require(store, true, true);
        ClearRecords(store);
        db.Execute("DELETE FROM indexes WHERE store=?", store);
        db.Execute("DELETE FROM stores WHERE name=?", store);
    }

    internal void Clear(string store)
    {
        Require(store, true);
        var storePolicy = policy is null ? null : RequirePolicyAccess(store, true);
        if (storePolicy is { AllowClear: false })
            throw new UnauthorizedAccessException("Delete records individually.");
        var options = StoreOptions(store);
        RequireDeclaredTableOperation(store, options, "removeAll", null, null, null);
        if (storePolicy is not null || !trusted && options.ContainsKey("access"))
        {
            foreach (var row in db.Query("SELECT original,value FROM records WHERE store=?", store))
            {
                var value = JsonNode.Parse(row["value"]);
                if (storePolicy is not null) RequireDeletable(storePolicy, value);
                RequireDeclaredTableOperation(store, options, "remove", JsonNode.Parse(row["original"]), value, null);
            }
        }
        ClearRecords(store);
    }

    private void ClearRecords(string store)
    {
        ExecuteAtomically(() =>
        {
            db.Execute("DELETE FROM fulltext WHERE rowid IN (SELECT id FROM records WHERE store=?)", store);
            db.Execute("DELETE FROM terms WHERE store=?", store);
            db.Execute("DELETE FROM records WHERE store=?", store);
        });
    }

    public void Dispose()
    {
        try { Abort(); }
        finally
        {
            try { db.Dispose(); }
            finally
            {
                if (temporaryPath is { } path)
                {
                    temporaryPath = null;
                    File.Delete(path);
                }
            }
        }
    }
}
