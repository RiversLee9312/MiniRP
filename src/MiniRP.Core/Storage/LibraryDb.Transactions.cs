using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    private abstract record Transaction
    {
        internal long? StartChanges { get; init; }
        internal sealed record Data(HashSet<string> Stores, bool Writable) : Transaction;
        internal sealed record Schema(int Version, JsonObject? Original = null) : Transaction;
        internal bool CanWrite => this is not Data { Writable: false };
    }

    private Transaction? transaction;
    internal bool IsWriting => transaction?.CanWrite == true;
    internal bool HasPendingChanges => transaction?.StartChanges is { } start && ChangeCount() != start;
    internal int Version => int.Parse(db.Query("PRAGMA user_version").Single()["user_version"]);
    internal sealed class Scope(string mode)
    {
        private enum Phase { Opening, Active, Ended }
        private Phase phase;

        internal string Id { get; } = WorkspaceIds.New();
        internal string Mode { get; } = mode;
        internal LibraryAccessContext? AccessContext { get; init; }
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
    internal string? InvocationMode => Invocation?.Mode == "upgrade" ? "readwrite" : Invocation?.Mode;
    internal bool InvocationUpgrading => Invocation?.Mode == "upgrade";

    internal JsonObject DescribeInvocation(string mode, LibraryAccessBinding? binding = null)
    {
        if (mode.Length != 0)
        {
            if (mode is not ("readonly" or "readwrite" or "upgrade"))
                throw new ArgumentException("Expected a Library read, edit or upgrade scope.");
            Invocation = new(mode) { AccessContext = LibraryAccessContext.Capture(binding) };
            CheckInvocationAccess(mode);
        }
        var schema = Schema();
        if (InvocationScope is { } scope) schema["scopeId"] = scope;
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
            ["url"] = url, ["scopeId"] = invocation.Id, ["mode"] = InvocationMode,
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

    internal void OnCommitting(Action<LibraryDb, string> hook)
    {
        if (transaction is not null || !writable || session is not null)
            throw new InvalidOperationException("Commit hooks require a writable persistent Library before a transaction.");
        committingHook = hook;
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
            if (policy is not null) throw new UnauthorizedAccessException("The managed Library schema is declared by the host.");
            if (schema.Version <= Version) throw new ArgumentException("The new version must be greater.");
        }
        else if (pending is Transaction.Data data)
        {
            if (policy is not null)
            {
                if (!allowEmpty && data.Stores.Count == 0) throw new ArgumentException("Unknown object store.");
                foreach (var store in data.Stores)
                {
                    _ = RequirePolicyAccess(store, write: false);
                    if (!HasStore(store)) throw new UnauthorizedAccessException("This managed Library store is unavailable.");
                }
            }
            else if (!allowEmpty && data.Stores.Count == 0 || data.Stores.Any(n => !HasStore(n)))
                throw new ArgumentException("Unknown object store.");
        }
        db.Execute(pending.CanWrite ? "BEGIN IMMEDIATE" : "BEGIN");
        transaction = pending with { StartChanges = pending.CanWrite ? ChangeCount() : null };
        discardedChanges = 0;
        try { session?.Begin(pending.CanWrite, pending is Transaction.Schema, ct); }
        catch { Abort(); throw; }
    }

    internal void Upgrade(int version)
    {
        if (policy is not null) throw new UnauthorizedAccessException("The managed Library schema is declared by the host.");
        if (transaction is not { CanWrite: true } active || session is not null)
            throw new UnauthorizedAccessException("Schema changes require a writable file-backed Library transaction.");
        if (version <= (active is Transaction.Schema schema ? schema.Version : Version))
            throw new ArgumentException("The new schema version must be greater.");
        transaction = new Transaction.Schema(version) { StartChanges = active.StartChanges };
    }

    internal void StartInvocation()
    {
        if (Invocation is not { } invocation) return;
        CheckInvocationAccess(invocation.Mode);
        if (InvocationUpgrading)
        {
            if (policy is not null || session is not null || transaction is not { CanWrite: true } active)
                throw new UnauthorizedAccessException("This scope does not own the schema.");
            var version = Version;
            if (version == 0) throw new InvalidOperationException("Use Library.init on a new Library.");
            transaction = new Transaction.Schema(version, StoredSchemaDefinition()) { StartChanges = active.StartChanges };
        }
        invocation.Start();
    }

    private void CheckInvocationAccess(string mode)
    {
        if (mode == "upgrade") RequireDeclaredLibraryAction("upgrade");
        else RequireDeclaredLibraryAction("read");
        if (mode == "readwrite") RequireDeclaredLibraryAction("modify");
    }

    internal void Commit(CancellationToken ct = default)
    {
        if (transaction is not { } active) throw new InvalidOperationException("No active transaction.");
        ct.ThrowIfCancellationRequested();
        if (session is not null)
        {
            // Only the changed public notes go back to the owner. The sort and
            // search indexes are private to this transaction.
            try { session.Commit(); }
            finally { Abort(); }
            return;
        }
        if (active is Transaction.Schema schema)
        {
            if (schema.Original is null || HasPendingChanges) ValidateTables(ct);
            var version = schema.Original is { } original && !JsonNode.DeepEquals(original, StoredSchemaDefinition())
                ? checked(schema.Version + 1) : schema.Version;
            ct.ThrowIfCancellationRequested();
            db.Execute($"PRAGMA user_version={version}");
        }
        var revision = RecordObservation(active);
        if (revision is not null) committingHook?.Invoke(this, revision);
        db.Execute("COMMIT");
        transaction = null;
        discardedChanges = 0;
        if (revision is not null) observedCommit?.Invoke(revision);
    }

    internal void Abort()
    {
        if (transaction is null) return;
        try { db.Execute("ROLLBACK"); }
        finally { transaction = null; discardedChanges = 0; session?.Dispose(); }
    }

    private bool HasStore(string store) => db.Query("SELECT 1 FROM stores WHERE name=?", store).Count != 0;
    private void Require(string store, bool write = false, bool schema = false)
    {
        if (transaction is not { } active || write && !active.CanWrite ||
            !trusted && active is Transaction.Data data && (schema || !data.Stores.Contains(store)))
            throw new UnauthorizedAccessException("Operation outside transaction scope.");
        if (store.Length is 0 or > 200 || store.Contains('\0')) throw new ArgumentException("Invalid store name.");
        if (!trusted && policy is not null)
        {
            if (schema) throw new UnauthorizedAccessException("The managed Library schema is declared by the host.");
            _ = RequirePolicyAccess(store, write);
        }
    }
}
