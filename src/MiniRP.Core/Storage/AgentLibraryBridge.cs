using System.Text.Json.Nodes;

namespace MiniRP.Core;

// One instance belongs to one exec. Resource owners supply a compare-and-swap
// writer so transactions cannot overwrite edits committed after their snapshot.
internal sealed class AgentLibraryBridge(Func<string, CancellationToken, Task<AgentLibraryBridge.Resource>> resolve) : IDisposable
{
    internal sealed record Resource(byte[] Image,
        Action<bool>? Authorize = null, string? ReadOnlyPath = null, bool DirectWrite = false,
        Action<string, JsonObject>? Validate = null,
        Func<string?>? Diagnostic = null,
        Func<LibraryDb>? Connect = null, Revision? File = null, Func<LibraryDb, bool, CancellationToken, Task>? PublishProjection = null,
        Func<CancellationToken, Task<LibraryDb>>? ConnectAsync = null)
    {
        internal async Task<JsonObject> Ripgrep(JsonObject request, bool replace, CancellationToken ct)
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
                return db;
            }
            catch { db.Dispose(); throw; }
        }

        internal LibraryDb Open()
        {
            Authorize?.Invoke(false);
            if (File is not null) return File.Read();
            if (Connect is not null) return Connect();
            if (ReadOnlyPath is not null) return new LibraryDb(ReadOnlyPath, DirectWrite);
            if (Image.Length > MessageAttachments.MaxAssetBytes) throw new InvalidDataException("The library is too large.");
            return LibraryDb.ReadImage(Image);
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
    private sealed class Connection(LibraryDb database, Resource resource) : IDisposable
    {
        private LibraryDb? writer;
        private string? candidate;
        internal LibraryDb Database = database;
        internal LibraryDb Current => writer ?? Database;
        internal Resource Resource = resource;

        internal async Task BeginWrite(Revision revision, CancellationToken ct)
        {
            if (Active || candidate is not null) throw new InvalidOperationException("A transaction is already active.");
            _ = revision.Length();
            var input = PluginAssetStore.OpenSample(revision.Path, "application/vnd.sqlite3", "source.library");
            candidate = await AssetCodecs.Stage(Path.GetDirectoryName(revision.Path)!, input,
                AgentAssetStorage.FilePrefix, MessageAttachments.MaxAssetBytes, ct);
            ct.ThrowIfCancellationRequested();
            Resource.Authorize?.Invoke(true);
            writer = new LibraryDb(candidate, true);
        }

        internal async Task Publish(Revision revision, CancellationToken ct)
        {
            writer!.Dispose();
            writer = null;
            var next = revision with { Path = candidate! };
            // Validate before publishing. Keep the read connection open across
            // the atomic reference update so a failed reopen cannot lose the edit.
            var replacement = next.Read();
            try
            {
                ct.ThrowIfCancellationRequested();
                Resource.Authorize?.Invoke(true);
                await revision.Publish(revision.Path, next.Path, ct);
            }
            catch { replacement.Dispose(); throw; }
            candidate = null;
            Resource = Resource with { File = next };
            Database.Dispose();
            Database = replacement;
        }

        internal void Abort()
        {
            try
            {
                if (writer is not null) writer.Dispose();
                else Database.Abort();
            }
            finally
            {
                writer = null;
                Active = false;
                if (candidate is { } path)
                {
                    candidate = null;
                    File.Delete(path);
                }
            }
        }
        internal bool Active;
        internal JsonObject Schema()
        {
            var schema = Database.Schema();
            if (Resource.Diagnostic?.Invoke() is { Length: > 0 } message) schema["diagnostic"] = message;
            return schema;
        }
        public void Dispose()
        {
            try { Abort(); }
            finally { Database.Dispose(); }
        }
    }
    private readonly Dictionary<string, Connection> connections = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1);

    internal async Task Complete(CancellationToken ct)
    {
        foreach (var url in connections.Where(item => item.Value.Active).Select(item => item.Key).ToArray())
            await Call("commit", new() { ["url"] = url }, ct);
    }

    internal async Task<JsonNode?> Call(string method, JsonObject args, CancellationToken ct)
    {
        if (PluginRuntime.ResolveHostOperation("library." + method).Method != "openDB" || method == "openDB")
            throw new UnauthorizedAccessException("Expected a Library database operation.");
        await gate.WaitAsync(ct);
        try
        {
            var url = args.GetString("url");
            if (url.Length == 0) throw new ArgumentException("Expected an authorized Library AssetURL.");
            if (method == "open")
            {
                if (connections.ContainsKey(url)) throw new InvalidOperationException("Library already open.");
                var resource = await resolve(url, ct);
                var connection = new Connection(await resource.OpenAsync(ct), resource);
                try { var schema = connection.Schema(); connections.Add(url, connection); return schema; }
                catch { connection.Dispose(); throw; }
            }
            if (!connections.TryGetValue(url, out var current))
            {
                if (method == "close") return null;
                throw new UnauthorizedAccessException("Open the authorized library first.");
            }
            var db = current.Current;
            var committed = false;
            try
            {
                if (method != "close") current.Resource.Authorize?.Invoke(db.IsWriting ||
                    (method == "begin" && args.GetString("mode") != "readonly"));
                current.Resource.Validate?.Invoke(method, args);
                switch (method)
                {
                    case "close":
                        if (current.Active) throw new InvalidOperationException("The library has an active transaction.");
                        connections.Remove(url); current.Dispose(); return null;
                    case "begin":
                        var mode = args.GetString("mode");
                        if (mode != "readonly" && !current.Resource.DirectWrite) throw new UnauthorizedAccessException("This library is read-only.");
                        if (mode != "readonly" && current.Resource.File is { } revision)
                        {
                            await current.BeginWrite(revision, ct);
                            db = current.Current;
                        }
                        db.Begin(args.GetArray("stores").Select(node => JsonValues.GetText(node)), mode, args.GetInt32("version"));
                        current.Active = true; return null;
                    case "abort": current.Abort(); return null;
                    case "commit":
                        var writing = db.IsWriting;
                        ct.ThrowIfCancellationRequested();
                        db.Commit(); current.Active = false; committed = true;
                        if (writing && current.Resource.File is { } file)
                            await current.Publish(file, ct);
                        else if (writing && current.Resource.PublishProjection is { } publish)
                            await publish(db, false, ct);
                        return current.Schema();
                    default: return LibraryDb.Operation(db, method, args, ct);
                }
            }
            catch
            {
                if (committed) { connections.Remove(url); current.Dispose(); }
                else current.Abort();
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        foreach (var connection in connections.Values) connection.Dispose();
        connections.Clear();
        gate.Dispose();
    }
}
