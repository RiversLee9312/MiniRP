using System.Text.Json.Nodes;

namespace MiniRP.Core;

// A scope is resolved by the host, never by caller-provided room or session IDs.
// Managed libraries permit typed writes only, so replacing the raw file cannot
// bypass record validation or the pre-commit notification reservation.
internal sealed partial class StorageSession
{
    private sealed class Mount(string name, string path, HashSet<string> keys, Func<LibraryDb, CancellationToken, ValueTask> commit, Action? authorize = null)
    {
        internal string Container { get; } = "minirp://containers/" + WorkspaceIds.New();
        internal string File { get; } = "minirp://files/" + WorkspaceIds.New();
        internal string Root { get; } = "minirp://files/" + WorkspaceIds.New();
        internal string Name => name;
        internal string Path => path;
        internal ValueTask Commit(LibraryDb db, CancellationToken ct) => commit(db, ct);
        internal HashSet<string> Keys => keys;
        internal void Authorize() => authorize?.Invoke();
        internal bool CanReuse(string filename, string backing, HashSet<string> allowed) =>
            authorize is null && Name == filename && Path == backing && Keys.SetEquals(allowed);
    }

    private readonly Dictionary<string, Mount> volumes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Mount> mountedFiles = new(StringComparer.Ordinal);

    internal string MountLibrary(string name, string path, HashSet<string> keys, Action<LibraryDb> commit, Action? authorize = null) =>
        MountLibrary(name, path, keys, (db, _) => { commit(db); return ValueTask.CompletedTask; }, authorize);

    private string MountLibrary(string name, string path, HashSet<string> keys, Func<LibraryDb, CancellationToken, ValueTask> commit, Action? authorize)
    {
        authorize?.Invoke();
        // A callback carries its own scope and lifetime. Never reuse a grant
        // just because two projections happen to use the same backing file.
        if (authorize is null && volumes.Values.FirstOrDefault(volume => volume.CanReuse(name, path, keys)) is { } existing)
            return existing.Container;
        var mount = new Mount(name, path, keys, commit, authorize);
        volumes.Add(mount.Container, mount);
        mountedFiles.Add(mount.File, mount);
        mountedFiles.Add(mount.Root, mount);
        return mount.Container;
    }

    private readonly List<string> temporaryLibraries = [];
    private readonly Dictionary<(string Url, string Scope), string> libraryHandles = new();

    internal void RegisterLibraryHandle(string url, string scope, string handle) =>
        libraryHandles.Add((url, WorkspaceIds.Require(scope)), handle);

    internal string LibraryHandle(string url, string scope) =>
        libraryHandles.GetValueOrDefault((url, scope)) ??
        throw new UnauthorizedAccessException("This Library scope does not belong to the execution.");

    internal void RemoveLibraryHandle(string url, string scope) => libraryHandles.Remove((url, scope));

    internal string MountSessionProjection(JsonNode? projection, bool writable, Func<LibraryDb, CancellationToken, ValueTask> commit, Action authorize)
    {
        var path = fs.TemporaryPath();
        temporaryLibraries.Add(path);
        using (var db = new LibraryDb(path, true))
        {
            db.Begin([], "versionchange", 1);
            db.CreateStore("records", new());
            if (projection is JsonArray page)
            {
                for (var i = 0; i < page.Count; i++) db.Put("records", i.ToString("D8", System.Globalization.CultureInfo.InvariantCulture), page[i]?.DeepClone());
            }
            else db.Put("records", "value", projection?.DeepClone());
            db.Commit();
        }
        var container = MountLibrary("sessions.library", path, writable ? ["value"] : [], commit, authorize);
        var file = AccessMount(volumes[container], "containerFS.file", new() { ["url"] = container, ["path"] = "sessions.library" }).GetValue<string>();
        var access = writable ? new JsonArray("read", "write") : new JsonArray("read");
        return AccessMount(volumes[container], "containerFS.open", new() { ["url"] = file, ["access"] = access }).GetValue<string>();
    }

    private JsonNode AccessMount(Mount mount, string method, JsonObject args)
    {
        mount.Authorize();
        var path = args.GetString("path");
        switch (method)
        {
            case "containerFS.list" when path == "" && args.GetString("url") == mount.Container:
                return new JsonArray(new JsonObject { ["url"] = mount.File, ["name"] = mount.Name, ["kind"] = "file" });
            case "containerFS.file" when path == mount.Name && args.GetString("url") == mount.Container: return JsonValue.Create(mount.File)!;
            case "containerFS.directory" when path == "" && args.GetString("url") == mount.Container: return JsonValue.Create(mount.Root)!;
            case "containerFS.stat" when args.GetString("url") == mount.Root:
                return new JsonObject { ["path"] = "", ["kind"] = "directory", ["size"] = 0 };
            case "containerFS.stat" when args.GetString("url") == mount.File:
                return new JsonObject { ["path"] = mount.Name, ["kind"] = "file", ["size"] = new FileInfo(mount.Path).Length };
            case "containerFS.open" when args.GetString("url") == mount.File:
                var rights = Rights(args);
                if (rights.HasFlag(ResourceAccess.Ownership) || !rights.HasFlag(ResourceAccess.Read))
                    throw new UnauthorizedAccessException("Managed libraries allow read or read and write.");
                var url = Local + WorkspaceIds.New();
                handles.Add(url, new OpenFile(new(mount.File, mount.Path, rights), mount));
                return JsonValue.Create(url)!;
            default: throw new UnauthorizedAccessException("This container is managed by the host.");
        }
    }
}
