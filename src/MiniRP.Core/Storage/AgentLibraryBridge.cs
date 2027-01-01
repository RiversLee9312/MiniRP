using System.Text.Json.Nodes;

namespace MiniRP.Core;

// One instance belongs to one exec. Resource owners supply a compare-and-swap
// writer so transactions cannot overwrite edits committed after their snapshot.
internal sealed class AgentLibraryBridge(Func<string, CancellationToken, Task<AgentLibraryBridge.Resource>> resolve) : IDisposable
{
    internal const string LocatorPrefix = "minirp://assets/minirp.agent/data-";

    internal static bool IsLocator(string url) =>
        url.StartsWith(LocatorPrefix, StringComparison.Ordinal);

    internal sealed record Resource(byte[] Image,
        Action<bool>? Authorize = null, string? ReadOnlyPath = null, bool DirectWrite = false,
        Action<string, JsonObject>? Validate = null,
        Func<string?>? Diagnostic = null,
        Func<LibraryDb>? Connect = null, Revision? File = null, Func<LibraryDb, bool, CancellationToken, Task>? PublishProjection = null,
        Func<CancellationToken, Task<LibraryDb>>? ConnectAsync = null,
        JsonObject? LocatorScope = null, string? LockPath = null,
        string? ObservationPath = null, bool PublishesChanges = false, FlowOrigin? DurableChanges = null,
        RoomLibrarySource? RoomObservation = null, Action<LibraryDb>? ConfigureWritable = null,
        PresetLibraryView? PresetObservation = null, Func<(string Epoch, Action Validate)>? PrepareWatch = null,
        LibraryPolicy? Policy = null, string? Role = null, Action<LibraryAccessContext>? WatchAccess = null,
        LibraryAccessBinding? AccessBinding = null)
    {
        internal LibraryDb Configure(LibraryDb db)
        {
            if (Policy is null) return db;
            if (Role is null) throw new InvalidOperationException("A managed Library requires a host-selected role.");
            if (Validate is not null || PublishProjection is not null)
                throw new InvalidOperationException("A managed Library cannot use custom validation or projection publication.");
            return db.ConfigurePolicy(Policy, Role);
        }

        private LibraryDb Opened(LibraryDb db)
        {
            try { return Configure(db); }
            catch { db.Dispose(); throw; }
        }
        internal string? ScopePath => LockPath ?? ReadOnlyPath ?? File?.Path;
        internal string? WatchPath => ObservationPath ?? (File is not null ? ScopePath : ReadOnlyPath);
        internal LibraryAccessBinding? Binding => AccessBinding ?? (RoomObservation is { } room ? new("room", room.Room) : null);
        internal async Task<JsonObject> Ripgrep(JsonObject request, bool replace, CancellationToken ct)
        {
            using var lease = ScopePath is { } path ? await FileLease.Acquire(path, replace, ct) : null;
            return await SearchRecords(request, replace, ct);
        }

        internal async Task<JsonObject> SearchRecords(JsonObject request, bool replace, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (replace && !DirectWrite) throw new UnauthorizedAccessException("This library is read-only.");
            Authorize?.Invoke(replace);
            var target = replace ? this : this with { DirectWrite = false };
            using var connection = new Connection(await target.OpenAsync(ct), this);
            if (replace && File is not null) await connection.BeginWrite(File, ct);
            // A projected database is private to this call. Materialize even a dry run
            // there so its owner can perform full domain validation without publishing.
            var dryRun = request.GetBoolean("dryRun");
            if (replace && dryRun && PublishProjection is not null)
            {
                request = (JsonObject)request.DeepClone();
                request["dryRun"] = false;
            }
            var result = StorageSession.RipgrepLibrary(connection.Current, request, replace, Authorize, Validate, ct);
            if (replace && File is not null && !dryRun)
                await connection.Publish(File, ct);
            if (replace && PublishProjection is not null) await PublishProjection(connection.Current, dryRun, ct);
            if (replace && !dryRun && !PublishesChanges && result.GetInt32("changes") > 0) LibraryChanges.Publish(WatchPath);
            return result;
        }

        internal async Task<LibraryDb> OpenAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (ConnectAsync is null) return Open();
            Authorize?.Invoke(false);
            var db = await ConnectAsync(ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                Authorize?.Invoke(false);
                return Configure(db);
            }
            catch { db.Dispose(); throw; }
        }

