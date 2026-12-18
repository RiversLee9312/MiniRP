using System.Text.Json.Nodes;

namespace MiniRP.Core;

[Flags]
internal enum ResourceAccess { None = 0, Read = 1, Write = 2, Ownership = 4 }

// Locks belong to the backing file, never to an Asset URL or a JavaScript isolate.
internal sealed class FileLease : IDisposable
{
    private sealed class State
    {
        internal int Readers { get; private set; }
        internal bool WriterActive { get; private set; }
        internal bool IsIdle => Readers == 0 && !WriterActive;
        internal int Waiters;
        internal int WaitingWriters;
        internal TaskCompletionSource Changed = CreateSignal();

        private static TaskCompletionSource CreateSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Allows(bool writable) => writable ? IsIdle : !WriterActive && WaitingWriters == 0;
        internal void Acquire(bool writable)
        {
            if (writable) WriterActive = true;
            else Readers++;
        }
        internal void Release(bool writable)
        {
            if (writable) WriterActive = false;
            else Readers--;
        }
        internal void Signal()
        {
            var previous = Changed;
            Changed = CreateSignal();
            previous.TrySetResult();
        }
    }

    private static readonly Dictionary<string, State> Locks = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string path;
    private readonly bool writable;
    private bool released;

    internal FileLease(string file, bool writable)
    {
        path = Path.GetFullPath(file);
        this.writable = writable;
        lock (Locks)
        {
            var state = For(path);
            if (!state.Allows(writable)) throw new IOException("The file is in use.");
            state.Acquire(writable);
        }
    }

    private FileLease(string path, bool writable, State state)
    {
        this.path = path;
        this.writable = writable;
        state.Acquire(writable);
    }

    internal bool Conflicts(string file, bool write) => (writable || write) && Locks.Comparer.Equals(path, Path.GetFullPath(file));

    internal FileLease? ReadPeer(string file)
    {
        if (writable || !Locks.Comparer.Equals(path, Path.GetFullPath(file))) return null;
        lock (Locks) return released ? null : new(path, false, Locks[path]);
    }

    internal static FileLease? TryAcquire(string file, bool writable)
    {
        var path = Path.GetFullPath(file);
        lock (Locks)
        {
            var state = For(path);
            return state.Allows(writable) ? new(path, writable, state) : null;
        }
    }

    internal static async Task<FileLease> Acquire(string file, bool writable, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(file);
        State state;
        lock (Locks)
        {
            state = For(path);
            state.Waiters++;
            if (writable) state.WaitingWriters++;
        }
        try
        {
            while (true)
            {
                Task changed;
                lock (Locks)
                {
                    ct.ThrowIfCancellationRequested();
                    if (state.Allows(writable)) return new(path, writable, state);
                    changed = state.Changed.Task;
                }
                await changed.WaitAsync(ct);
            }
        }
        finally
        {
            lock (Locks)
            {
                state.Waiters--;
                if (writable && --state.WaitingWriters == 0 && !state.WriterActive) state.Signal();
                RemoveIfUnused(path, state);
            }
        }
    }

    private static State For(string path)
    {
        if (!Locks.TryGetValue(path, out var state)) Locks.Add(path, state = new());
        return state;
    }

    private static void RemoveIfUnused(string path, State state)
    {
        if (state.IsIdle && state.Waiters == 0) Locks.Remove(path);
    }

    public void Dispose()
    {
        lock (Locks)
        {
            if (released) return;
            released = true;
            var state = Locks[path];
            state.Release(writable);
            if (state.IsIdle) state.Signal();
            RemoveIfUnused(path, state);
        }
    }
}

// Names are catalogue data. Only host-generated IDs can become OS paths.
internal sealed class ContainerFS(string root) : IDisposable
{
    private const ResourceAccess AllRights = ResourceAccess.Read | ResourceAccess.Write | ResourceAccess.Ownership;
    private const string Asset = "minirp://assets/minirp.storage/";
    private const string FilePrefix = "minirp://files/";
    private const string ContainerPrefix = "minirp://containers/";
    private MemoryDb? catalogue;
    private readonly object gate = new();

