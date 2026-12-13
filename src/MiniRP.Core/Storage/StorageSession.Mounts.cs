using System.Text.Json.Nodes;

namespace MiniRP.Core;

// A scope is resolved by the host, never by caller-provided room or session IDs.
// Managed libraries permit typed writes only, so replacing the raw file cannot
// bypass record validation or the pre-commit notification reservation.
internal sealed partial class StorageSession
{
    private sealed class Mount(string name, string path, HashSet<string> keys, Action<LibraryDb> commit)
    {
        internal string Container { get; } = "minirp://containers/" + WorkspaceIds.New();
        internal string File { get; } = "minirp://files/" + WorkspaceIds.New();
        internal string Name => name;
        internal string Path => path;
        internal Action<LibraryDb> Commit => commit;
        internal HashSet<string> Keys => keys;
    }

    private readonly Dictionary<string, Mount> volumes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Mount> mountedFiles = new(StringComparer.Ordinal);

    internal string MountLibrary(string name, string path, HashSet<string> keys, Action<LibraryDb> commit)
    {
        var existing = volumes.Values.FirstOrDefault(volume => volume.Path == path && volume.Keys.SetEquals(keys));
        if (existing is not null) return existing.Container;
        var mount = new Mount(name, path, keys, commit);
        volumes.Add(mount.Container, mount);
        mountedFiles.Add(mount.File, mount);
        return mount.Container;
    }

    private JsonNode AccessMount(Mount mount, string method, JsonObject args)
    {
        var path = args.GetString("path");
        switch (method)
        {
            case "containerFS.list" when path == "" && args.GetString("url") == mount.Container:
                return new JsonArray(new JsonObject { ["url"] = mount.File, ["name"] = mount.Name, ["kind"] = "file" });
            case "containerFS.file" when path == mount.Name && args.GetString("url") == mount.Container: return JsonValue.Create(mount.File)!;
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