        internal LibraryDb Open()
        {
            Authorize?.Invoke(false);
            if (File is not null) return Opened(File.Read());
            if (Connect is not null) return Opened(Connect());
            if (ReadOnlyPath is not null)
            {
                var db = new LibraryDb(ReadOnlyPath, DirectWrite);
                try
                {
                    if (DirectWrite) ConfigureWritable?.Invoke(db);
                    return Configure(db);
                }
                catch { db.Dispose(); throw; }
            }
            if (Image.Length > MessageAttachments.MaxAssetBytes) throw new InvalidDataException("The library is too large.");
            return Opened(LibraryDb.ReadImage(Image));
        }
    }

    internal static Resource Document(string store, JsonObject original,
        Func<JsonObject, bool, CancellationToken, Task<JsonObject>>? apply,
        Action<bool>? authorize = null, Action<string, JsonObject>? validate = null)
    {
        void Validate(string method, JsonObject args)
        {
            if (method == "begin" && args.GetString("mode") == "versionchange" ||
                method is not ("open" or "close" or "begin" or "abort" or "commit" or "get" or "scan" or "count") &&
                !(apply is not null && method == "put" && args.GetString("store") == store && args.GetString("key") == "root"))
                throw new UnauthorizedAccessException($"Only the {store} root record may be updated.");
            validate?.Invoke(method, args);
        }
        async Task Publish(LibraryDb db, bool dryRun, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            authorize?.Invoke(true);
            db.Begin([store], "readonly");
            var value = db.Get(store, "root") as JsonObject ?? throw new InvalidDataException("Missing library document.");
            db.Commit();
            var refreshed = await apply!(value, dryRun, token);
            if (dryRun) return;
            original = refreshed;
            if (JsonNode.DeepEquals(value, refreshed)) return;
            db.Begin([store], "readwrite");
            db.Put(store, "root", refreshed);
            db.Commit();
        }
        return new([], authorize, DirectWrite: apply is not null, Validate: Validate,
            Connect: () => LibraryDb.Projection(store, apply is not null, db => db.Put(store, "root", original)),
            PublishProjection: apply is null ? null : Publish);
    }

    // File versions are immutable. Reads use the original SQLite file directly.
    // A write works in the next version, which remains unreferenced until commit.
    internal sealed record Revision(string Path, Func<string, string, CancellationToken, Task> Publish)
    {
        internal long Length()
        {
            var file = new FileInfo(Path);
            if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new FileNotFoundException("The library version is unavailable.");
            if (file.Length > MessageAttachments.MaxAssetBytes) throw new IOException("The library is too large.");
            return file.Length;
        }

        internal LibraryDb Read() => Length() == 0 ? new LibraryDb(":memory:", true) : new LibraryDb(Path, false);
    }
    private sealed class Connection(LibraryDb database, Resource resource, FileLease? lease = null) : IDisposable
    {
        internal bool Changed { get; set; }
        internal bool HoldsLease => lease is not null;
        internal bool Conflicts(string path, bool write) => lease?.Conflicts(path, write) == true;
        internal FileLease? ReadPeer(string path) => lease?.ReadPeer(path);
        // A pending revision owns both the staged file and its database.
        // Detaching it transfers cleanup to Publish or Abort, exactly once.
        private sealed record PendingRevision(string Path, LibraryDb Writer);
        private PendingRevision? pending;
        internal LibraryDb Database = database;
        internal LibraryDb Current => pending?.Writer ?? Database;
        internal Resource Resource = resource;

        internal async Task BeginWrite(Revision revision, CancellationToken ct)
        {
            if (Active || pending is not null) throw new InvalidOperationException("A transaction is already active.");
            _ = revision.Length();
            var input = PluginAssetStore.OpenSample(revision.Path, "application/vnd.sqlite3", "source.library");
            var staged = await AssetCodecs.Stage(Path.GetDirectoryName(revision.Path)!, input,
                AgentAssetStorage.FilePrefix, MessageAttachments.MaxAssetBytes, ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                Resource.Authorize?.Invoke(true);
                var created = new LibraryDb(staged, true);
                try
                {
                    var writer = Resource.Configure(created);
                    writer.Invocation = Database.Invocation;
                    pending = new(staged, writer);
                }
                catch { created.Dispose(); throw; }
            }
            catch
            {
                try { File.Delete(staged); } catch { }
                throw;
            }
        }

        internal async Task Publish(Revision revision, CancellationToken ct)
        {
            var staged = pending ?? throw new InvalidOperationException("No pending Library revision.");
            pending = null;
            var next = revision with { Path = staged.Path };
            LibraryDb? replacement = null;
            try
            {
                staged.Writer.Dispose();
                replacement = next.Read();
                Resource.Configure(replacement);
                replacement.Invocation = Database.Invocation;
                ct.ThrowIfCancellationRequested();
                Resource.Authorize?.Invoke(true);
                await revision.Publish(revision.Path, next.Path, ct);
            }
            catch
            {
                replacement?.Dispose();
                try { File.Delete(staged.Path); } catch { }
                throw;
            }

            var previous = Database;
            Resource = Resource with { File = next };
            Database = replacement;
            previous.Dispose();
        }

        internal void Abort()
        {
            var staged = pending;
            pending = null;
            try
            {
                if (staged is null) Database.Abort();
                else staged.Writer.Dispose();
            }
            finally
            {
                Database.Invocation?.End();
                if (staged is not null) File.Delete(staged.Path);
            }
        }

        internal bool Active => Database.Invocation?.IsActive == true;
        internal JsonObject Schema()
        {
            var schema = Current.Schema();
            if (Resource.Diagnostic?.Invoke() is { Length: > 0 } message) schema["diagnostic"] = message;
            return schema;
        }
        public void Dispose()
        {
            try { Abort(); }
            finally
            {
                try { Database.Dispose(); }
                finally { lease?.Dispose(); }
            }
        }
    }
    private readonly Dictionary<(string Url, string Scope), Connection> connections = new();

    internal async ValueTask<FlowSession.Binding> Watch(string url, CancellationToken ct)
    {
        var resource = await resolve(url, ct);
        var path = resource.WatchPath ?? throw new UnauthorizedAccessException("This Library has no observable provider.");
        resource.Authorize?.Invoke(false);
        var context = LibraryAccessContext.Capture(resource.Binding);
        var prepared = resource.PrepareWatch?.Invoke();
        var durable = resource.DurableChanges;
        if (prepared is { } watch && durable?.RoomLibrary is { } source)
            durable = durable with { RoomLibrary = source with { Epoch = watch.Epoch } };
        return LibraryChanges.Watch(url, path, () =>
        {
            resource.Authorize?.Invoke(false);
            CheckDeclaredAccess();
            prepared?.Validate();
        }) with { Durable = durable };

        void CheckDeclaredAccess()
        {
            if (resource.WatchAccess is { } check) check(context);
            else if ((resource.File?.Path ?? resource.ReadOnlyPath) is { } file) LibraryDb.RequireDeclaredWatch(file, context);
        }
    }
    private readonly SemaphoreSlim gate = new(1);

    private async Task<FileLease> AcquireScope(string path, bool writing, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connections.Values.Any(item => item.Conflicts(path, writing)))
            throw new InvalidOperationException("Finish the other scope for this Library first.");
        // Share a read lease already held by this execution. A queued writer cannot
        // hold up a read that this execution needs before it can release its lease.
        if (!writing)
        {
            var peer = connections.Values.Select(item => item.ReadPeer(path)).FirstOrDefault(item => item is not null);
            if (peer is not null) return peer;
        }
        // A holder waiting for a second file could deadlock another holder
        // taking the same two Libraries in reverse order.
        if (connections.Values.Any(item => item.HoldsLease))
            return FileLease.TryAcquire(path, writing) ??
                throw new IOException("Finish the open Library scopes before waiting for a different Library.");
        return await FileLease.Acquire(path, writing, ct);
    }

    internal async Task<JsonObject> Ripgrep(string url, JsonObject request, bool replace, CancellationToken ct)
    {
        var resource = await resolve(url, ct);
        if (resource.ScopePath is not { } path) return await resource.SearchRecords(request, replace, ct);
        FileLease lease;
        await gate.WaitAsync(ct);
        try { lease = await AcquireScope(path, replace, ct); }
        finally { gate.Release(); }
        using (lease)
        {
            resource = await resolve(url, ct);
            if (resource.ScopePath != path) throw new InvalidOperationException("The Library resource changed while waiting for it.");
            return await resource.SearchRecords(request, replace, ct);
        }
    }

    internal static void RequireGuestScope(string method, JsonObject args)
    {
        if (method == "open" ? args.GetString("scope") is not ("readonly" or "readwrite" or "upgrade") :
            !WorkspaceIds.IsValid(args.GetString("scopeId")))
            throw new UnauthorizedAccessException("Use Library.read or Library.modify to obtain a scope for this execution.");
    }

    internal async Task<JsonNode?> Call(string method, JsonObject args, CancellationToken ct)
    {
        if (method is "read" or "modify" ||
            PluginRuntime.ResolveHostOperation("library." + method).Method is not ("read" or "modify"))
            throw new UnauthorizedAccessException("Expected a Library database operation.");
        RequireGuestScope(method, args);
        await gate.WaitAsync(ct);
        try
        {
            var url = args.GetString("url");
            if (url.Length == 0) throw new ArgumentException("Expected an authorized Library AssetURL.");
            if (method == "open")
            {
                var mode = args.GetString("scope");
                var resource = await resolve(url, ct);
                var writing = mode is "readwrite" or "upgrade";
                FileLease? lease = null;
                Connection connection;
                try
                {
                    CheckAccess(resource);
                    if (resource.ScopePath is { } path)
                    {
                        lease = await AcquireScope(path, writing, ct);
                        resource = await resolve(url, ct);
                        if (resource.ScopePath != path)
                            throw new InvalidOperationException("The Library resource changed while waiting for it.");
                        CheckAccess(resource);
                    }
                    var target = mode == "readonly" ? resource with { DirectWrite = false } : resource;
                    connection = new Connection(await target.OpenAsync(ct), resource, lease);
                }
                catch { lease?.Dispose(); throw; }
                try
                {
                    var schema = connection.Database.DescribeInvocation(mode, resource.Binding);
                    if (resource.Diagnostic?.Invoke() is { Length: > 0 } issue) schema["diagnostic"] = issue;
                    if (args.GetBoolean("begin"))
                    {
                        var begin = connection.Database.InvocationBeginArguments(schema, url);
                        connection.Database.RequireInvocation(begin, "begin");
                        connection.Resource.Authorize?.Invoke(writing);
                        connection.Resource.Validate?.Invoke("begin", begin);
                        await Begin(connection, begin, ct);
                        schema = connection.Schema();
                        schema["scopeId"] = connection.Database.InvocationScope;
                        schema["begun"] = true;
                    }
                    connections.Add((url, connection.Database.InvocationScope!), connection);
                    return schema;
                }
                catch { connection.Dispose(); throw; }

                void CheckAccess(Resource resolved)
                {
                    if (writing && !resolved.DirectWrite) throw new UnauthorizedAccessException("This Library is read-only.");
                    resolved.Authorize?.Invoke(writing);
                }
            }
            var key = (url, args.GetString("scopeId"));
            if (!connections.TryGetValue(key, out var current))
            {
                if (method == "close") return null;
                throw new UnauthorizedAccessException("Open the authorized library first.");
            }
            current.Database.RequireInvocation(args, method);
            var db = current.Current;
            var committed = false;
            var closeAfter = method is ("commit" or "abort") && args.GetBoolean("close");
            try
            {
                if (method is not ("close" or "abort")) current.Resource.Authorize?.Invoke(db.IsWriting ||
                    (method == "begin" && args.GetString("mode") != "readonly"));
                if (method != "apply") current.Resource.Validate?.Invoke(method == "select" ? "scan" : method, args);
                switch (method)
                {
                    case "close":
                        if (current.Active) throw new InvalidOperationException("The library has an active transaction.");
                        connections.Remove(key); current.Dispose(); return null;
                    case "begin":
                        await Begin(current, args, ct);
                        return null;
                    case "schemaEdit":
                        current.Resource.Validate?.Invoke("begin", new() { ["mode"] = "versionchange" });
                        var schemaEdit = db.EditSchema(args, ct);
                        current.Changed |= !db.InvocationUpgrading || db.HasPendingChanges;
                        return schemaEdit;
                    case "apply":
                        var changes = db.ApplySelection(args, ct, current.Resource.Validate);
                        if (changes > 0) current.Changed = true;
                        return JsonValue.Create(changes);
                    case "abort":
                        current.Abort();
                        return closeAfter ? Finish(null) : null;
                    case "commit":
                        var writing = db.IsWriting;
                        var publishWrite = writing && (!db.InvocationUpgrading || db.HasPendingChanges);
                        ct.ThrowIfCancellationRequested();
                        db.Commit(ct); committed = true;
                        db.Invocation?.End();
                        if (writing && current.Resource.File is { } file)
                        {
                            if (publishWrite) await current.Publish(file, ct);
                            else current.Abort();
                        }
                        else if (publishWrite && current.Resource.PublishProjection is { } publish)
                            await publish(db, false, ct);
                        if (publishWrite && current.Changed && !current.Resource.PublishesChanges) LibraryChanges.Publish(current.Resource.WatchPath);
                        var schema = current.Schema();
                        return closeAfter ? Finish(schema) : schema;
                    case "select":
                        return db.ReadSelection(args, ct);
                    default:
                        throw new ArgumentException("Unknown Library operation.");
                }

                JsonObject Finish(JsonNode? result)
                {
                    current.Resource.Validate?.Invoke("close", new() { ["url"] = url, ["scopeId"] = key.Item2 });
                    return LibraryDb.ClosedInvocationResult(result);
                }
            }
            catch
            {
                if (closeAfter)
                {
                    connections.Remove(key);
                    // Preserve the operation error while still releasing its
                    // transaction, file lease and any unpublished revision.
                    try { current.Dispose(); } catch { }
                }
                else if (committed) { connections.Remove(key); current.Dispose(); }
                else current.Abort();
                throw;
            }
            finally
            {
                if (closeAfter && connections.Remove(key)) current.Dispose();
            }
        }
        finally { gate.Release(); }
    }

    private static async Task Begin(Connection connection, JsonObject args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var mode = args.GetString("mode");
        if (connection.Database.InvocationMode is { } expected && expected != mode)
            throw new UnauthorizedAccessException("The requested transaction does not match the Library scope.");
        if (mode != "readonly" && !connection.Resource.DirectWrite)
            throw new UnauthorizedAccessException("This library is read-only.");
        if (connection.Database.InvocationUpgrading)
            connection.Resource.Validate?.Invoke("begin", new() { ["mode"] = "versionchange" });
        if (mode != "readonly" && connection.Resource.File is { } revision)
            await connection.BeginWrite(revision, ct);
        var database = connection.Current;
        database.Begin(args.GetArray("stores").Select(node => JsonValues.GetText(node)), mode, allowEmpty: true, ct: ct);
        database.StartInvocation();
    }

    public void Dispose()
    {
        foreach (var connection in connections.Values) connection.Dispose();
        connections.Clear();
        gate.Dispose();
    }
}
