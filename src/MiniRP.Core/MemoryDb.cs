using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class MemoryDb : IDisposable
{
    private nint _db;
    private readonly object _gate = new();
    private readonly bool _fts;
    private Dictionary<string, nint>? prepared;
    private bool sessionReaderHealthy = true;
    internal bool Writable { get; }
    internal string? NotesLibraryPath { get; set; }
    private const string EntrySchema = "entries(key TEXT PRIMARY KEY,content TEXT NOT NULL,revision INTEGER NOT NULL,updated_at TEXT NOT NULL)";
    private const string HistoryMessages = "_history/messages/";
    private const string NoteWithContent = "substr(key,1,1)<>'_' AND length(trim(content,?))>0";
    private const string NoteWhitespace = "\t\n\v\f\r \u0085\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000";
    private const string IndexedKeys = "key GLOB '" + HistoryMessages + "*' OR " +
        "(key NOT GLOB '_context/*' AND key NOT GLOB '_archive/*' AND key NOT GLOB '_history/*')";
    public string Path
    {
        get;
    }

    public MemoryDb(string path) : this(path, readOnly: false) { }

    private MemoryDb(string path, bool readOnly, bool initialize = true)
    {
        Path = path;
        Writable = !readOnly;
        if (!readOnly && path != ":memory:")
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        }

        try
        {
            var vfs = OperatingSystem.IsWindows() ? "win32-longpath" : null;
            Check(Open(NativePath(path), out _db, (readOnly ? 0x00000001 : 0x00000002 | 0x00000004) | 0x00010000, vfs));
            BusyTimeout(_db, 5000);
            if (!readOnly && initialize) _fts = Initialize();
        }
        catch
        {
            // A failed constructor never reaches the caller's using statement.
            Dispose();
            throw;
        }
    }

    private bool Initialize()
    {
        if (Path != ":memory:")
        {
            Execute("PRAGMA journal_mode=WAL");
        }

        Execute("CREATE TABLE IF NOT EXISTS " + EntrySchema);
        try
        {
            var hasIndex = Query("SELECT 1 FROM sqlite_master WHERE name='entry_search'").Count != 0;
            if (hasIndex && Query("PRAGMA user_version")[0]["user_version"] == "1")
            {
                return true;
            }
            Execute("BEGIN IMMEDIATE");
            try
            {
                if (hasIndex) Execute("DROP TABLE IF EXISTS entry_search");
                Execute("CREATE VIRTUAL TABLE IF NOT EXISTS entry_search USING fts5(key,content,tokenize='trigram')");
                Execute("INSERT INTO entry_search(key,content) SELECT key,content FROM entries WHERE (" + IndexedKeys +
                    ") AND key NOT IN (SELECT key FROM entry_search)");
                Execute("PRAGMA user_version=1");
                Execute("COMMIT");
            }
            catch { Execute("ROLLBACK"); throw; }
            if (hasIndex && int.Parse(Query("PRAGMA freelist_count")[0]["freelist_count"]) >= 256)
            {
                Execute("VACUUM");
                Execute("PRAGMA wal_checkpoint(TRUNCATE)");
            }
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    internal static MemoryDb ReadOnly(string path) => new(path, readOnly: true);

    internal static MemoryDb OpenScratch(string path) => new(path, readOnly: false, initialize: false);

    internal bool HasEntriesTable() => Query("SELECT name FROM sqlite_master WHERE type='table' AND name='entries'").Count > 0;

    internal string[] CheckpointNoteKeys(int limit) => SessionMemoryLibrary.IsActive(this)
        ? SessionMemoryLibrary.CheckpointNoteKeys(this, limit)
        : Query("SELECT key FROM entries WHERE " + NoteWithContent +
            " ORDER BY updated_at DESC, key LIMIT ?", NoteWhitespace, limit).Select(row => row["key"]).ToArray();

    internal bool HasCheckpointNote(string key) => SessionMemoryLibrary.IsActive(this) && SessionMemoryLibrary.IsPublicNoteKey(key)
        ? SessionMemoryLibrary.HasCheckpointNote(this, key)
        : Query("SELECT 1 FROM entries WHERE key=? AND " + NoteWithContent,
            key, NoteWhitespace).Count != 0;

    public void Execute(string sql, params object?[] values)
    {
        lock (_gate)
        {
            try
            {
                if (ChangesSchema(sql))
                {
                    InvalidateIdleSessionReaders();
                    FinalizeCachedStatements();
                }
                var statement = Prepare(sql, values);
                try
                {
                    var result = Step(statement);
                    if (result is not (100 or 101)) Check(result);
                }
                finally { ReleaseStatement(sql, statement); }
            }
            catch { sessionReaderHealthy = false; throw; }
        }
    }

    public List<Dictionary<string, string>> Query(string sql, params object?[] values) => Query(default, sql, values);

    // Register only while the connection lock is held. Disposal waits for a racing
    // callback before the next statement can start or the connection can close.
    private CancellationTokenRegistration InterruptOnCancel(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return token.UnsafeRegister(static state => Interrupt(((MemoryDb)state!)._db), this);
    }

    internal List<Dictionary<string, string>> Query(CancellationToken ct, string sql, params object?[] values)
    {
        lock (_gate)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                var statement = Prepare(sql, values);
                try
                {
                    using var registration = InterruptOnCancel(ct);
                    ct.ThrowIfCancellationRequested();
                    var result = new List<Dictionary<string, string>>();
                    int step;
                    while ((step = Step(statement)) == 100)
                    {
                        ct.ThrowIfCancellationRequested();
                        var row = new Dictionary<string, string>(StringComparer.Ordinal);
                        for (var i = 0; i < ColumnCount(statement); i++)
                        {
                            var text = ColumnText(statement, i);
                            row[Marshal.PtrToStringUTF8(ColumnName(statement, i))!] =
                                text == 0 ? "" : Marshal.PtrToStringUTF8(text, ColumnBytes(statement, i));
                        }
                        result.Add(row);
                    }
                    ct.ThrowIfCancellationRequested();
                    if (step != 101) Check(step);
                    return result;
                }
                finally { ReleaseStatement(sql, statement); }
            }
            catch { sessionReaderHealthy = false; throw; }
        }
    }

    public string? Get(string key) => SessionMemoryLibrary.IsActive(this) && SessionMemoryLibrary.IsPublicNoteKey(key)
        ? SessionMemoryLibrary.ReadNoteContent(this, key)
        : Query("SELECT content FROM entries WHERE key=?", key).FirstOrDefault()?.GetValueOrDefault("content");

    public void Snapshot(string path)
    {
        Execute("VACUUM INTO ?", NativePath(path));
        if (NotesLibraryPath is not null) SessionMemoryLibrary.CopySnapshot(this, path);
    }

    internal void SnapshotSession(string path, bool branchHistory = false, bool paused = false)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_db == 0, this);
            Execute("ATTACH DATABASE ? AS branch", NativePath(path));
            var library = LibraryDb.HasEmbeddedLibrary(this);
            try
            {
                Execute("CREATE TABLE branch." + EntrySchema);
                Execute("""
                    INSERT INTO branch.entries SELECT key,content,revision,updated_at FROM main.entries
                    WHERE key<>? AND key NOT GLOB '_context/execution/*' AND key NOT GLOB ? AND key NOT GLOB ?
                    """, ProviderPlans.OpenCodeSessionKey, SessionNotifications.NotificationPrefix + "flow-*",
                    SessionNotifications.NotificationPrefix + QuestionRuntime.RecoveryNoticePrefix + "*");
                if (library) LibraryDb.CopyEmbeddedToAttached(this);
                if (branchHistory)
                {
                    // Historical receipts belong to the fork. Live workers, provider handles,
                    // watches and subscriptions always belong to the originating session.
                    Execute("""
                        INSERT INTO branch.entries
                        SELECT key, CASE
                            WHEN key GLOB ? AND json_extract(content,'$.status')='running'
                                THEN json_set(json_remove(content,'$.deferred'),'$.status','interrupted','$.result',?)
                            WHEN key GLOB ? AND json_extract(content,'$.status')='running'
                                THEN json_set(content,'$.status','interrupted')
                            ELSE content END, revision, updated_at
                        FROM main.entries WHERE key GLOB ? OR key GLOB ? OR key GLOB ? OR (key GLOB ? AND content<>'{}')
                        """, AgentRun.Calls + "*", AgentRun.UncertainOutcome, AgentRun.Prefix + "runs/*", AgentRun.Calls + "*",
                        AgentRun.Prefix + "runs/*", AgentRun.Measurements + "*", AgentRun.Prefix + "children/*");
                    if (paused && Get(InteractiveRun.Pending) is { } pending)
                    {
                        var id = JsonValues.ParseObject(pending).GetString("id");
                        Execute("""
                            INSERT INTO branch.entries SELECT * FROM main.entries WHERE key IN (?,?,?,?)
                            """, InteractiveRun.Pending, InteractiveRun.Pending + "/stage/" + id,
                            InteractiveRun.Pending + "/final/" + id, AgentRun.Batch);
                    }
                }
            }
            finally { Execute("DETACH DATABASE branch"); }
            if (library) LibraryDb.MarkEmbeddedSnapshot(path);
            else if (NotesLibraryPath is not null) SessionMemoryLibrary.CopySnapshot(this, path);
        }
    }

    private static string NativePath(string path)
    {
        if (!OperatingSystem.IsWindows() || path == ":memory:") return path;
        var full = System.IO.Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    public JsonObject Write(string key, string content, int? revision = null, bool internalWrite = false) =>
        SessionMemoryLibrary.IsActive(this) && SessionMemoryLibrary.IsPublicNoteKey(key)
            ? SessionMemoryLibrary.WriteNote(this, key, content, revision)
            : WriteEntry(key, content, revision, internalWrite, notifyHistory: true);

    internal void WriteHistory(string key, string content, bool notifyInbox) =>
        WriteEntry(key, content, null, internalWrite: true, notifyHistory: notifyInbox);

    private JsonObject WriteEntry(string key, string content, int? revision, bool internalWrite, bool notifyHistory)
    {
        ValidateKey(key, internalWrite);
        lock (_gate)
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                var old = Query("SELECT revision FROM entries WHERE key=?", key).FirstOrDefault();
                var current = old is null ? 0 : int.Parse(old["revision"]);
                if (!internalWrite && ((current > 0 && revision != current) || (revision.HasValue && revision != current)))
                {
                    throw new InvalidOperationException($"revision conflict: {key}, current={current}");
                }

                Upsert(key, content, current);
                var memoryRevision = !key.StartsWith('_') ? WorkspaceIds.New() : null;
                if (memoryRevision is not null) AgentHookJournal.QueueSessionLibraryChanges(this, SessionLibraryView.Memory, memoryRevision);
                var historyRevision = key.StartsWith(HistoryMessages, StringComparison.Ordinal) ? WorkspaceIds.New() : null;
                if (historyRevision is not null && notifyHistory)
                    AgentHookJournal.QueueSessionLibraryChanges(this, SessionLibraryView.History, historyRevision);
                Execute("COMMIT");
                if (!key.StartsWith('_') || key.StartsWith(AgentContainer.JobPrefix, StringComparison.Ordinal))
                    LibraryChanges.Publish(AgentSessionLibrary.Observation(Path, false), memoryRevision);
                else if (historyRevision is not null)
                    LibraryChanges.Publish(AgentSessionLibrary.Observation(Path, true), historyRevision);
                return new()
                {
                    ["key"] = key,
                    ["revision"] = current + 1,
                    ["total_chars"] = content.Length
                };
            }
            catch { Execute("ROLLBACK"); throw; }
        }
    }

    internal void WriteInternal(params (string Key, string? Content)[] entries)
    {
        lock (_gate)
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                foreach (var (key, content) in entries)
                {
                    ValidateKey(key, true);
                    if (content is null)
                    {
                        Execute("DELETE FROM entries WHERE key=?", key);
                        continue;
                    }
                    if (!_fts || !ShouldIndex(key))
                        UpsertUnindexed(key, content);
                    else
                    {
                        var old = Query("SELECT revision FROM entries WHERE key=?", key).FirstOrDefault();
                        Upsert(key, content, old is null ? 0 : int.Parse(old["revision"]));
                    }
                }
                var memoryRevision = entries.Any(entry => !entry.Key.StartsWith('_')) ? WorkspaceIds.New() : null;
                if (memoryRevision is not null) AgentHookJournal.QueueSessionLibraryChanges(this, SessionLibraryView.Memory, memoryRevision);
                var historyRevision = entries.Any(entry => entry.Key.StartsWith(HistoryMessages, StringComparison.Ordinal)) ? WorkspaceIds.New() : null;
                if (historyRevision is not null) AgentHookJournal.QueueSessionLibraryChanges(this, SessionLibraryView.History, historyRevision);
                Execute("COMMIT");
                if (entries.Any(entry => !entry.Key.StartsWith('_') || entry.Key.StartsWith(AgentContainer.JobPrefix, StringComparison.Ordinal)))
                    LibraryChanges.Publish(AgentSessionLibrary.Observation(Path, false), memoryRevision);
                if (historyRevision is not null) LibraryChanges.Publish(AgentSessionLibrary.Observation(Path, true), historyRevision);
            }
            catch { Execute("ROLLBACK"); throw; }
        }
    }

    internal void UpdateInternal(string key, Func<string?, string?> update)
    {
        ValidateKey(key, true);
        lock (_gate)
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                var old = Query("SELECT content, revision FROM entries WHERE key=?", key).FirstOrDefault();
                var updated = update(old?["content"]);
                if (updated is not null) Upsert(key, updated, old is null ? 0 : int.Parse(old["revision"]));
                Execute("COMMIT");
                if (updated is not null && key.StartsWith(AgentContainer.JobPrefix, StringComparison.Ordinal))
                    LibraryChanges.Publish(AgentSessionLibrary.Observation(Path, false));
            }
            catch { Execute("ROLLBACK"); throw; }
        }
    }

    internal void Atomic(Action update)
    {
        lock (_gate)
        {
            Execute("BEGIN IMMEDIATE");
            try { update(); Execute("COMMIT"); }
            catch { Execute("ROLLBACK"); throw; }
        }
    }

    private void Upsert(string key, string content, int current)
    {
        Execute("INSERT INTO entries VALUES(?,?,?,?) ON CONFLICT(key) DO UPDATE SET content=excluded.content,revision=excluded.revision,updated_at=excluded.updated_at", key, content, current + 1, DateTimeOffset.UtcNow.ToString("O"));
        if (!_fts || !ShouldIndex(key)) return;
        if (current != 0) Execute("DELETE FROM entry_search WHERE key=?", key);
        Execute("INSERT INTO entry_search(key,content) VALUES(?,?)", key, content);
    }

    // Internal, unindexed entries do not expose a CAS revision or require an
    // FTS update. Increment their revision in the existing durable transaction.
    // Retain the previous Int32 revision domain, including its wraparound, and
    // reject corrupt revisions instead of allowing SQLite's numeric coercion.
    private const string UpsertUnindexedSql = """
        INSERT INTO entries(key,content,revision,updated_at) VALUES(?,?,1,?)
        ON CONFLICT(key) DO UPDATE SET content=excluded.content,
            revision=CASE WHEN entries.revision=2147483647 THEN -2147483648 ELSE entries.revision+1 END,
            updated_at=excluded.updated_at
        WHERE typeof(entries.revision)='integer' AND entries.revision BETWEEN -2147483648 AND 2147483647
        """;

    private void UpsertUnindexed(string key, string content)
    {
        Execute(UpsertUnindexedSql, key, content, DateTimeOffset.UtcNow.ToString("O"));
        if (Changes(_db) == 1) return;
        // Only the failure path reads the value to preserve the existing
        // conversion error for malformed or out-of-range revision data.
        if (Query("SELECT revision FROM entries WHERE key=?", key).FirstOrDefault() is { } old)
            _ = int.Parse(old["revision"]);
        throw new InvalidDataException("Invalid memory entry revision.");
    }

    private static bool ShouldIndex(string key) => key.StartsWith(HistoryMessages, StringComparison.Ordinal) ||
        !(key.StartsWith("_context/", StringComparison.Ordinal) || key.StartsWith("_archive/", StringComparison.Ordinal) ||
          key.StartsWith("_history/", StringComparison.Ordinal));

    internal bool CanSearchIndex(string prefix, bool notesOnly) =>
        _fts && (notesOnly || prefix.StartsWith(HistoryMessages, StringComparison.Ordinal) || prefix.Length > 0 && prefix[0] != '_');

    internal JsonObject DeleteEntry(string key, int? expectedRevision)
    {
        if (SessionMemoryLibrary.IsActive(this) && SessionMemoryLibrary.IsPublicNoteKey(key))
            return SessionMemoryLibrary.DeleteNote(this, key, expectedRevision);
        lock (_gate) return DeleteLocked(key, expectedRevision);
    }

    private JsonObject DeleteLocked(string key, int? expectedRevision)
    {
        ValidateKey(key, false);
        Execute("BEGIN IMMEDIATE");
        try
        {
            var row = Query("SELECT revision FROM entries WHERE key=?", key).FirstOrDefault();
            if (row is null || expectedRevision is null || int.Parse(row["revision"]) != expectedRevision)
            {
                throw new InvalidOperationException("revision conflict");
            }
            Execute("DELETE FROM entries WHERE key=?", key);
            if (_fts)
            {
                Execute("DELETE FROM entry_search WHERE key=?", key);
            }

            var memoryRevision = !key.StartsWith('_') ? WorkspaceIds.New() : null;
            if (memoryRevision is not null) AgentHookJournal.QueueSessionLibraryChanges(this, SessionLibraryView.Memory, memoryRevision);
            Execute("COMMIT");
            if (memoryRevision is not null) LibraryChanges.Publish(AgentSessionLibrary.Observation(Path, false), memoryRevision);
        }
        catch { Execute("ROLLBACK"); throw; }
        return new()
        {
            ["deleted"] = true,
            ["key"] = key
        };
    }

    private static void ValidateKey(string key, bool internalWrite)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 500 || key.Contains('\0'))
        {
            throw new InvalidOperationException("invalid key");
        }

        if (!internalWrite && (key.StartsWith("_context/", StringComparison.Ordinal) || key.StartsWith("_archive/", StringComparison.Ordinal) || key.StartsWith("_history/", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("framework archive is read-only");
        }
    }
    private nint Prepare(string sql, object?[] args)
    {
        ObjectDisposedException.ThrowIf(_db == 0, this);
        if (prepared is null || !prepared.Remove(sql, out var statement))
            Check(PrepareStatement(_db, sql, -1, out statement, 0));
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                Check(args[i] switch
                {
                    float[] data => BindVector(statement, i + 1, data),
                    ReadOnlyMemory<byte> data => BindBytes(statement, i + 1, data),
                    int value => BindInt64(statement, i + 1, value),
                    long value => BindInt64(statement, i + 1, value),
                    null => BindNull(statement, i + 1),
                    string text => BindTextValue(statement, i + 1, text),
                    _ => BindTextValue(statement, i + 1, args[i]!.ToString()!)
                });
            }

            return statement;
        }
        catch { FinalizeStatement(statement); throw; }
    }

    private static int BindTextValue(nint statement, int index, string value) =>
        BindText(statement, index, value, Encoding.UTF8.GetByteCount(value), -1);

    // Only fixed, frequently executed SQL is retained on the owning connection.
    // Checkout removes the statement from the cache, so even a reentrant host
    // operation never steps the same statement concurrently.
    private static bool CacheStatement(string sql) => sql is
        "BEGIN" or "BEGIN IMMEDIATE" or "COMMIT" or "ROLLBACK" or
        "SELECT 1 FROM entries LIMIT 1" or
        "SELECT content FROM entries WHERE key=?" or
        "SELECT revision FROM entries WHERE key=?" or
        "SELECT content,revision FROM entries WHERE key=?" or
        "SELECT content, revision FROM entries WHERE key=?" or
        "DELETE FROM entries WHERE key=?" or
        "DELETE FROM entry_search WHERE key=?" or
        "INSERT INTO entry_search(key,content) VALUES(?,?)" or
        "INSERT INTO entries VALUES(?,?,?,?) ON CONFLICT(key) DO UPDATE SET content=excluded.content,revision=excluded.revision,updated_at=excluded.updated_at" or
        UpsertUnindexedSql;

    private void ReleaseStatement(string sql, nint statement)
    {
        if (_db == 0 || !CacheStatement(sql) || ResetStatement(statement) != 0 ||
            ClearBindings(statement) != 0 || !(prepared ??= new(StringComparer.Ordinal)).TryAdd(sql, statement))
            FinalizeStatement(statement);
    }

    private void FinalizeCachedStatements()
    {
        if (prepared is null) return;
        foreach (var statement in prepared.Values) FinalizeStatement(statement);
        prepared.Clear();
    }

    private static bool ChangesSchema(string sql)
    {
        var command = sql.AsSpan().TrimStart();
        return command.StartsWith("CREATE ", StringComparison.OrdinalIgnoreCase) ||
            command.StartsWith("ALTER ", StringComparison.OrdinalIgnoreCase) ||
            command.StartsWith("DROP ", StringComparison.OrdinalIgnoreCase) ||
            command.StartsWith("ATTACH ", StringComparison.OrdinalIgnoreCase) ||
            command.StartsWith("DETACH ", StringComparison.OrdinalIgnoreCase) ||
            command.StartsWith("VACUUM", StringComparison.OrdinalIgnoreCase) ||
            command.StartsWith("PRAGMA ", StringComparison.OrdinalIgnoreCase);
    }
    private void Check(int result)
    {
        if (result != 0)
        {
            throw new InvalidOperationException(Marshal.PtrToStringUTF8(ErrorMessage(_db)) ?? $"SQLite {result}");
        }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_db != 0)
            {
                DisposeSessionReaders();
                FinalizeCachedStatements();
                Close(_db);
                _db = 0;
            }
            if (NotesLibraryPath is { } notes)
            {
                NotesLibraryPath = null;
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    try { File.Delete(notes + suffix); } catch { }
                }
            }
        }
    }

    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_open_v2", StringMarshalling = StringMarshalling.Utf8)] private static partial int Open(string path, out nint db, int flags, string? vfs);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_close_v2")] private static partial int Close(nint db);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_busy_timeout")] private static partial int BusyTimeout(nint db, int ms);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_prepare_v2", StringMarshalling = StringMarshalling.Utf8)] private static partial int PrepareStatement(nint db, string sql, int length, out nint statement, nint tail);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_interrupt")] private static partial void Interrupt(nint db);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_step")] private static partial int Step(nint statement);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_finalize")] private static partial int FinalizeStatement(nint statement);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_reset")] private static partial int ResetStatement(nint statement);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_clear_bindings")] private static partial int ClearBindings(nint statement);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_changes")] private static partial int Changes(nint db);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_bind_text", StringMarshalling = StringMarshalling.Utf8)] private static partial int BindText(nint statement, int index, string text, int length, nint destructor);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_bind_int64")] private static partial int BindInt64(nint statement, int index, long value);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_bind_null")] private static partial int BindNull(nint statement, int index);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_column_count")] private static partial int ColumnCount(nint statement);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_column_text")] private static partial nint ColumnText(nint statement, int index);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_column_bytes")] private static partial int ColumnBytes(nint statement, int index);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_column_name")] private static partial nint ColumnName(nint statement, int index);
    [LibraryImport("e_sqlite3", EntryPoint = "sqlite3_errmsg")] private static partial nint ErrorMessage(nint db);
}
