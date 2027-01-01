using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class StorageSession
{
    internal bool WorkspaceHandle(string url) => url == workspace?.Url || workspaceFiles.ContainsKey(url) ||
        handles.TryGetValue(url, out var opened) && opened.Remote is not null;

    internal FileStream StageUpload() => new(fs.TemporaryPath(), FileMode.CreateNew, FileAccess.ReadWrite,
        FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    internal static byte[] WriteBytes(JsonObject args)
    {
        if (args["base64"] is JsonValue encoded)
        {
            var text = encoded.GetValue<string>();
            if (text.Length > 87384 || args.ContainsKey("bytes")) throw new IOException("Invalid Asset write.");
            var decoded = Convert.FromBase64String(text);
            if (decoded.Length > 65536) throw new IOException("Invalid Asset write.");
            return decoded;
        }
        // Previously compiled plug-ins can still submit a legacy chunk.
        if (args["bytes"] is not JsonArray chunk || chunk.Count > 65536) throw new IOException("Invalid Asset write.");
        var data = new byte[chunk.Count];
        for (var i = 0; i < data.Length; ++i) data[i] = chunk[i]!.GetValue<byte>();
        return data;
    }
}

// A Code Mode invocation owns its workspace leases and staging files. Session
// downloads keep their stable URLs and are authorized again at each access.
internal sealed class AgentFileBridge : IAsyncDisposable
{
    private readonly Func<AgentSkill.Turn> authority;
    private readonly MemoryDb? outputDb;
    private AgentSkill.Turn Enabled => authority();
    private readonly string id = WorkspaceIds.New();
    private string RootUrl => "minirp://containers/" + id;
    private string RootPath => "minirp://files/" + id + "/";
    private readonly Dictionary<string, string> paths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileStream> uploads = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly AssetReaders readers = new();
    private readonly Dictionary<string, string> streams = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ResourceAccess> access;

    internal AgentFileBridge(AgentSkill.Turn enabled, Func<AgentSkill.Turn>? authority = null, MemoryDb? outputDb = null)
    {
        this.authority = authority ?? (() => enabled);
        access = Enabled.FileAccess;
        this.outputDb = outputDb;
    }

    internal void Require(string url, ResourceAccess required)
    {
        if (access.TryGetValue(url, out var actual) && (actual & required) != required)
            throw new UnauthorizedAccessException("The file is closed or missing the requested access.");
    }

    private void RequireClosed(string url)
    {
        if (access.TryGetValue(url, out var mode) && mode != ResourceAccess.None || uploads.ContainsKey(url))
            throw new IOException("The session file is in use.");
    }
    private StorageSession? session;
    private AgentAssets Assets => Enabled.Files(AgentAssetStorage.SkillId).FileAssets ?? throw new UnauthorizedAccessException();
    private StorageSession Session => session ??= Assets.FileSession();
    private AgentAssetStorage Owned => Enabled.Files(AgentAssetStorage.SkillId).OwnFiles ? Assets.Files : throw new UnauthorizedAccessException();

    internal string Root(string kind)
    {
        if (kind == "session") { _ = Owned; return RootUrl; }
        if (kind != "workspace") throw new ArgumentException("Unknown storage.");
        return Session.AttachWorkspace(Enabled.Files("Workspace").LinuxFiles ?? throw new UnauthorizedAccessException());
    }

    internal JsonArray ListContainers(AgentSkill.Turn enabled, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var containers = new JsonArray();
        if (!enabled.CanActivateSkills) return containers;
        if (enabled.AvailableFiles(AgentAssetStorage.SkillId) is { FileAssets: not null } assets)
        {
            if (assets.OwnFiles) containers.AddNode(LibraryDiscovery.Container("session", "Session files", new()));
            if (enabled.AvailableFiles("Workspace")?.LinuxFiles is not null)
                containers.AddNode(LibraryDiscovery.Container("workspace", "Linux workspace", new()));
        }
        if (enabled.HasManagedFiles("PresetEditing"))
            containers.AddNode(LibraryDiscovery.Container("preset", "Preset files", new()));
        if (enabled.HasManagedFiles(BuiltInSkillIds.PluginDev))
            containers.AddNode(LibraryDiscovery.Container("pluginDraft", "Plugin draft files", new()));
        return containers;
    }

    internal bool IsWorkspace(string url) => session?.WorkspaceHandle(url) == true;

    internal async Task<string> ReadEmbeddingText(JsonObject args, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try { return await LibraryEmbedding.ReadText(args, OpenForRead, token); }
        finally { gate.Release(); }
    }

    private PluginRuntime.AssetContent OpenForRead(string url)
    {
        if (outputDb is not null && ExecOutputStore.IsUrl(url))
            return ExecOutputStore.Open(outputDb, url);
        Require(url, ResourceAccess.Read);
        if (IsWorkspace(url))
        {
            _ = Enabled.Files("Workspace");
            return Session.Read(url);
        }
        return Enabled.LibraryReference(url) ?? Assets.Open(url, new());
    }

    internal async Task<JsonNode?> SearchWorkspace(JsonObject args, bool replace, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            _ = Enabled.Files("Workspace");
            if (!IsWorkspace(args.GetString("path", args.GetString("asset")))) throw new UnauthorizedAccessException();
            return await Session.Ripgrep(args, replace, Session.Read, ct);
        }
        finally { gate.Release(); }
    }

    private JsonObject Entry(JsonObject item)
    {
        var url = item.GetString("url");
        var path = RootPath + url[(url.LastIndexOf('/') + 1)..];
        paths[path] = url;
        item["url"] = path;
        item["kind"] = "file";
        item["path"] = item.GetString("name");
        return item;
    }

    internal async Task<JsonNode?> Call(string method, JsonObject args, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try { return await Execute(method, args, ct); }
        finally { gate.Release(); }
    }

    private async Task<JsonNode?> Execute(string method, JsonObject args, CancellationToken ct)
    {
        var url = args.GetString("url");
        if (method.StartsWith("containerFS.", StringComparison.Ordinal) &&
            (SearchCache.IsManagedLibraryUrl(url) || AgentLibraryBridge.IsLocator(url)))
            throw new UnauthorizedAccessException("This managed Library is only available through Library scopes.");
        var remote = IsWorkspace(url);
        if (remote) _ = Enabled.Files("Workspace");
        if (remote && method.StartsWith("library.", StringComparison.Ordinal))
        {
            if (!Enabled.AllowsLibrary) throw new UnauthorizedAccessException();
            return await Session.Call(method, args, ct);
        }
        switch (method)
        {
            case "text.encode": return AssetCodecs.EncodeText(args);
            case "text.decode": return AssetCodecs.DecodeText(args);
            case "assets.openRead":
            case "assets.open":
                if (url.StartsWith(AgentLibraryBridge.LocatorPrefix, StringComparison.Ordinal))
                    throw new ArgumentException("This Library projection exposes records. Use the Library Skill to read them.");
                var reader = readers.Open(OpenForRead(url));
                streams.Add(reader.GetString("handle"), url);
                return reader;
            case "assets.pull":
                var handle = args.GetString("handle");
                if (!streams.TryGetValue(handle, out var source)) throw new IOException("Asset stream is closed.");
                try
                {
                    CheckSource();
                    var bytes = await readers.Pull(handle, ct);
                    CheckSource();
                    if (bytes is not null) return Convert.ToBase64String(bytes);
                    streams.Remove(handle);
                    return null;
                }
                catch
                {
                    streams.Remove(handle);
                    await readers.Close(handle);
                    throw;
                }
                void CheckSource()
                {
                    if (outputDb is not null && ExecOutputStore.IsUrl(source))
                    {
                        _ = ExecOutputStore.Open(outputDb, source);
                        return;
                    }
                    Require(source, ResourceAccess.Read);
                    if (IsWorkspace(source)) _ = Session.Read(source);
                    else _ = Enabled.LibraryReference(source) ?? Assets.Open(source, new());
                }
            case "assets.close":
                var closed = args.GetString("handle");
                streams.Remove(closed);
                await readers.Close(closed);
                return null;
        }
        if (remote && (method.StartsWith("containerFS.", StringComparison.Ordinal) ||
            method is "assets.writeStart" or "assets.writeChunk" or "assets.writeCommit" or "assets.writeAbort"))
            return await Session.Call(method, args, ct);
        if (method.StartsWith("assets.write", StringComparison.Ordinal) && AgentLibraryBridge.IsLocator(url))
            throw new UnauthorizedAccessException("This Library projection exposes records. Use the Library Skill to edit them.");
        if (method.StartsWith("assets.write", StringComparison.Ordinal))
        {
            if (method != "assets.writeAbort") Require(url, ResourceAccess.Write);
            if (AgentAssetStorage.IsUrl(url)) _ = Owned;
            switch (method)
            {
                case "assets.writeStart":
                    _ = Assets.PrepareWrite(url);
                    if (uploads.Count >= 16 || uploads.ContainsKey(url)) throw new IOException("File in use.");
                    uploads.Add(url, Session.StageUpload());
                    return null;
                case "assets.writeChunk" when uploads.TryGetValue(url, out var upload):
                    var chunk = StorageSession.WriteBytes(args);
                    if (upload.Length + chunk.Length > MessageAttachments.MaxAssetBytes) throw new IOException("File too large.");
                    await upload.WriteAsync(chunk, ct);
                    return null;
                case "assets.writeAbort":
                    if (uploads.Remove(url, out var pending)) await pending.DisposeAsync();
                    return null;
                case "assets.writeCommit" when uploads.Remove(url, out var completed):
                    await using (completed)
                    {
                        completed.Position = 0;
                        return await Assets.PrepareWrite(url)(completed, ct);
                    }
                default: throw new IOException("Invalid upload.");
            }
        }
        if (!method.StartsWith("containerFS.", StringComparison.Ordinal)) throw new UnauthorizedAccessException();
        if (url == RootPath)
        {
            _ = Owned;
            if (method == "containerFS.stat") return new JsonObject { ["path"] = "", ["kind"] = "directory", ["size"] = 0 };
            throw new UnauthorizedAccessException("The session root is managed by the host.");
        }
        if (url == RootUrl)
        {
            var path = args.GetString("path");
            if (method == "containerFS.list" && path.Length == 0) return new JsonArray(Owned.Entries().Select(Entry).ToArray());
            if (method == "containerFS.directory" && path.Length == 0) { _ = Owned; return RootPath; }
            if (method != "containerFS.file" || path.Trim() != path || ContainerFS.Name(path).Contains('/')) throw new ArgumentException("Expected a file name.");
            var found = Owned.Entries().FirstOrDefault(file => file.GetString("name") == path);
            if (found is null && !args.GetBoolean("create")) throw new FileNotFoundException();
            var item = found ?? await Owned.CreateFile(new() { ["name"] = path, ["mime"] = args.GetString("mime", "application/octet-stream") }, ct);
            return Entry(item).GetString("url");
        }
        if (paths.TryGetValue(url, out var asset))
        {
            switch (method)
            {
                case "containerFS.stat": return Entry(Owned.Entries().First(item => item.GetString("url") == asset));
                case "containerFS.rename":
                    RequireClosed(asset);
                    var name = args.GetString("name");
                    if (name.Trim() != name) throw new ArgumentException("Invalid filename.");
                    if (Owned.Entries().Any(item => item.GetString("name") == args.GetString("name") && item.GetString("url") != asset))
                        throw new IOException("File already exists.");
                    return Entry(Owned.Rename(asset, args)).GetString("url");
                case "containerFS.open":
                    _ = Owned;
                    RequireClosed(asset);
                    var rights = ContainerFS.Permissions(args.GetArray("access"));
                    if (rights.HasFlag(ResourceAccess.Ownership)) throw new UnauthorizedAccessException();
                    if (rights.HasFlag(ResourceAccess.Write)) _ = Assets.PrepareWrite(asset);
                    if (rights.HasFlag(ResourceAccess.Read)) _ = Assets.Open(asset, new());
                    access[asset] = rights;
                    return asset;
                case "containerFS.remove":
                    RequireClosed(asset);
                    Owned.Remove(asset);
                    paths.Remove(url);
                    return null;
                default: throw new ArgumentException("Invalid file operation.");
            }
        }
        if (method == "containerFS.close" && paths.ContainsValue(url))
        {
            if (!access.TryGetValue(url, out var mode) || mode == ResourceAccess.None) throw new UnauthorizedAccessException();
            access[url] = ResourceAccess.None;
            if (uploads.Remove(url, out var staging)) await staging.DisposeAsync();
            return null;
        }
        if (method == "containerFS.list") return await ListManaged(url, args.GetString("path"), ct);
        if (method == "containerFS.open" && ContainerFS.Permissions(args.GetArray("access")).HasFlag(ResourceAccess.Ownership))
            throw new UnauthorizedAccessException("Managed files cannot be delegated.");
        var action = PluginRuntime.ResolveHostOperation(method).Method;
        var input = action switch
        {
            "getFile" or "getDirectory" => new JsonObject { ["container"] = url, ["path"] = args.GetString("path") },
            "move" => new JsonObject { ["file"] = url, ["path"] = args.GetString("path") },
            "rename" => new JsonObject { ["file"] = url, ["newName"] = args.GetString("name") },
            "close" => new JsonObject { ["url"] = url },
            _ => new JsonObject { ["file"] = url }
        };
        if (action == "getFile" && args.GetBoolean("create")) input["create"] = true;
        var result = await Enabled.ManagedFile(action, input, ct);
        if (action == "open") access[JsonValues.GetText(result)] = ContainerFS.Permissions(args.GetArray("access"));
        if (action == "close") access[url] = ResourceAccess.None;
        return result;
    }

    // Draft and preset editors keep a paged, recursive index. Present the same
    // direct-child shape as public ContainerFS, including inferred directories.
    private async Task<JsonArray> ListManaged(string container, string path, CancellationToken ct)
    {
        var prefix = path.Length == 0 ? "" : ContainerFS.Name(path) + "/";
        var result = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var request = new JsonObject { ["container"] = container };
        var offset = 0;
        while (true)
        {
            var page = await Enabled.ManagedFile("entries", request, ct);
            foreach (var file in page.GetArray("files"))
            {
                var full = file.GetString("path");
                if (!full.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var name = full[prefix.Length..].Split('/', 2)[0];
                if (!seen.Add(name)) continue;
                var child = prefix + name;
                var url = child == full ? file.GetString("file") : JsonValues.GetText(await Enabled.ManagedFile("getDirectory",
                    new() { ["container"] = container, ["path"] = child }, ct));
                result.AddNode(new JsonObject { ["name"] = name, ["path"] = child, ["url"] = url,
                    ["kind"] = child == full ? "file" : "directory" });
            }
            var next = page.GetInt32("next_offset");
            if (next <= offset) break;
            request["offset"] = offset = next;
            request["limit"] = 50;
        }
        if (path.Length > 0 && result.Count == 0) throw new DirectoryNotFoundException();
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var upload in uploads.Values) await upload.DisposeAsync();
        await readers.DisposeAsync();
        session?.Dispose();
        gate.Dispose();
    }
}
