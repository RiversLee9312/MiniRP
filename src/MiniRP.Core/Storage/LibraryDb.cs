using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Object store and index names are always bound values. No caller supplies SQL or a table name.
internal sealed partial class LibraryDb : IDisposable
{
    private const int Format = 0x4D52504C;
    private const string TermsSchema = "CREATE TABLE terms(store TEXT NOT NULL,name TEXT NOT NULL,term TEXT NOT NULL,key TEXT NOT NULL,original TEXT NOT NULL,PRIMARY KEY(store,name,term,key))";
    private const string TermsByRecord = "CREATE INDEX terms_record ON terms(store,key)";
    private readonly MemoryDb db;
    private bool writable;
    private AgentSessionLibrary? session;
    private string? temporaryPath;

    // The only reusable images are these two empty, fixed schemas. Every
    // session still gets a private SQLite connection and independent memory.
    private static readonly EmptySessionSchema MemorySchema = new(false);
    private static readonly EmptySessionSchema HistorySchema = new(true);

    internal static LibraryDb Session(AgentSessionLibrary source, bool history)
    {
        var library = (history ? HistorySchema : MemorySchema).Open();
        library.session = source;
        return library;
    }

    private sealed class EmptySessionSchema(bool history)
    {
        private readonly object gate = new();
        private byte[]? image;
        private bool attempted;

        internal LibraryDb Open()
        {
            byte[]? template;
            lock (gate)
            {
                if (!attempted)
                {
                    var fresh = CreateSessionSchema(history);
                    // Serialize before attaching the owner or starting a guest
                    // transaction. A failed optional cache never poisons opens.
                    try { image = fresh.Image(); }
                    catch (Exception error) when (ImageUnavailable(error)) { }
                    catch { fresh.Dispose(); throw; }
                    attempted = true;
                    return fresh;
                }
                template = image;
            }
            if (template is not null)
            {
                try { return EditImage(template); }
                catch (Exception error) when (ImageUnavailable(error))
                {
                    lock (gate) image = null;
                }
            }
            return CreateSessionSchema(history);
        }

        private static bool ImageUnavailable(Exception error) => error is
            IOException or InvalidOperationException or EntryPointNotFoundException or PlatformNotSupportedException;
    }

    private static LibraryDb CreateSessionSchema(bool history)
    {
        var library = new LibraryDb(":memory:", true);
        try
        {
            library.Begin([], "versionchange", 1);
            library.CreateStore(history ? "messages" : "notes", new());
            if (!history) library.CreateStore("jobs", new());
            library.Commit();
            return library;
        }
        catch { library.Dispose(); throw; }
    }
    private abstract record Transaction
    {
        internal long? StartChanges { get; init; }
        internal sealed record Data(HashSet<string> Stores, bool Writable) : Transaction;
        internal sealed record Schema(int Version) : Transaction;
        internal bool CanWrite => this is not Data { Writable: false };
    }

    private Transaction? transaction;
    internal bool IsWriting => transaction?.CanWrite == true;
    internal int Version => int.Parse(db.Query("PRAGMA user_version").Single()["user_version"]);

    internal LibraryDb(string file, bool writable) : this(writable ? MemoryDb.OpenScratch(file) : MemoryDb.ReadOnly(file), writable) { }

