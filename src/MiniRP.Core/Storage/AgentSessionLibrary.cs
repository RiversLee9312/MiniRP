using System.Text.Json.Nodes;

namespace MiniRP.Core;

// A session exposes a fixed schema. A point read touches one visible entry;
// ordered scans cache keys only, and build a text index only for a text query.
internal sealed class AgentSessionLibrary(MemoryDb owner, bool history, bool readOnly) : IDisposable
{
    internal const string MemoryUrl = "minirp://assets/minirp.session/memory";
    internal const string HistoryUrl = "minirp://assets/minirp.session/history";
    private const string Messages = "_history/messages/";
    private readonly Dictionary<string, NoteChange> changes = new(StringComparer.Ordinal);
    private readonly HashSet<string> ordered = new(StringComparer.Ordinal);
    private readonly HashSet<string> indexed = new(StringComparer.Ordinal);
    private MemoryDb.SessionReaderLease? reader;
    private MemoryDb Source => reader?.Reader ?? owner;
    internal sealed record NoteChange(string? Original, int Revision, string? Content);
    internal static string? Observation(string path, bool history) =>
        path == ":memory:" ? null : path + (history ? ".history-library" : ".memory-library");

    internal static AgentLibraryBridge.Resource Open(MemoryDb db, bool history, bool readOnly = false) =>
        new([], DirectWrite: !history && !readOnly, Validate: Validate,
            Connect: () => LibraryDb.Session(new(db, history, readOnly), history),
            LockPath: db.Path == ":memory:" ? null : db.Path, ObservationPath: Observation(db.Path, history), PublishesChanges: true);

    internal void Begin(bool writing, bool upgrading, CancellationToken ct = default)
    {
        if (upgrading || writing && (history || readOnly)) throw new UnauthorizedAccessException("Read-only session view.");
        ct.ThrowIfCancellationRequested();
        if (owner.Path == ":memory:") return;
        // A separate WAL reader pins the transaction's snapshot without holding
        // a writer lock while the guest runs. Never hand its connection to guest SQL.
        if (reader is not null) throw new InvalidOperationException("A session snapshot is already active.");
        reader = owner.BeginSessionReader(ct);
    }

    internal void Commit()
    {
        if (changes.Count != 0) owner.ApplyAgentNotes(changes);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref reader, null) is { } current) owner.ReturnSessionReader(current);
        changes.Clear();
        ordered.Clear();
        indexed.Clear();
    }

    internal JsonNode? Read(string store, JsonNode key)
    {
        if (key is not JsonValue scalar || !scalar.TryGetValue<string>(out var id) || id.Contains('\0')) return null;
        if (!history && store == "notes" && !id.StartsWith('_'))
        {
            var text = changes.TryGetValue(id, out var change) ? change.Content : Source.Get(id);
            return text is null ? null : new JsonObject { ["content"] = text };
        }
        if (history && store == "messages" && Source.Get(Messages + id) is { } message)
            return new JsonObject { ["content"] = message, ["role"] = id[(id.LastIndexOf('/') + 1)..] };
        if (!history && store == "jobs" && id.StartsWith(AgentContainer.JobPrefix, StringComparison.Ordinal) &&
            Source.Get(id) is { } job)
            return AgentContainer.ReadShellRecord(job);
        return null;
    }

    internal void Track(string store, JsonNode? key, JsonNode? value, bool add, bool deleting)
    {
        if (readOnly || history || store != "notes" || key is not JsonValue scalar ||
            !scalar.TryGetValue<string>(out var id) || string.IsNullOrWhiteSpace(id) ||
            id.StartsWith('_') || id.Length > 500 || id.Contains('\0'))
            throw new UnauthorizedAccessException("Choose a public memory key.");
        string? text = null;
        if (!deleting && (value is not JsonObject record || record["content"] is not JsonValue content || !content.TryGetValue(out text)))
            throw new ArgumentException("Memory records require a string content field.");
        if (!changes.TryGetValue(id, out var previous))
        {
            var row = Source.Query("SELECT content,revision FROM entries WHERE key=?", id).SingleOrDefault();
            previous = row is null ? new(null, 0, null) : new(row["content"], int.Parse(row["revision"]), row["content"]);
        }
        if (add && previous.Content is not null) throw new InvalidOperationException("The note already exists.");
        changes[id] = previous with { Content = text };
    }

    internal void PrepareScan(string store, bool search, Action<string> addKey, Action<string, JsonNode?> addText, CancellationToken ct)
    {
        var keys = ordered.Add(store);
        var text = search && indexed.Add(store);
        if (!keys && !text) return;
        var prefix = store switch
        {
            "messages" when history => Messages,
            "jobs" when !history => AgentContainer.JobPrefix,
            "notes" when !history => "",
            _ => throw new UnauthorizedAccessException()
        };
        var after = "";
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var rows = Source.Query(ct, prefix.Length == 0
                ? "SELECT key FROM entries WHERE key>? AND substr(key,1,1)<>'_' ORDER BY key LIMIT 256"
                : "SELECT key FROM entries WHERE key>? AND key GLOB ? ORDER BY key LIMIT 256",
                prefix.Length == 0 ? [after] : [after, prefix + "*"]);
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                after = row["key"];
                var key = history ? after[Messages.Length..] : after;
                if (store == "notes" && changes.ContainsKey(key)) continue;
                var value = text || store == "jobs" ? Read(store, key) : null;
                if (store == "jobs" && value is null) continue;
                if (keys) addKey(key);
                if (text) addText(key, value);
            }
            if (rows.Count < 256) break;
        }
    }

    private static void Validate(string method, JsonObject args)
    {
        if (method == "begin" && args.GetString("mode") == "versionchange" ||
            method is "createStore" or "deleteStore" or "createIndex" or "deleteIndex" or "clear")
            throw new UnauthorizedAccessException("The memory schema is managed by the host.");
    }
}