    private MemoryDb Catalogue
    {
        get
        {
            if (catalogue is not null) return catalogue;
            var db = MemoryDb.OpenScratch(Path.Combine(root, "containers.library"));
            try
            {
                db.Execute("PRAGMA journal_mode=WAL");
                db.Execute("CREATE TABLE IF NOT EXISTS volumes(id TEXT PRIMARY KEY, owner TEXT NOT NULL UNIQUE)");
                db.Execute("""
                    CREATE TABLE IF NOT EXISTS files(id TEXT PRIMARY KEY,volume TEXT NOT NULL,
                        name TEXT NOT NULL, directory INTEGER NOT NULL, UNIQUE(volume,name))
                    """);
                db.Execute("""
                    CREATE TABLE IF NOT EXISTS grants(id TEXT PRIMARY KEY, file TEXT NOT NULL, recipient TEXT NOT NULL,
                        rights INTEGER NOT NULL, parent TEXT NOT NULL, preset TEXT NOT NULL)
                    """);
                // A pre-scope grant cannot safely be attributed to any preset.
                if (!db.Query("SELECT name FROM pragma_table_info('grants')").Any(row => row["name"] == "preset"))
                    db.Execute("ALTER TABLE grants ADD COLUMN preset TEXT NOT NULL DEFAULT 'legacy'");
                db.Execute("CREATE INDEX IF NOT EXISTS by_parent ON grants(parent)");
                db.Execute("CREATE INDEX IF NOT EXISTS by_file ON grants(file)");
                RecoverRemovals(db);
                return catalogue = db;
            }
            catch { db.Dispose(); throw; }
        }
    }

    internal static ResourceAccess Permissions(JsonArray list)
    {
        var access = ResourceAccess.None;
        foreach (var item in list)
            access |= JsonValues.GetText(item) switch
            {
                "read" => ResourceAccess.Read, "write" => ResourceAccess.Write, "ownership" => ResourceAccess.Ownership,
                _ => throw new ArgumentException("Unknown Asset permission.")
            };
        return access == ResourceAccess.None ? throw new ArgumentException("Specify Asset permissions.") : access;
    }

    internal string TemporaryDirectory => Directory.CreateDirectory(Path.Combine(root, "temporary")).FullName;
    internal string TemporaryPath() => Path.Combine(TemporaryDirectory, WorkspaceIds.New());

    internal string Container(string owner)
    {
        lock (gate)
        {
            var db = Catalogue;
            db.Execute("INSERT OR IGNORE INTO volumes(id,owner) VALUES(?,?)", WorkspaceIds.New(), owner);
            return ContainerPrefix + db.Query("SELECT id FROM volumes WHERE owner=?", owner).Single()["id"];
        }
    }

    private static string Id(string url, string prefix) =>
        url.StartsWith(prefix, StringComparison.Ordinal) && WorkspaceIds.IsValid(url[prefix.Length..])
            ? url[prefix.Length..] : throw Denied();

    private static UnauthorizedAccessException Denied() => new("This storage resource is unavailable.");
    internal static string Name(string path)
    {
        if (path.Length is 0 or > 4096 || path.Contains('\\') || path.Any(char.IsControl) ||
            path.Split('/').Any(part => part is "" or "." or ".." || part.Length > 255))
            throw new ArgumentException("Use a relative path within this container.");
        return path;
    }

    private string Data(string id) => Path.Combine(root, "files", WorkspaceIds.Require(id));
    private string Volume(string owner, string url)
    {
        var volume = Id(url, ContainerPrefix);
        if (Catalogue.Query("SELECT 1 FROM volumes WHERE owner=? AND id=?", owner, volume).Count == 0) throw Denied();
        return volume;
    }

    private void RequireParent(string volume, string name)
    {
        var slash = name.LastIndexOf('/');
        if (slash >= 0 && Catalogue.Query("SELECT 1 FROM files WHERE volume=? AND name=? AND directory=1",
            volume, name[..slash]).Count == 0) throw new DirectoryNotFoundException("Missing parent directory.");
    }

    internal string Get(string owner, string container, string path, bool directory, bool create)
    {
        lock (gate)
        {
            var volume = Volume(owner, container);
            if (path.Length == 0 && directory) return FilePrefix + volume;
            var name = Name(path);
            var db = Catalogue;
            var file = db.Query("SELECT id,directory FROM files WHERE volume=? AND name=?", volume, name).SingleOrDefault();
            if (file is not null)
            {
                if ((file["directory"] == "1") != directory) throw new IOException("File type mismatch.");
                return FilePrefix + file["id"];
            }
            if (!create) throw new FileNotFoundException("File not found.");
            RequireParent(volume, name);
            var id = WorkspaceIds.New();
            if (!directory)
            {
                Directory.CreateDirectory(Path.Combine(root, "files"));
                using var stream = File.Open(Data(id), FileMode.CreateNew, FileAccess.Write);
            }
            try { db.Execute("INSERT INTO files VALUES(?,?,?,?)", id, volume, name, directory ? 1 : 0); }
            catch { if (!directory) File.Delete(Data(id)); throw; }
            return FilePrefix + id;
        }
    }

