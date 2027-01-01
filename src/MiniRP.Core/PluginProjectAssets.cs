using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PluginProjectAssets(string root, string id, string preset, string name,
    MemoryDb db, AgentAssetStorage storage, Func<string, JsonObject, PluginRuntime.AssetContent> open) : IDisposable
{
    // A draft has one shared file map. Serialize mutations for its worker's
    // lifetime, including create/remove and builds. Aliases stay session-local.
    private readonly FileLease lease = new(Path.Combine(root, "draft.library"), writable: true);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> handles = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, FlowTopic> changes = new(StringComparer.Ordinal);

    public void Dispose()
    {
        handles.Clear();
        foreach (var (url, _) in changes) RetireFlow(url);
        lease.Dispose();
        fileGate.Dispose();
    }

    private JsonObject OpenFiles() => new(handles.Select(entry =>
        KeyValuePair.Create<string, JsonNode?>(entry.Key, JsonValue.Create(entry.Value))));

    private const string KeyPrefix = "_context/plugin-project-assets/";
    private readonly SemaphoreSlim fileGate = new(1);
    private string Key => KeyPrefix + id;
    private string LegacySource => Path.Combine(root, "source");

    internal static IEnumerable<(string Id, string ManifestFile)> StoredManifests(MemoryDb db)
    {
        if (!db.HasEntriesTable()) yield break;
        foreach (var row in db.Query("SELECT key, content FROM entries WHERE key GLOB ?", KeyPrefix + "*"))
        {
            var id = row["key"][KeyPrefix.Length..];
            if (!PluginProjects.IsProjectId(id)) continue;
            string? file;
            try
            {
                var files = JsonValues.ParseObject(row["content"]).GetObject("files");
                var url = files.GetString(PluginPackage.ManifestFile, files.GetString("manifest.json"));
                file = AgentAssetStorage.DraftFileId(db, url);
            }
            catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException) { continue; }
            if (file is not null) yield return (id, file);
        }
    }

    internal static bool ContainsAsset(MemoryDb db, string url) =>
        db.Query("SELECT content FROM entries WHERE key GLOB ?", KeyPrefix + "*").Any(row =>
            JsonValues.ParseObject(row["content"]).GetObject("files").Any(file => JsonValues.GetText(file.Value) == url));

    internal static void RequireWritable(MemoryDb db, string url)
    {
        if (ContainsAsset(db, url))
            throw new UnauthorizedAccessException("Edit plugin draft files through their active project container and close each handle.");
    }

    private const string HandlePrefix = "minirp://assets/minirp.draft/file-";
    private readonly AgentAssetStorage backing = storage.ForDraft();

    internal static bool IsHandle(string url) => url.StartsWith(HandlePrefix, StringComparison.Ordinal) &&
        WorkspaceIds.IsValid(url[HandlePrefix.Length..]);

    // Legacy workers have short IDs that are also part of their draft and package identity.
    // Only derive the public storage address; keep the existing project and its data keyed by id.
    private readonly string containerId = WorkspaceIds.IsValid(id) ? id :
        WorkspaceIds.Named($"container/plugin-draft/{preset}/{id}");
    private string ContainerUrl => "minirp://containers/" + containerId;
    private string FileUrl(string path) => "minirp://files/" + containerId + "/" + Uri.EscapeDataString(path);

    private string FilePath(string file)
    {
        var prefix = "minirp://files/" + containerId + "/";
        if (!file.StartsWith(prefix, StringComparison.Ordinal)) throw new UnauthorizedAccessException("Choose a file in this container.");
        var path = Uri.UnescapeDataString(file[prefix.Length..]);
        ValidatePath(path);
        if (file != FileUrl(path)) throw new ArgumentException("Use the PathURL returned by getFile.");
        return path;
    }

    internal const string Instructions = """
        Open the intended draft with PluginDev. Use its returned ContainerURL or api.Storage.getContainerAssetURL("pluginDraft", {}) with api.ContainerFS.
        Edit manifest.library with api.Library.modify using store "manifest" and key "root". Call finish() to commit the edit. Edit TypeScript through assets.
        ContainerFS.open returns an AssetURL string. Use try/finally and await api.ContainerFS.close(url) for each open, including reads. Before debugging, previewing, verifying or publishing, close every handle.
        """;

    private JsonObject State() => JsonValues.ParseObject(db.Get(Key) ?? "{}");

    internal bool HasHandle(string url) => IsHandle(url) && handles.ContainsKey(url);
    internal bool HasOpenFiles => !handles.IsEmpty;

    internal bool OwnsManaged(JsonObject args)
    {
        foreach (var key in new[] { "container", "file", "url" })
        {
            var value = args.GetString(key);
            if (value.Length == 0) continue;
            if (value == ContainerUrl ||
                value.StartsWith("minirp://files/" + containerId + "/", StringComparison.Ordinal) ||
                value.StartsWith(HandlePrefix, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private (string Path, string Asset) Handle(string url)
    {
        var state = State();
        var path = IsHandle(url) ? handles.GetValueOrDefault(url, "") : "";
        var asset = state.GetObject("files").GetString(path);
        return path.Length > 0 && asset.Length > 0 ? (path, asset) :
            throw new UnauthorizedAccessException("This draft file URL is closed or unavailable. Open the file again.");
    }

    private static string Source(string url) => "minirp://hooks/minirp.draft/file-" + url[HandlePrefix.Length..];

    internal PluginRuntime.AssetContent Open(string url)
    {
        var (path, asset) = Handle(url);
        return backing.Open(asset) with { Name = Path.GetFileName(path), ChangeEvent = Source(url) };
    }

    internal async Task<AgentLibraryBridge.Resource> OpenLibrary(string url, CancellationToken ct)
    {
        await fileGate.WaitAsync(ct);
        try
        {
            var (path, asset) = Handle(url);
            var resource = backing.Library(asset, () =>
            {
                if (Handle(url) != (path, asset)) throw new UnauthorizedAccessException("The draft file was replaced.");
            }, fileGate, (revision, size) => NotifyChange(path, revision, size));
            return resource with { AccessBinding = new("preset", preset) };
        }
        finally { fileGate.Release(); }
    }

    internal PluginRuntime.AssetWatchState Watch(string url)
    {
        var (_, asset) = Handle(url);
        var file = backing.Find(asset) ?? throw new FileNotFoundException("The draft file is unavailable.");
        return new(url, Source(url), file.GetString("id"), "write", file["size"]?.GetValue<long>());
    }

    internal FlowSession.Binding WatchFlow(string url, bool library = false)
    {
        var file = Handle(url);
        var context = LibraryAccessContext.Capture(new("preset", preset));
        if (library && !file.Path.EndsWith(".library", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a draft Library file.");
        void RequireAccess()
        {
            if (!HasHandle(url) || Handle(url) != file)
                throw new UnauthorizedAccessException("The draft file URL is closed or unavailable.");
            backing.RequireLibraryWatch(file.Asset, context);
        }
        var topic = changes.GetOrAdd(url, _ => new FlowTopic());
        try { RequireAccess(); }
        catch { RetireFlow(url); throw; }
        return new(topic, _ => RequireAccess(), mode =>
        {
            if (mode != "shared") throw new ArgumentException("Asset changes use SharedFlow.");
            RequireAccess();
        }, Project: library ? state => PluginRuntime.LibraryChange(url, state?.Revision) :
            state => PluginRuntime.AssetChange(state?.Value, state?.Revision));
    }

    private void RetireFlow(string url)
    {
        if (changes.TryRemove(url, out var topic)) topic.Retire();
    }

    private void NotifyChange(string path, string revision, long? size)
    {
        foreach (var (url, topic) in changes)
        {
            if (!handles.TryGetValue(url, out var opened) || opened != path) continue;
            topic.Emit(new JsonObject
            {
                ["url"] = url, ["source"] = Source(url), ["reason"] = "write", ["size"] = size
            }, null, revision);
        }
    }

    internal Task<JsonObject> Edit(string method, string url, JsonObject args, CancellationToken ct) =>
        Update(url, (asset, token) => backing.Edit(method, asset, args, token), ct);

    internal Task<JsonObject> Import(string url, Stream input, CancellationToken ct) =>
        Update(url, (asset, token) => backing.Import(asset, input, token), ct);

    private async Task<JsonObject> Update(string url, Func<string, CancellationToken, Task<JsonObject>> write, CancellationToken ct)
    {
        await fileGate.WaitAsync(ct);
        try
        {
            var (path, asset) = Handle(url);
            var before = backing.Find(asset).GetString("id");
            var result = await write(asset, ct);
            if (!changes.IsEmpty && backing.Find(asset) is { } updated && updated.GetString("id") is { Length: > 0 } after && before != after)
                NotifyChange(path, after, updated["size"]?.GetValue<long>());
            result["url"] = url;
            result["path"] = path;
            return result;
        }
        finally { fileGate.Release(); }
    }

    internal async Task<JsonNode?> Execute(string tool, JsonObject args, CancellationToken ct)
    {
        await fileGate.WaitAsync(ct);
        try
        {
            if (tool == "getContainer") return JsonValue.Create(ContainerUrl);
            if ((tool is "entries" or "getFile" or "getDirectory" || tool == "close" && args.GetString("url").Length == 0)
                && args.GetString("container") != ContainerUrl)
                throw new UnauthorizedAccessException("Choose the current container.");
            var state = await Files(ct);
            var files = state.GetObject("files");
            var opened = OpenFiles();
            var path = args.GetString("path");
            var url = args.GetString("url");
            switch (tool)
            {
                case "entries":
                    var offset = Math.Max(0, args.GetInt32("offset"));
                    var limit = Math.Clamp(args.GetInt32("limit", 20), 1, 50);
                    var page = files.OrderBy(item => item.Key, StringComparer.Ordinal).Skip(offset).Take(limit + 1).ToArray();
                    return new JsonObject
                    {
                        ["files"] = new JsonArray(page.Take(limit).Select(item => (JsonNode?)new JsonObject
                        {
                            ["path"] = item.Key, ["file"] = FileUrl(item.Key),
                            ["open_urls"] = new JsonArray(opened.Where(entry => JsonValues.GetText(entry.Value) == item.Key)
                                .Select(entry => (JsonNode?)JsonValue.Create(entry.Key)).ToArray())
                        }).ToArray()),
                        ["next_offset"] = page.Length > limit ? JsonValue.Create(offset + limit) : null
                    };
                case "getFile":
                    ValidatePath(path);
                    var source = args.GetString("source");
                    if (files.ContainsKey(path))
                    {
                        if (source.Length > 0) throw new IOException("File already exists.");
                    }
                    else
                    {
                        if (!args.GetBoolean("create")) throw new FileNotFoundException("File not found.");
                        if (files.Any(item => PathsConflict(item.Key, path))) throw new IOException("Conflicting file path.");
                        PluginRuntime.AssetContent empty = new("application/octet-stream", 0, token => PluginRuntime.ReadBytes([], token));
                        await StoreFile(state, path, source.Length > 0 ? open(source, new()) : empty, ct);
                    }
                    return JsonValue.Create(FileUrl(path));
                case "getDirectory":
                    if (path.Length == 0) return JsonValue.Create(FileUrl(""));
                    ValidatePath(path);
                    if (!files.Any(item => item.Key.StartsWith(path + "/", StringComparison.Ordinal)))
                        throw new DirectoryNotFoundException("Directory not found.");
                    return JsonValue.Create(FileUrl(path));
                case "stat":
                    var selected = args.GetString("file");
                    if (selected == FileUrl("")) return new JsonObject { ["path"] = "", ["kind"] = "directory", ["size"] = 0 };
                    path = FilePath(selected);
                    if (files.GetString(path) is { Length: > 0 } statAsset)
                    {
                        var content = backing.Find(statAsset) is null ? open(statAsset, new()) : backing.Open(statAsset);
                        return new JsonObject { ["path"] = path, ["kind"] = "file", ["size"] = content.Length };
                    }
                    if (files.Any(item => item.Key.StartsWith(path + "/", StringComparison.Ordinal)))
                        return new JsonObject { ["path"] = path, ["kind"] = "directory", ["size"] = 0 };
                    throw new FileNotFoundException("File not found.");
                case "rename":
                case "move":
                    if (args.GetString("file") == FileUrl("")) throw new UnauthorizedAccessException("The draft root cannot be renamed.");
                    path = FilePath(args.GetString("file"));
                    if (files.GetString(path) is not { Length: > 0 } renamedAsset)
                    {
                        if (files.Any(item => item.Key.StartsWith(path + "/", StringComparison.Ordinal)))
                            throw new IOException("Directory is not empty.");
                        throw new FileNotFoundException("File not found.");
                    }
                    var destination = tool == "rename" ? ContainerFS.RenameTarget(path, args.GetString("newName")) : args.GetString("path");
                    ValidatePath(destination);
                    if (handles.Values.Contains(path)) throw new IOException("The file is in use.");
                    if (destination != path && files.Any(item => PathsConflict(item.Key, destination))) throw new IOException("Conflicting file path.");
                    if (destination != path)
                    {
                        files.Remove(path);
                        files[destination] = renamedAsset;
                        db.WriteInternal((Key, JsonValues.Serialize(state)));
                    }
                    return JsonValue.Create(FileUrl(destination));
                case "open":
                    path = FilePath(args.GetString("file"));
                    var asset = files.GetString(path);
                    if (asset.Length == 0) throw new FileNotFoundException("File not found.");
                    var handle = await OpenFile(state, path, backing.Find(asset) is null ? open(asset, new()) : null, ct);
                    return JsonValues.Clone(handle["url"]);
                case "close":
                    if ((path.Length == 0) == (url.Length == 0))
                        throw new ArgumentException("Supply one open Asset URL or one file or directory path.");
                    if (url.Length > 0 && !IsHandle(url)) throw new ArgumentException("Use a draft file URL.");
                    if (path.Length > 0)
                    {
                        path = path.EndsWith('/') ? path[..^1] : path;
                        if (path != ".") ValidatePath(path);
                    }
                    var closed = Close(opened, item => url.Length > 0 ? item.Key == url :
                        path == "." || JsonValues.GetText(item.Value) == path ||
                        JsonValues.GetText(item.Value).StartsWith(path + "/", StringComparison.Ordinal));
                    return new JsonObject { ["closed"] = closed };
                case "remove":
                    path = FilePath(args.GetString("file"));
                    var matches = files.Where(item => item.Key == path).ToArray();
                    var paths = matches.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
                    Close(opened, item => paths.Contains(JsonValues.GetText(item.Value)));
                    foreach (var entry in matches) files.Remove(entry.Key);
                    var retired = matches.Select(entry => JsonValues.GetText(entry.Value)).Distinct()
                        .Where(asset => backing.Find(asset) is not null && !files.Any(entry => JsonValues.GetText(entry.Value) == asset))
                        .Select(backing.RemoveDraft);
                    db.WriteInternal([(Key, JsonValues.Serialize(state)), .. retired]);
                    return new JsonObject { ["removed"] = matches.Length };
                default:
                    throw new InvalidOperationException("Unknown plugin draft file tool.");
            }
        }
        finally { fileGate.Release(); }
    }

    private async Task<JsonObject> OpenFile(JsonObject state, string path, PluginRuntime.AssetContent? source, CancellationToken ct)
    {
        var url = HandlePrefix + WorkspaceIds.New();
        if (source is not null) await StoreFile(state, path, source, ct);
        handles[url] = path;
        return FileReference(path, url);
    }

    private JsonArray Close(JsonObject opened, Func<KeyValuePair<string, JsonNode?>, bool> predicate)
    {
        var closed = new JsonArray();
        foreach (var entry in opened.Where(predicate).ToArray())
        {
            closed.AddNode(FileReference(JsonValues.GetText(entry.Value), entry.Key));
            handles.TryRemove(entry.Key, out _);
            RetireFlow(entry.Key);
        }
        return closed;
    }

    internal async Task<JsonNode?> WithClosedFiles(Func<Task<JsonNode?>> action, CancellationToken ct)
    {
        await fileGate.WaitAsync(ct);
        try
        {
            var openFiles = OpenFiles();
            if (openFiles.Count > 0)
                throw new ToolFailure("Close every open draft file before running this operation.", "draft_files_open",
                    "execution", "For each entry in diagnostic.details.open_files use await api.ContainerFS.close(entry.url), then retry.",
                    new() { ["open_files"] = new JsonArray(openFiles.Select(item =>
                        (JsonNode?)new JsonObject { ["path"] = JsonValues.GetText(item.Value), ["url"] = AssetUrlValue.Write(item.Key) }).ToArray()) });
            return await action();
        }
        finally { fileGate.Release(); }
    }

    internal async Task Stage(string destination, CancellationToken ct)
    {
        var files = (await Files(ct)).GetObject("files");
        if (files.ContainsKey("manifest.json"))
            throw new InvalidDataException("Repair the legacy manifest.json or resolve conflicting manifests before building the draft.");
        if (files.Count >= 256) throw new InvalidDataException("The draft has too many files.");
        var entries = files.Select(entry =>
        {
            ValidatePath(entry.Key);
            var url = JsonValues.GetText(entry.Value);
            try { return (Path: entry.Key, Asset: backing.Find(url) is null ? open(url, new()) : backing.Open(url)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                throw new IOException($"The Asset for '{entry.Key}' is unavailable. Add an accessible Asset before building.", error);
            }
        }).ToArray();
        long total = 0;
        foreach (var (path, asset) in entries)
        {
            ct.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
            await foreach (var chunk in asset.Chunks(ct))
            {
                total += chunk.Length;
                if (total > PluginPackage.MaxPackageBytes - 65536) throw new InvalidDataException("The draft is too large.");
                await output.WriteAsync(chunk, ct);
            }
        }
    }

    private async Task<JsonObject> Files(CancellationToken ct)
    {
        var state = State();
        if (state["files"] is not JsonObject) state["files"] = new JsonObject();
        if (state.Remove("open")) Save(state); // Legacy handles died with their session.
        var files = state.GetObject("files");
        if (state.GetBoolean("initialized")) return await MigrateManifest(state, ct);
        var initial = Directory.Exists(LegacySource) ? LegacyFiles() : StarterFiles();
        foreach (var (path, source) in initial)
        {
            ct.ThrowIfCancellationRequested();
            if (files.ContainsKey(path)) continue;
            ValidatePath(path);
            if (files.Any(item => PathsConflict(item.Key, path)))
                throw new InvalidDataException("The legacy draft has conflicting file paths.");
            await StoreFile(state, path, source, ct);
        }
        state["initialized"] = true;
        Save(state);
        return await MigrateManifest(state, ct);
    }

    private async Task<JsonObject> MigrateManifest(JsonObject state, CancellationToken ct)
    {
        var files = state.GetObject("files");
        if (!files.ContainsKey("manifest.json")) return state;
        // Keep the original files accessible through ContainerFS for repair. Stage refuses
        // to build until the conflict is resolved and the manifest has been verified.
        if (files.ContainsKey(PluginPackage.ManifestFile) || handles.Values.Contains("manifest.json")) return state;
        var old = files.GetString("manifest.json");
        var asset = backing.Find(old) is null ? open(old, new()) : backing.Open(old);
        using var input = new MemoryStream();
        await foreach (var chunk in asset.Chunks(ct))
        {
            if (input.Length + chunk.Length > PluginPackage.ManifestLimit) return state;
            input.Write(chunk);
        }
        ct.ThrowIfCancellationRequested();
        JsonObject document;
        try
        {
            if (StrictJson.Parse(input.GetBuffer().AsSpan(0, (int)input.Length)) is not JsonObject parsed) return state;
            document = parsed;
        }
        catch (System.Text.Json.JsonException) { return state; }
        var owner = document.GetString("presetId");
        if (owner.Length > 0 && owner != preset)
        {
            try
            {
                if (WorkspaceIds.Preset(owner) == preset) document["presetId"] = preset;
            }
            catch (ArgumentException) { return state; }
        }
        var bytes = LibraryDb.Document("manifest", document);
        if (!JsonNode.DeepEquals(document, LibraryDb.ReadDocument("manifest", bytes)))
            throw new InvalidDataException("Manifest migration verification failed.");
        state["legacyManifest"] = old;
        files.Remove("manifest.json");
        await StoreFile(state, PluginPackage.ManifestFile, ManifestAsset(bytes), ct);
        return state;
    }

    private static PluginRuntime.AssetContent ManifestAsset(byte[] bytes) =>
        new("application/vnd.sqlite3", bytes.Length, ct => PluginRuntime.ReadBytes(bytes, ct));

    private Task<JsonObject> StoreFile(JsonObject state, string path, PluginRuntime.AssetContent source, CancellationToken ct) =>
        backing.Create(new() { ["name"] = Path.GetFileName(path) }, source, ct, asset =>
        {
            state.GetObject("files")[path] = asset;
            return (Key, JsonValues.Serialize(state));
        });

    private void Save(JsonObject state) => db.Write(Key, JsonValues.Serialize(state), internalWrite: true);

    private IEnumerable<(string Path, PluginRuntime.AssetContent Asset)> StarterFiles()
    {
        var manifest = LibraryDb.Document("manifest", new JsonObject
        {
            ["id"] = "draft-" + id, ["packageName"] = PluginDevelopmentProject.DraftPackageName(id), ["name"] = name,
            ["presetId"] = preset, ["apiVersion"] = 2, ["entry"] = "index.ts",
            ["actions"] = new JsonObject { ["handlers"] = new JsonObject() }
        });
        yield return (PluginPackage.ManifestFile, ManifestAsset(manifest));
        yield return ("index.ts", Text("globalThis.handlers = {};\n", "text/typescript"));

        static PluginRuntime.AssetContent Text(string value, string mime)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            return new(mime, bytes.Length, ct => PluginRuntime.ReadBytes(bytes, ct));
        }
    }

    private IEnumerable<(string Path, PluginRuntime.AssetContent Asset)> LegacyFiles()
    {
        if ((File.GetAttributes(LegacySource) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Links are unavailable in plugin projects.");
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(LegacySource, "*", options))
        {
            var path = Path.GetRelativePath(LegacySource, file).Replace('\\', '/');
            ValidatePath(path);
            var mime = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".json" => "application/json",
                ".js" or ".mjs" => "text/javascript",
                ".ts" or ".mts" => "text/typescript",
                ".xml" => "application/xml",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp",
                ".gif" => "image/gif",
                ".svg" => "image/svg+xml",
                ".pdf" => "application/pdf",
                ".wasm" => "application/wasm",
                ".zip" => "application/zip",
                _ => "text/plain"
            };
            yield return (path, PluginRuntime.OpenSample(file, mime, Path.GetFileName(path)));
        }
    }

    private static JsonObject FileReference(string path, string url) => new() { ["path"] = path, ["url"] = url };

    private static bool PathsConflict(string left, string right) =>
        left.Equals(right, StringComparison.OrdinalIgnoreCase) ||
        left.StartsWith(right + "/", StringComparison.OrdinalIgnoreCase) ||
        right.StartsWith(left + "/", StringComparison.OrdinalIgnoreCase);

    private static void ValidatePath(string path)
    {
        if (!PluginPackage.SafePath(path) || path.Equals(PluginSignature.EntryName, StringComparison.OrdinalIgnoreCase) ||
            path.Split('/').Any(IsWindowsAlias))
            throw new ArgumentException("Use a portable relative path inside the plugin package.");
    }

    private static bool IsWindowsAlias(string component)
    {
        var stem = component.Split('.', 2)[0].ToUpperInvariant();
        return component.EndsWith('.') || stem is "CON" or "PRN" or "AUX" or "NUL" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            char.IsAsciiDigit(stem[3]);
    }
}
