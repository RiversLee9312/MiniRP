using System.Text.Json.Nodes;

namespace MiniRP.Core;

partial class LibraryDb
{
    private const string EmbeddedStores = "CREATE TABLE stores(name TEXT PRIMARY KEY, options TEXT NOT NULL, next_key INTEGER NOT NULL DEFAULT 1)";
    private const string EmbeddedRecords = "CREATE TABLE records(id INTEGER PRIMARY KEY, store TEXT NOT NULL, key TEXT NOT NULL, original TEXT NOT NULL, value TEXT NOT NULL, UNIQUE(store,key))";
    private const string EmbeddedIndexes = "CREATE TABLE indexes(store TEXT NOT NULL,name TEXT NOT NULL,options TEXT NOT NULL,PRIMARY KEY(store,name))";
    private const string EmbeddedObservation = "CREATE TABLE library_observation(id INTEGER PRIMARY KEY CHECK(id=1), epoch TEXT NOT NULL, events TEXT NOT NULL)";

    internal static bool HasEmbeddedLibrary(MemoryDb connection) =>
        connection.Query("SELECT 1 FROM sqlite_schema WHERE type='table' AND name='stores'").Count != 0;

    internal static bool HasEmbeddedStore(MemoryDb connection, string store) =>
        HasEmbeddedLibrary(connection) &&
        connection.Query("SELECT 1 FROM stores WHERE name=?", store).Count != 0;

    // Session runtime databases keep their entries table and gain the fixed
    // Library tables in one transaction. Legacy public notes are imported once;
    // the original rows stay in entries as the rollback copy.
    internal static bool InitializeEmbedded(MemoryDb connection, string notesStore,
        IEnumerable<(string Key, JsonObject Value)> notes, string jobsStore,
        IEnumerable<(string Key, JsonObject Value)> jobs)
    {
        if (HasEmbeddedLibrary(connection)) return false;
        if (connection.Query("SELECT 1 FROM sqlite_schema WHERE name IN ('records','indexes','terms','fulltext','library_observation') LIMIT 1").Count != 0)
            throw new InvalidDataException("The session notes Library is damaged.");
        connection.Execute("BEGIN IMMEDIATE");
        try
        {
            if (HasEmbeddedLibrary(connection))
            {
                connection.Execute("ROLLBACK");
                return false;
            }
            connection.Execute(EmbeddedStores);
            connection.Execute(EmbeddedRecords);
            connection.Execute(EmbeddedIndexes);
            connection.Execute(TermsSchema);
            connection.Execute(TermsByRecord);
            connection.Execute("CREATE VIRTUAL TABLE fulltext USING fts5(body,tokenize='trigram')");
            connection.Execute(EmbeddedObservation);
            connection.Execute("PRAGMA application_id=" + Format);
            connection.Execute("INSERT INTO stores(name,options) VALUES(?,?)", notesStore, "{}");
            connection.Execute("INSERT INTO stores(name,options) VALUES(?,?)", jobsStore, "{}");
            connection.Execute("INSERT INTO library_observation VALUES(1,?,?)", WorkspaceIds.New(), "[]");
            var wrapper = new LibraryDb(connection, true, embedded: true)
            {
                transaction = new Transaction.Data(new HashSet<string>(StringComparer.Ordinal) { notesStore, jobsStore }, true)
            };
            try
            {
                foreach (var (key, value) in notes)
                    wrapper.Put(notesStore, JsonValue.Create(key), value, add: true);
                foreach (var (key, value) in jobs)
                    wrapper.Put(jobsStore, JsonValue.Create(key), value, add: true);
                wrapper.transaction = null;
                var noteCount = long.Parse(connection.Query("SELECT count(*) AS count FROM records WHERE store=?", notesStore).Single()["count"]);
                if (noteCount != notes.Count()) throw new InvalidDataException("Session notes migration verification failed.");
                connection.Execute("COMMIT");
                return true;
            }
            catch
            {
                wrapper.transaction = null;
                throw;
            }
        }
        catch
        {
            try { connection.Execute("ROLLBACK"); } catch { }
            throw;
        }
    }

    internal static void CopyEmbeddedToAttached(MemoryDb connection)
    {
        if (HasEmbeddedLibrary(connection) == false) return;
        if (connection.Query("SELECT name FROM sqlite_schema WHERE name IN ('records','indexes','terms','fulltext','library_observation')").Count != 5)
            throw new InvalidDataException("The session notes Library is damaged.");
        connection.Execute(EmbeddedStores.Replace("CREATE TABLE ", "CREATE TABLE branch.", StringComparison.Ordinal));
        connection.Execute(EmbeddedRecords.Replace("CREATE TABLE ", "CREATE TABLE branch.", StringComparison.Ordinal));
        connection.Execute(EmbeddedIndexes.Replace("CREATE TABLE ", "CREATE TABLE branch.", StringComparison.Ordinal));
        connection.Execute("CREATE TABLE branch.terms(store TEXT NOT NULL,name TEXT NOT NULL,term TEXT NOT NULL,key TEXT NOT NULL,original TEXT NOT NULL,PRIMARY KEY(store,name,term,key))");
        connection.Execute("CREATE INDEX branch.terms_record ON terms(store,key)");
        connection.Execute("CREATE VIRTUAL TABLE branch.fulltext USING fts5(body,tokenize='trigram')");
        connection.Execute(EmbeddedObservation.Replace("CREATE TABLE ", "CREATE TABLE branch.", StringComparison.Ordinal));
        connection.Execute("INSERT INTO branch.stores SELECT * FROM main.stores");
        connection.Execute("INSERT INTO branch.records SELECT * FROM main.records");
        connection.Execute("INSERT INTO branch.indexes SELECT * FROM main.indexes");
        connection.Execute("INSERT INTO branch.terms SELECT * FROM main.terms");
        connection.Execute("INSERT INTO branch.fulltext(rowid,body) SELECT rowid,body FROM main.fulltext");
        connection.Execute("INSERT INTO branch.library_observation VALUES(1,?,?)", WorkspaceIds.New(), "[]");
    }

    internal static void MarkEmbeddedSnapshot(string path)
    {
        using var connection = MemoryDb.OpenScratch(path);
        connection.Execute("PRAGMA application_id=" + Format);
        connection.Execute("PRAGMA user_version=1");
    }
}