    internal JsonArray List(string owner, string container, string path)
    {
        lock (gate)
        {
            var volume = Volume(owner, container);
            var prefix = path.Length == 0 ? "" : Name(path) + "/";
            if (prefix.Length > 0) RequireParent(volume, prefix);
            var result = new JsonArray();
            foreach (var file in Catalogue.Query("""
                SELECT id,name,directory FROM files WHERE volume=? AND substr(name,1,length(?))=?
                    AND instr(substr(name,length(?)+1),'/')=0 ORDER BY name
                """, volume, prefix, prefix, prefix))
                result.AddNode(new JsonObject { ["url"] = FilePrefix + file["id"], ["name"] = file["name"][prefix.Length..],
                    ["kind"] = file["directory"] == "1" ? "directory" : "file" });
            return result;
        }
    }

    private Dictionary<string, string> FileRow(string owner, string url) => Catalogue.Query("""
        SELECT f.* FROM files f JOIN volumes v ON v.id=f.volume WHERE v.owner=? AND f.id=?
        """, owner, Id(url, FilePrefix)).SingleOrDefault() ?? throw Denied();

    internal JsonObject Stat(string owner, string url)
    {
        lock (gate)
        {
            var id = Id(url, FilePrefix);
            if (Catalogue.Query("SELECT 1 FROM volumes WHERE owner=? AND id=?", owner, id).Count != 0)
                return new() { ["path"] = "", ["kind"] = "directory", ["size"] = 0 };
            var row = FileRow(owner, url);
            var folder = row["directory"] == "1";
            return new() { ["path"] = row["name"], ["kind"] = folder ? "directory" : "file",
                ["size"] = folder ? 0 : new FileInfo(Data(row["id"])).Length };
        }
    }

    internal static string RenameTarget(string path, string name)
    {
        Name(name);
        if (name.Contains('/')) throw new ArgumentException("Use a single file or directory name.");
        var slash = path.LastIndexOf('/');
        return slash < 0 ? name : path[..(slash + 1)] + name;
    }

    internal void Rename(string owner, string url, string name)
    {
        lock (gate) Change(owner, url, RenameTarget(FileRow(owner, url)["name"], name));
    }

    internal void Change(string owner, string url, string? destination)
    {
        lock (gate)
        {
            var row = FileRow(owner, url);
            var volume = row["volume"];
            var id = row["id"];
            var old = row["name"] + "/";
            using var lease = new FileLease(Data(id), true);
            if (row["directory"] == "1" && Catalogue.Query(
                "SELECT 1 FROM files WHERE volume=? AND substr(name,1,length(?))=? LIMIT 1", volume, old, old).Count > 0)
                throw new IOException("Directory is not empty.");
            if (destination is not null)
            {
                RequireParent(volume, Name(destination));
                if (destination.StartsWith(old, StringComparison.Ordinal)) throw new IOException("Invalid directory move.");
                Catalogue.Execute("UPDATE files SET name=? WHERE id=?", destination, id);
                return;
            }
            var db = Catalogue;
            var data = Data(id);
            var staged = data + ".removing";
            var moved = false;
            db.Execute("BEGIN IMMEDIATE");
            try
            {
                if (row["directory"] != "1")
                {
                    File.Move(data, staged);
                    moved = true;
                }
                db.Execute("DELETE FROM grants WHERE file=?", id);
                db.Execute("DELETE FROM files WHERE id=?", id);
                db.Execute("COMMIT");
            }
            catch
            {
                try { if (moved) File.Move(staged, data); }
                finally { db.Execute("ROLLBACK"); }
                throw;
            }
            if (moved) DiscardRemoved(staged);
        }
    }

    // SQLite decides whether an interrupted removal committed. Hold the same
    // writer lock as Change so a second runtime cannot undo a live operation.
    private void RecoverRemovals(MemoryDb db)
    {
        var directory = Path.Combine(root, "files");
        if (!Directory.Exists(directory)) return;
        db.Execute("BEGIN IMMEDIATE");
        try
        {
            foreach (var staged in Directory.EnumerateFiles(directory, "*.removing"))
            {
                var id = Path.GetFileNameWithoutExtension(staged);
                if (!WorkspaceIds.IsValid(id)) continue;
                if (db.Query("SELECT 1 FROM files WHERE id=?", id).Count > 0)
                    File.Move(staged, Data(id));
                else DiscardRemoved(staged);
            }
            db.Execute("COMMIT");
        }
        catch { db.Execute("ROLLBACK"); throw; }
    }

