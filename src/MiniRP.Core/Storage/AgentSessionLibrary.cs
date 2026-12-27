using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The history URL remains a read-only projection over the transcript that the
// session runtime already stores in MemoryDb. The writable memory URL is a
// standard managed LibraryDb resource backed by the session SQLite file.
internal sealed class AgentSessionLibrary(MemoryDb owner, bool history, bool readOnly) : IDisposable
{
    internal const string MemoryUrl = "minirp://assets/minirp.session/memory";
    internal const string HistoryUrl = "minirp://assets/minirp.session/history";
    private const string Messages = "_history/messages/";
    private readonly HashSet<string> ordered = new(StringComparer.Ordinal);
    private readonly HashSet<string> indexed = new(StringComparer.Ordinal);
    private MemoryDb.SessionReaderLease? reader;
    private MemoryDb Source => reader?.Reader ?? owner;

    internal static string? Observation(string path, bool history) =>
        path == ":memory:" ? null : path + (history ? ".history-library" : ".memory-library");

    internal static AgentLibraryBridge.Resource Open(MemoryDb db, bool history, bool readOnly = false)
    {
        if (!history)
        {
            var writable = db.Writable && !readOnly;
            var role = writable ? SessionMemoryLibrary.AgentRole : SessionMemoryLibrary.ReaderRole;
            return new([], DirectWrite: writable,
                Connect: () => SessionMemoryLibrary.OpenConfigured(db, !writable),
                Policy: SessionMemoryLibrary.Policy, Role: role,
                LockPath: db.Path == ":memory:" ? null : db.Path,
                ObservationPath: Observation(db.Path, false), PublishesChanges: true);
        }
        return new([], DirectWrite: false,
            Validate: ValidateReadOnlyView,
            Connect: () => LibraryDb.Session(new(db, history: true, readOnly || !db.Writable), true),
            LockPath: db.Path == ":memory:" ? null : db.Path,
            ObservationPath: Observation(db.Path, true), PublishesChanges: true);
    }

    internal void Begin(bool writing, bool upgrading, CancellationToken ct = default)
    {
        _ = readOnly;
        if (!history || upgrading || writing) throw new UnauthorizedAccessException("Read-only session view.");
        ct.ThrowIfCancellationRequested();
        if (owner.Path == ":memory:") return;
        if (reader is not null) throw new InvalidOperationException("A session snapshot is already active.");
        reader = owner.BeginSessionReader(ct);
    }

    internal void Commit()
    {
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref reader, null) is { } current) owner.ReturnSessionReader(current);
        ordered.Clear();
        indexed.Clear();
    }

    internal JsonNode? Read(string store, JsonNode key)
    {
        if (key is not JsonValue scalar || !scalar.TryGetValue<string>(out var id) || id.Contains('\0')) return null;
        if (history && store == "messages" && Source.Get(Messages + id) is { } message)
            return new JsonObject { ["content"] = message, ["role"] = id[(id.LastIndexOf('/') + 1)..] };
        if (history && store == HistoryAttachments.Store) return HistoryAttachments.Read(Source, id);
        return null;
    }

    internal void Track(string store, JsonNode? key, JsonNode? value, bool add, bool deleting) =>
        throw new UnauthorizedAccessException("Read-only session view.");

    internal void PrepareScan(string store, bool search, Action<string> addKey, Action<string, JsonNode?> addText, CancellationToken ct)
    {
        var prefix = history ? store switch
        {
            "messages" => Messages,
            HistoryAttachments.Store => HistoryAttachments.Records,
            _ => throw new UnauthorizedAccessException()
        } : throw new UnauthorizedAccessException();
        var keys = ordered.Add(store);
        var text = search && indexed.Add(store);
        if (!keys && !text) return;
        var after = "";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var rows = Source.Query(ct,
                "SELECT key FROM entries WHERE key>? AND key GLOB ? ORDER BY key LIMIT 256",
                after, prefix + "*");
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                after = row["key"];
                var key = after[prefix.Length..];
                if (keys) addKey(key);
                if (text) addText(key, Read(store, key));
            }
            if (rows.Count < 256) break;
        }
    }

    private static void ValidateReadOnlyView(string method, JsonObject args)
    {
        if (method == "begin" && args.GetString("mode") == "versionchange" ||
            method is "createStore" or "deleteStore" or "createIndex" or "deleteIndex" or "clear")
            throw new UnauthorizedAccessException("The session view schema is read-only.");
    }
}