    private LibraryDb(MemoryDb connection, bool writable)
    {
        db = connection;
        this.writable = writable;
        try
        {
            db.Execute("PRAGMA trusted_schema=OFF");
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
    internal byte[] Image() => db.Image();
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
        var stores = new JsonObject();
        foreach (var row in db.Query("SELECT name,options FROM stores ORDER BY name"))
        {
            var spec = JsonValues.ParseObject(row["options"]);
            spec["indexes"] = new JsonObject();
            stores[row["name"]] = spec;
        }
        foreach (var row in db.Query("SELECT store,name,options FROM indexes ORDER BY store,name"))
            stores[row["store"]]!["indexes"]![row["name"]] = JsonNode.Parse(row["options"]);
        return new() { ["version"] = transaction is Transaction.Schema schema ? schema.Version : Version, ["stores"] = stores };
    }

    internal sealed class Scope(string mode)
    {
        private enum Phase { Opening, Active, Ended }
        private Phase phase;

        internal string Id { get; } = WorkspaceIds.New();
        internal string Mode { get; } = mode;
        internal bool IsActive => phase == Phase.Active;
        internal void Require(string method)
        {
            if (method is "close" or "abort") return;
            if (method == "begin" ? phase != Phase.Opening : phase != Phase.Active)
                throw new InvalidOperationException("The Library scope cannot accept this operation.");
        }
        internal void Start() => phase = Phase.Active;
        internal void End() => phase = Phase.Ended;
    }

    internal Scope? Invocation { get; set; }
    internal string? InvocationScope => Invocation?.Id;
    internal string? InvocationMode => Invocation?.Mode;

    internal JsonObject DescribeInvocation(string mode)
    {
        var schema = Schema();
        if (mode.Length != 0)
        {
            if (mode is not ("readonly" or "readwrite")) throw new ArgumentException("Expected a Library read or edit scope.");
            Invocation = new(mode);
            schema["scopeId"] = InvocationScope;
        }
        return schema;
    }

    // A combined internal open/begin uses exactly the stores and mode the
    // ordinary client would derive from the newly described scope.
    internal JsonObject InvocationBeginArguments(JsonObject schema, string url)
    {
        if (Invocation is not { } invocation)
            throw new InvalidOperationException("Open an invocation scope before beginning its transaction.");
        return new()
        {
            ["url"] = url, ["scopeId"] = invocation.Id, ["mode"] = invocation.Mode,
            ["stores"] = new JsonArray(schema.GetObject("stores").Select(store => JsonValue.Create(store.Key)).ToArray())
        };
    }

    internal static JsonObject ClosedInvocationResult(JsonNode? result)
    {
        var receipt = result?.AsObject() ?? new JsonObject();
        receipt["closed"] = true;
        return receipt;
    }

    internal void RequireInvocation(JsonObject args, string method)
    {
        if ((InvocationScope ?? "") != args.GetString("scopeId"))
            throw new UnauthorizedAccessException("The Library scope is closed or belongs to another Execution.");
        Invocation?.Require(method);
    }

    internal void Begin(IEnumerable<string> stores, string mode, int version = 0, bool allowEmpty = false,
        CancellationToken ct = default)
    {
        if (transaction is not null) throw new InvalidOperationException("A transaction is already active.");
        Transaction pending = mode switch
        {
            "readonly" or "readwrite" => new Transaction.Data(stores.ToHashSet(StringComparer.Ordinal), mode == "readwrite"),
            "versionchange" => new Transaction.Schema(version),
            _ => throw new ArgumentException("Invalid transaction mode.")
        };
        if (!writable && pending.CanWrite) throw new UnauthorizedAccessException("This library is read-only.");
        if (pending is Transaction.Schema schema)
        {
            if (schema.Version <= Version) throw new ArgumentException("The new version must be greater.");
        }
        else if (pending is Transaction.Data data && (!allowEmpty && data.Stores.Count == 0 || data.Stores.Any(n => !HasStore(n))))
            throw new ArgumentException("Unknown object store.");
        db.Execute(pending.CanWrite ? "BEGIN IMMEDIATE" : "BEGIN");
        transaction = pending with { StartChanges = pending.CanWrite ? ChangeCount() : null };
        try { session?.Begin(pending.CanWrite, pending is Transaction.Schema, ct); }
        catch { Abort(); throw; }
    }

    internal void Upgrade(int version)
    {
        if (transaction is not { CanWrite: true } active || session is not null)
            throw new UnauthorizedAccessException("Schema changes require a writable file-backed Library transaction.");
        if (version <= (active is Transaction.Schema schema ? schema.Version : Version))
            throw new ArgumentException("The new schema version must be greater.");
        transaction = new Transaction.Schema(version) { StartChanges = active.StartChanges };
    }

    internal void Commit()
    {
        if (transaction is not { } active) throw new InvalidOperationException("No active transaction.");
        if (session is not null)
        {
            // Only the changed public notes go back to the owner. The sort and
            // search indexes are private to this transaction.
            try { session.Commit(); }
            finally { Abort(); }
            return;
        }
        if (active is Transaction.Schema schema) db.Execute($"PRAGMA user_version={schema.Version}");
        var revision = RecordObservation(active);
        db.Execute("COMMIT");
        transaction = null;
        if (revision is not null) observedCommit!(revision);
    }

    internal void Abort()
    {
        if (transaction is null) return;
        try { db.Execute("ROLLBACK"); }
        finally { transaction = null; session?.Dispose(); }
    }

    private bool HasStore(string store) => db.Query("SELECT 1 FROM stores WHERE name=?", store).Count != 0;
    private void Require(string store, bool write = false, bool schema = false)
    {
        if (transaction is not { } active || write && !active.CanWrite ||
            active is Transaction.Data data && (schema || !data.Stores.Contains(store)))
            throw new UnauthorizedAccessException("Operation outside transaction scope.");
        if (store.Length is 0 or > 200 || store.Contains('\0')) throw new ArgumentException("Invalid store name.");
    }

    internal void CreateStore(string store, JsonObject options)
    {
        Require(store, true, true);
        db.Execute("INSERT INTO stores(name,options) VALUES(?,?)", store, JsonValues.Serialize(options));
    }

    internal void DeleteStore(string store)
    {
        Require(store, true, true);
        Clear(store);
        db.Execute("DELETE FROM indexes WHERE store=?", store);
        db.Execute("DELETE FROM stores WHERE name=?", store);
    }

    internal void Clear(string store)
    {
        Require(store, true);
        db.Execute("DELETE FROM fulltext WHERE rowid IN (SELECT id FROM records WHERE store=?)", store);
        db.Execute("DELETE FROM terms WHERE store=?", store);
        db.Execute("DELETE FROM records WHERE store=?", store);
    }

    private static JsonNode? Field(JsonNode? record, string path)
    {
        foreach (var field in path.Split('.')) record = (record as JsonObject)?[field];
        return record;
    }

    // A logical edit must still address the scanned row, including array-valued inline keys.
    internal static void RequireInlineKey(JsonNode? value, string keyPath, JsonNode primaryKey)
    {
        if (!JsonNode.DeepEquals(Field(value, keyPath), primaryKey))
            throw new UnauthorizedAccessException("Cannot edit an inline primary key.");
    }

    private static string Key(JsonNode? key)
    {
        if (key is JsonArray array) return "A" + string.Concat(array.Select(item => Key(item) + "!"));
        if (key is JsonObject address && address["type"] is JsonValue discriminator &&
            discriminator.TryGetValue<string>(out var kind) && SkillUrlValue.IsKind(kind))
        {
            var href = SkillUrlValue.Read(address, kind);
            return "U" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(kind + "\0" + href));
        }
        if (key?.GetValueKind() == JsonValueKind.String)
            return "S" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(key.GetValue<string>()));
        if (key?.GetValueKind() == JsonValueKind.Number && double.TryParse(key.ToString(),
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
        {
            var bits = BitConverter.DoubleToUInt64Bits(number == 0 ? 0 : number);
            return "0" + (number < 0 ? ~bits : bits ^ (1UL << 63)).ToString("X16");
        }
        throw new ArgumentException("A key must be a finite number, string, URL object or array of keys.");
    }

    internal JsonNode? Get(string store, JsonNode key)
    {
        Require(store);
        if (session is not null) return session.Read(store, key);
        var row = db.Query("SELECT value FROM records WHERE store=? AND key=?", store, Key(key)).SingleOrDefault();
        return row is null ? null : JsonNode.Parse(row["value"]);
    }

    internal JsonNode Put(string store, JsonNode? key, JsonNode? value, bool add = false)
    {
        Require(store, true);
        var metadata = db.Query("SELECT options,next_key FROM stores WHERE name=?", store).SingleOrDefault()
            ?? throw new ArgumentException("Missing object store.");
        var options = JsonValues.ParseObject(metadata["options"]);
        var path = options.GetString("keyPath");
        var generated = long.Parse(metadata["next_key"]);
        if (path.Length > 0)
        {
            if (key is not null) throw new ArgumentException("Inline keys come from the stored value.");
            key = Field(value, path);
        }
        if (options.GetBoolean("autoIncrement"))
        {
            if (key is null)
            {
                key = JsonValue.Create(generated);
                if (path.Length > 0)
                {
                    if (path.Contains('.') || value is not JsonObject) throw new ArgumentException("Expected a simple key path.");
                    value = value.DeepClone();
                    value[path] = generated;
                }
            }
            if (key!.GetValueKind() == JsonValueKind.Number && long.TryParse(key.ToString(), out var n) && n >= generated)
                db.Execute("UPDATE stores SET next_key=? WHERE name=?", checked(n + 1), store);
        }
        session?.Track(store, key, value, add, deleting: false);
        var ordered = Key(key);
        var encoded = JsonValues.Serialize(value);
        if (!add) RemoveRecord(store, ordered);
        db.Execute("INSERT INTO records(store,key,original,value) VALUES(?,?,?,?)", store, ordered, JsonValues.Serialize(key), encoded);
        if (!options.GetBoolean("skipFullText")) IndexText(store, ordered, value);
        foreach (var index in db.Query("SELECT name,options FROM indexes WHERE store=?", store))
            Index(store, ordered, value, index["name"], JsonValues.ParseObject(index["options"]));
        return key!.DeepClone();
    }

    private void IndexText(string store, string ordered, JsonNode? value)
    {
        var body = new StringBuilder();
        Text(value, body);
        if (body.Length > 0)
            db.Execute("INSERT INTO fulltext(rowid,body) SELECT id,? FROM records WHERE store=? AND key=?", Fold(body.ToString()), store, ordered);
    }

    internal void Delete(string store, JsonNode key)
    {
        Require(store, true);
        session?.Track(store, key, null, add: false, deleting: true);
        RemoveRecord(store, Key(key));
    }

    private void RemoveRecord(string store, string encoded)
    {
        db.Execute("DELETE FROM fulltext WHERE rowid IN (SELECT id FROM records WHERE store=? AND key=?)", store, encoded);
        db.Execute("DELETE FROM terms WHERE store=? AND key=?", store, encoded);
        db.Execute("DELETE FROM records WHERE store=? AND key=?", store, encoded);
    }

    private static string Fold(string s) => s.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
    private static void Text(JsonNode? node, StringBuilder buffer)
    {
        switch (node)
        {
            case JsonObject obj when obj.ContainsKey("$minirpBinary"): break;
            case JsonObject obj:
                foreach (var pair in obj) Text(pair.Value, buffer);
                break;
            case JsonArray items:
                foreach (var item in items) Text(item, buffer);
                break;
            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                buffer.AppendLine(value.GetValue<string>());
                break;
        }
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