    private static void DiscardRemoved(string staged)
    {
        // The logical removal is committed. Retry physical cleanup on next open.
        try { File.Delete(staged); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal sealed record GrantContext(string Preset, Func<string, bool> Available);
    internal sealed record Handle(string File, string Path, ResourceAccess Access, string Grant = "", GrantContext? Context = null);
    internal Handle Open(string owner, string url, ResourceAccess access)
    {
        lock (gate)
        {
            var file = FileRow(owner, url);
            if (file["directory"] == "1") throw new IOException("Use a regular file.");
            return new(file["id"], Data(file["id"]), access);
        }
    }

    internal bool IsLibrary(string owner, Handle handle) =>
        Use(owner, handle, ResourceAccess.Read, () => Catalogue.Query("SELECT name FROM files WHERE id=?", handle.File)
            .Single()["name"].EndsWith(".library", StringComparison.OrdinalIgnoreCase));

    internal Handle Resolve(string owner, string url, GrantContext? context = null)
    {
        lock (gate)
        {
            var id = Id(url, Asset);
            var grant = Catalogue.Query("SELECT file,rights FROM grants WHERE id=? AND recipient=?", id, owner)
                .SingleOrDefault() ?? throw Denied();
            if (!int.TryParse(grant["rights"], out var rights)) throw Denied();
            var handle = new Handle(grant["file"], Data(grant["file"]), (ResourceAccess)rights, id, context);
            Check(owner, handle, ResourceAccess.None);
            return handle;
        }
    }

    private void Check(string owner, Handle handle, ResourceAccess required)
    {
        if ((handle.Access & required) != required) throw Denied();
        if (handle.Grant.Length == 0)
        {
            if (Catalogue.Query("SELECT 1 FROM files f JOIN volumes v ON v.id=f.volume WHERE f.id=? AND v.owner=?",
                handle.File, owner).Count == 0) throw Denied();
            return;
        }

        // Revalidate every delegate and the original owner even on an open
        // stream. Removing an intermediate plugin invalidates all descendants.
        var chain = Catalogue.Query("""
            WITH RECURSIVE chain(id,file,parent,recipient,preset,rights) AS (
                SELECT id,file,parent,recipient,preset,rights FROM grants WHERE id=? AND recipient=? AND file=?
                    AND typeof(rights)='integer' AND rights BETWEEN 1 AND ? AND (rights & ?) = ?
                UNION SELECT g.id,g.file,g.parent,g.recipient,g.preset,g.rights FROM grants g JOIN chain c
                    ON g.id=c.parent AND g.file=c.file AND typeof(g.rights)='integer' AND g.rights BETWEEN 1 AND ?
                    AND (g.rights & (c.rights | ?)) = (c.rights | ?)
            )
            SELECT c.parent,c.recipient,c.preset,v.owner FROM chain c JOIN files f ON f.id=c.file JOIN volumes v ON v.id=f.volume
            """, handle.Grant, owner, handle.File, (int)AllRights, (int)handle.Access, (int)handle.Access,
                (int)AllRights, (int)ResourceAccess.Ownership, (int)ResourceAccess.Ownership);
        if (!chain.Any(row => row["parent"].Length == 0) ||
            chain.Any(row => row["preset"] == "legacy" || row["preset"] != (handle.Context?.Preset ?? ""))) throw Denied();
        if (handle.Context is { } context && (!context.Available(chain[0]["owner"]) ||
            chain.Any(row => !context.Available(row["recipient"])))) throw Denied();
    }

    internal T Use<T>(string owner, Handle handle, ResourceAccess required, Func<T> work)
    {
        lock (gate)
        {
            Check(owner, handle, required);
            return work();
        }
    }

    internal string Grant(string owner, Handle source, string recipient, ResourceAccess rights, GrantContext? context = null) =>
        Use(owner, source, ResourceAccess.Ownership | rights, () =>
        {
            var id = WorkspaceIds.New();
            if (rights == ResourceAccess.None || (rights & ~AllRights) != 0) throw Denied();
            var scope = context ?? source.Context;
            if (source.Grant.Length != 0 && source.Context?.Preset != scope?.Preset) throw Denied();
            if (scope is not null && (!scope.Available(owner) || !scope.Available(recipient))) throw Denied();
            Catalogue.Execute("INSERT INTO grants(id,file,recipient,rights,parent,preset) VALUES(?,?,?,?,?,?)",
                id, source.File, recipient, (int)rights, source.Grant, scope?.Preset ?? "");
            return Asset + id;
        });

    internal void Revoke(string owner, Handle source, string url) =>
        Use(owner, source, ResourceAccess.Ownership, () =>
        {
            var id = Id(url, Asset);
            Catalogue.Execute("""
                WITH RECURSIVE descendants(id) AS (
                    SELECT id FROM grants WHERE id=? AND file=? AND (parent=? OR ?='')
                    UNION SELECT g.id FROM grants g JOIN descendants d ON g.parent=d.id
                ) DELETE FROM grants WHERE id IN descendants
                """, id, source.File, source.Grant, source.Grant);
            return true;
        });

    public void Dispose()
    {
        lock (gate) { catalogue?.Dispose(); catalogue = null; }
    }
}
