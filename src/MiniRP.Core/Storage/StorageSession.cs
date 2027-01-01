using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using AssetContent = MiniRP.Core.PluginRuntime.AssetContent;

namespace MiniRP.Core;

// Handles are local to one invocation. Only a grant records a persistent, recipient-bound URL.
internal sealed partial class StorageSession(ContainerFS fs, string owner, Func<string, string> recipient,
    ContainerFS.GrantContext? grantContext = null) : IDisposable
{
    private const string Local = "minirp://assets/minirp.storage/open-";
    private readonly Dictionary<string, LibraryDb> snapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OpenFile> handles = new(StringComparer.Ordinal);

    private sealed class OpenFile(ContainerFS.Handle file, Mount? mount = null, WorkspaceFile? remote = null) : IDisposable
    {
        internal readonly Mount? Managed = mount;
        internal readonly WorkspaceFile? Remote = remote;
        internal readonly ContainerFS.Handle File = file;
        internal readonly FileLease Lease = new(remote?.LockPath ?? file.Path, file.Access.HasFlag(ResourceAccess.Write));
        internal LibraryAccessBinding? AccessBinding => Managed?.AccessBinding ?? Remote?.AccessBinding ?? GrantBinding(File);
        internal LibraryDb? Database;
        internal FileStream? Upload;
        internal int Readers;
        internal bool Closed;

        internal void Discard()
        {
            if (Upload is not { } upload) return;
            Upload = null;
            upload.Dispose();
            System.IO.File.Delete(upload.Name);
        }

        public void Dispose()
        {
            Closed = true;
            try { Database?.Dispose(); }
            finally
            {
                try { Discard(); }
                finally
                {
                    Lease.Dispose();
                    if (Remote is not null) System.IO.File.Delete(File.Path);
                }
            }
        }
    }

    internal static bool Owns(string url) => url.StartsWith("minirp://assets/minirp.storage/", StringComparison.Ordinal);

    private static LibraryAccessBinding? GrantBinding(ContainerFS.Handle? file) => file?.Context is { } grant
        ? LibraryAccessBinding.Available("preset", grant.Preset) : null;

    internal FlowSession.Binding WatchLibrary(string url)
    {
        var opened = handles.GetValueOrDefault(url);
        Mount? mounted = null;
        ContainerFS.Handle? file = null;
        if (opened is null && mountedFiles.TryGetValue(url, out var known) && known.Policy is not null) mounted = known;
        if (opened is null && mounted is null) file = fs.Resolve(owner, url, grantContext);
        var path = opened?.Remote?.LockPath ?? opened?.File.Path ?? mounted?.Path ?? file!.Path;
        var source = opened?.File.Path ?? mounted?.Path ?? file!.Path;
        var context = LibraryAccessContext.Capture(opened?.AccessBinding ?? mounted?.AccessBinding ?? GrantBinding(file));
        return LibraryChanges.Watch(url, path, () =>
        {
            if (opened is not null) Check(opened, ResourceAccess.Read);
            else if (mounted is not null) mounted.Authorize();
            else fs.Use(owner, file!, ResourceAccess.Read, () => true);
            LibraryDb.RequireDeclaredWatch(source, context);
        });
    }
    private static ResourceAccess Rights(JsonObject args)
    {
        if (!args.ContainsKey("access")) return ResourceAccess.Read;
        var result = ResourceAccess.None;
        foreach (var item in args.GetArray("access"))
            result |= JsonValues.GetText(item) switch
            {
                "read" => ResourceAccess.Read, "write" => ResourceAccess.Write, "ownership" => ResourceAccess.Ownership,
                _ => throw new ArgumentException("Unknown resource right.")
            };
        return result != 0 ? result : throw new ArgumentException("Choose at least one access right.");
    }

    private OpenFile Open(string url, ContainerFS.Handle handle)
    {
        var opened = fs.Use(owner, handle, ResourceAccess.None, () => new OpenFile(handle));
        handles.Add(url, opened);
        return opened;
    }

    private OpenFile Resolve(string url, ResourceAccess access)
    {
        if (!handles.TryGetValue(url, out var file)) file = Open(url, fs.Resolve(owner, url, grantContext));
        return Check(file, access);
    }

    private OpenFile Check(OpenFile opened, ResourceAccess access)
    {
        ObjectDisposedException.ThrowIf(opened.Closed, opened);
        if (opened.Managed is not null || opened.Remote is not null)
        {
            opened.Managed?.Authorize();
            if (!opened.File.Access.HasFlag(access)) throw new UnauthorizedAccessException("Missing file access.");
            return opened;
        }
        return fs.Use(owner, opened.File, access, () => opened);
    }

    internal AssetContent Read(string url)
    {
        if (SearchCache.IsManagedLibraryUrl(url) || AgentLibraryBridge.IsLocator(url))
            throw new UnauthorizedAccessException("This managed Library is only available through Library scopes.");
        if (outputs.TryGetValue(url, out var output))
        {
            LibraryDb.RequireRawAccess(output.Path);
            return new(output.Mime, new FileInfo(output.Path).Length, token => PluginAssetStore.ReadFile(output.Path, token));
        }
        var opened = Resolve(url, ResourceAccess.Read);
        // Only a policy-managed Library forbids raw byte reads. Ordinary
        // mounted assets still stream through their revocable reader lease.
        if (opened.Managed?.Policy is not null)
            throw new UnauthorizedAccessException("This managed Library is only available through Library scopes.");
        if (opened.Database != null || opened.Upload != null) throw new IOException("File in use.");
        LibraryDb.RequireRawAccess(opened.File.Path);
        return new("application/octet-stream", new FileInfo(opened.File.Path).Length, ct => ReadChunks(opened, ct));
    }

    private async IAsyncEnumerable<byte[]> ReadChunks(OpenFile opened, [EnumeratorCancellation] CancellationToken ct)
    {
        Check(opened, ResourceAccess.Read);
        if (opened.Database != null || opened.Upload != null) throw new IOException("File in use.");
        Interlocked.Increment(ref opened.Readers);
        try
        {
            LibraryDb.RequireRawAccess(opened.File.Path);
            await foreach (var chunk in PluginAssetStore.ReadFile(opened.File.Path, ct))
            {
                Check(opened, ResourceAccess.Read);
                yield return chunk;
            }
        }
        finally { Interlocked.Decrement(ref opened.Readers); }
    }

    internal async Task<JsonNode?> Call(string method, JsonObject args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var url = args.GetString("url");
        var path = args.GetString("path");
        if (AgentLibraryBridge.IsLocator(url) || SearchCache.IsManagedLibraryUrl(url) ||
            method.StartsWith("library.", StringComparison.Ordinal) &&
            (SearchCache.IsManagedLibraryUrl(args.GetString("asset")) || AgentLibraryBridge.IsLocator(args.GetString("asset"))))
            throw new UnauthorizedAccessException("This managed Library is only available through Library scopes.");
        if (workspace is { } guest && method.StartsWith("containerFS.", StringComparison.Ordinal) &&
            (url == guest.Url || workspaceFiles.ContainsKey(url)))
            return await WorkspaceAccess(guest, method, args, ct);
        if (method.StartsWith("containerFS.", StringComparison.Ordinal) &&
            PluginStorageCall(method, url, args, out var pluginResult))
            return pluginResult;
        if (method.StartsWith("containerFS.", StringComparison.Ordinal) &&
            (volumes.TryGetValue(url, out var mount) || mountedFiles.TryGetValue(url, out mount)))
            return AccessMount(mount, method, args);
        switch (method)
        {
            case "storage.plugin": return fs.Container(owner);
            case "containerFS.file":
            case "containerFS.directory":
                return fs.Get(owner, url, path, method == "containerFS.directory", args.GetBoolean("create"));
            case "containerFS.list": return fs.List(owner, url, path);
            case "containerFS.stat": return fs.Stat(owner, url);
            case "containerFS.remove": fs.Change(owner, url, null); return null;
            case "containerFS.move": fs.Change(owner, url, path); return null;
            case "containerFS.rename": fs.Rename(owner, url, args.GetString("name")); return null;
            case "containerFS.open":
                var local = Local + WorkspaceIds.New();
                Open(local, fs.Open(owner, url, Rights(args)));
                return local;
            case "containerFS.close":
                if (handles.Remove(url, out var closing)) closing.Dispose();
                if (outputs.Remove(url, out var output)) File.Delete(output.Path);
                return null;
            case "assets.grant":
                return fs.Grant(owner, Resolve(url, ResourceAccess.Ownership).File,
                    recipient(args.GetString("recipient")), Rights(args), grantContext);
            case "assets.revoke":
                fs.Revoke(owner, Resolve(url, ResourceAccess.Ownership).File, args.GetString("grant"));
                return null;
        }
        if (method.StartsWith("library.", StringComparison.Ordinal))
        {
            var operation = method[8..];
            var closeAfter = operation is ("commit" or "abort") && args.GetBoolean("close");
            // A terminal request may release its own transaction after a grant
            // is revoked, but must never open or release an unrelated handle.
            var file = closeAfter ? handles.GetValueOrDefault(url) ??
                throw new UnauthorizedAccessException("Open the library first.") : Resolve(url, ResourceAccess.Read);
            if (closeAfter)
                (file.Database ?? throw new InvalidOperationException("Open the library first.")).RequireInvocation(args, operation);
            try
            {
                var writing = file.Database?.IsWriting == true || operation == "begin" && args.GetString("mode") != "readonly";
                if (operation is not ("abort" or "close"))
                    Check(file, writing ? ResourceAccess.Read | ResourceAccess.Write : ResourceAccess.Read);
                var flush = operation == "commit" && file.Database is { IsWriting: true } database &&
                    (!database.InvocationUpgrading || database.HasPendingChanges);
                var result = await Library(operation, file, args, ct);
                if (flush && file.Remote is { } remote)
                {
                    try
                    {
                        // Checkpoint before streaming the committed file. A combined
                        // terminal request needs no new SQLite connection afterwards.
                        var invocation = file.Database!.Invocation;
                        CloseLibrary(file);
                        await remote.Save(file.File.Path, ct);
                        LibraryChanges.Publish(remote.LockPath);
                        if (!closeAfter)
                            file.Database = new LibraryDb(file.File.Path, writable: true) { Invocation = invocation };
                    }
                    catch
                    {
                        // Never expose an uncommitted local snapshot after a guest conflict.
                        handles.Remove(url);
                        file.Dispose();
                        throw;
                    }
                }
                return closeAfter ? LibraryDb.ClosedInvocationResult(result) : result;
            }
            catch
            {
                if (closeAfter) try { CloseLibrary(file); } catch { }
                throw;
            }
            finally { if (closeAfter) CloseLibrary(file); }
        }
        var opened = Resolve(url, ResourceAccess.Write);
        if (opened.Managed is not null) throw new UnauthorizedAccessException("Use a Library transaction.");
        if (opened.Database != null || opened.Readers != 0) throw new IOException("File in use.");
        switch (method)
        {
            case "assets.writeStart":
                if (opened.Upload != null) throw new IOException("A write is already in progress.");
                LibraryDb.RequireRawAccess(opened.File.Path, write: true);
                opened.Upload = new FileStream(opened.File.Path + "." + WorkspaceIds.New() + ".tmp",
                    FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                break;
            case "assets.writeChunk":
                if (opened.Upload is null) throw new IOException("Invalid Asset write.");
                var data = WriteBytes(args);
                await opened.Upload.WriteAsync(data, ct);
                break;
            case "assets.writeCommit":
                var upload = opened.Upload ?? throw new IOException("No Asset write.");
                await upload.DisposeAsync();
                opened.Upload = null;
                try { await Replace(opened, upload.Name, ct); }
                finally { File.Delete(upload.Name); }
                break;
            case "assets.writeAbort": opened.Discard(); break;
            default: throw new ArgumentException("Unknown storage operation.");
        }
        return null;
    }

    private async ValueTask<JsonNode?> Library(string method, OpenFile opened, JsonObject args, CancellationToken ct)
    {
        if (opened.Readers != 0 || opened.Upload != null) throw new IOException("File in use.");
        if (method == "open")
        {
            if (opened.Database != null) throw new InvalidOperationException("Library already open.");
            var database = new LibraryDb(opened.File.Path, opened.File.Access.HasFlag(ResourceAccess.Write));
            try
            {
                opened.Managed?.Configure(database);
                var schema = database.DescribeInvocation(args.GetString("scope"), opened.AccessBinding);
                if (args.GetBoolean("begin"))
                {
                    var begin = database.InvocationBeginArguments(schema, args.GetString("url"));
                    database.RequireInvocation(begin, "begin");
                    Check(opened, begin.GetString("mode") == "readwrite" ? ResourceAccess.Read | ResourceAccess.Write : ResourceAccess.Read);
                    Transaction("begin", database, begin, ct, opened);
                    schema = database.Schema();
                    schema["scopeId"] = database.InvocationScope;
                    schema["begun"] = true;
                }
                opened.Database = database;
                return schema;
            }
            catch { database.Dispose(); throw; }
        }
        opened.Database?.RequireInvocation(args, method);
        if (method == "close")
        {
            CloseLibrary(opened);
            return null;
        }
        var db = opened.Database ?? throw new InvalidOperationException("Open the library first.");
        if (method == "commit" && opened.Managed is { } mount && db.IsWriting)
        {
            try
            {
                ct.ThrowIfCancellationRequested();
                await mount.Commit(db, ct);
                LibraryChanges.Publish(opened.File.Path);
                return db.Schema();
            }
            catch { db.Abort(); throw; }
            finally { db.Invocation?.End(); }
        }
        return Transaction(method, db, args, ct, opened);
    }

    private static void CloseLibrary(OpenFile opened)
    {
        var database = opened.Database;
        opened.Database = null;
        database?.Dispose();
    }

    internal async Task<JsonNode?> Snapshot(string method, JsonObject args, Func<string, AssetContent> resolve,
        CancellationToken ct, Action<string>? authorize = null)
    {
        var url = args.GetString("url");
        if (SearchCache.IsManagedLibraryUrl(url) || AgentLibraryBridge.IsLocator(url))
            throw new UnauthorizedAccessException("This managed Library is only available through Library scopes.");
        if (method == "close")
        {
            if (snapshots.TryGetValue(url, out var closing))
            {
                closing.RequireInvocation(args, method);
                snapshots.Remove(url);
                closing.Dispose();
            }
            return null;
        }
        if (method == "open")
        {
            if (snapshots.ContainsKey(url)) throw new InvalidOperationException("Library already open.");
            var asset = resolve(url);
            var library = await LibraryDb.ReadSnapshot(fs.TemporaryDirectory, asset, ct);
            try
            {
                ct.ThrowIfCancellationRequested();
                Recheck();
                var schema = library.DescribeInvocation(args.GetString("scope"), asset.AccessBinding);
                if (args.GetBoolean("begin"))
                {
                    var begin = library.InvocationBeginArguments(schema, url);
                    Recheck();
                    library.RequireInvocation(begin, "begin");
                    Transaction("begin", library, begin, ct, null);
                    schema = library.Schema();
                    schema["scopeId"] = library.InvocationScope;
                    schema["begun"] = true;
                }
                snapshots.Add(url, library);
                return schema;
            }
            catch { library.Dispose(); throw; }
        }
        if (!snapshots.TryGetValue(url, out var db)) throw new InvalidOperationException("Open the library first.");
        db.RequireInvocation(args, method);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (method != "abort") Recheck();
        }
        catch
        {
            snapshots.Remove(url);
            db.Dispose();
            throw;
        }
        var closeAfter = method is ("commit" or "abort") && args.GetBoolean("close");
        try
        {
            var result = Transaction(method, db, args, ct, null);
            return closeAfter ? LibraryDb.ClosedInvocationResult(result) : result;
        }
        catch
        {
            if (closeAfter && snapshots.Remove(url)) try { db.Dispose(); } catch { }
            throw;
        }
        finally
        {
            if (closeAfter && snapshots.Remove(url)) db.Dispose();
        }

        void Recheck()
        {
            if (authorize is null) _ = resolve(url);
            else authorize(url);
        }
    }

    private JsonNode? Transaction(string method, LibraryDb db, JsonObject args, CancellationToken ct, OpenFile? opened)
    {
        try
        {
            switch (method)
            {
                case "begin":
                    if (db.InvocationMode is { } expected && expected != args.GetString("mode"))
                        throw new UnauthorizedAccessException("The requested transaction does not match the Library scope.");
                    if (opened?.Managed is not null && (db.InvocationUpgrading || args.GetString("mode") == "versionchange"))
                        throw new UnauthorizedAccessException("The host manages this schema.");
                    db.Begin(args.GetArray("stores").Select(s => JsonValues.GetText(s)), args.GetString("mode"), args.GetInt32("version"),
                        allowEmpty: db.InvocationScope is not null, ct: ct);
                    db.StartInvocation();
                    break;
                case "schemaEdit":
                    if (db.InvocationScope is null || opened?.Managed is not null)
                        throw new UnauthorizedAccessException("This scope does not own the schema.");
                    return db.EditSchema(args, ct);
                case "apply":
                    return JsonValue.Create(db.ApplySelection(args, ct, (operation, change) =>
                    {
                        if (opened?.Managed is { Policy: null } managed &&
                            (operation != "put" || !managed.Keys.Contains(change.GetString("key"))))
                            throw new UnauthorizedAccessException("Only declared state keys can be updated.");
                    }));
                case "commit":
                    ct.ThrowIfCancellationRequested();
                    db.Invocation?.End();
                    if (opened is null || opened.Managed is not null || opened.Remote is not null)
                    {
                        var writing = db.IsWriting && (!db.InvocationUpgrading || db.HasPendingChanges);
                        db.Commit(ct);
                        if (writing && opened is not null && opened.Remote is null) LibraryChanges.Publish(opened.File.Path);
                        return db.Schema();
                    }
                    var access = db.IsWriting ? ResourceAccess.Read | ResourceAccess.Write : ResourceAccess.Read;
                    return fs.Use(owner, opened.File, access, () =>
                    {
                        var writing = db.IsWriting && (!db.InvocationUpgrading || db.HasPendingChanges);
                        db.Commit(ct);
                        if (writing) LibraryChanges.Publish(opened.File.Path);
                        return db.Schema();
                    });
                case "abort": db.Abort(); db.Invocation?.End(); break;
                case "select": return db.ReadSelection(args, ct);
                default: throw new ArgumentException("Unknown Library operation.");
            }
            return null;
        }
        catch { db.Abort(); db.Invocation?.End(); throw; }
    }

    public void Dispose()
    {
        foreach (var library in snapshots.Values) library.Dispose();
        snapshots.Clear();
        foreach (var file in handles.Values) file.Dispose();
        handles.Clear();
        foreach (var output in outputs.Values) File.Delete(output.Path);
        outputs.Clear();
        foreach (var path in temporaryLibraries) File.Delete(path);
        temporaryLibraries.Clear();
    }
}
