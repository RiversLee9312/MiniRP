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

    public void Dispose()
    {
        handles.Clear();
        lease.Dispose();
        fileGate.Dispose();
    }

    private JsonObject OpenFiles() => new(handles.Select(entry =>
        KeyValuePair.Create<string, JsonNode?>(entry.Key, JsonValue.Create(entry.Value))));

    private const string KeyPrefix = "_context/plugin-project-assets/";
    private readonly SemaphoreSlim fileGate = new(1);
    private string Key => KeyPrefix + id;
    private string LegacySource => Path.Combine(root, "source");

    internal static bool ContainsAsset(MemoryDb db, string url) =>
        db.Query("SELECT content FROM entries WHERE key GLOB ?", KeyPrefix + "*").Any(row =>
            JsonValues.ParseObject(row["content"]).GetObject("files").Any(file => JsonValues.GetText(file.Value) == url));

    internal static void RequireWritable(MemoryDb db, string url)
    {
        if (ContainsAsset(db, url))
            throw new UnauthorizedAccessException("Plugin draft Assets are read-only for PresetAgent. Send the change to the project's PluginAgent.");
    }

    private const string HandlePrefix = "minirp://assets/minirp.draft/file-";
    private readonly AgentAssetStorage backing = storage.ForDraft();

    internal static bool IsHandle(string url) => url.StartsWith(HandlePrefix, StringComparison.Ordinal) &&
        WorkspaceIds.IsValid(url[HandlePrefix.Length..]);

    private string ContainerUrl => "minirp://containers/" + id;
    private string FileUrl(string path) => "minirp://files/" + id + "/" + Uri.EscapeDataString(path);

    private string FilePath(string file)
    {
        var prefix = "minirp://files/" + id + "/";
        if (!file.StartsWith(prefix, StringComparison.Ordinal)) throw new UnauthorizedAccessException("Choose a file in this container.");
        var path = Uri.UnescapeDataString(file[prefix.Length..]);
        ValidatePath(path);
        if (file != FileUrl(path)) throw new ArgumentException("Use the FileURL returned by getFile.");
        return path;
    }

    internal const string Instructions = """
        Get the project ContainerURL with getContainer({}). Use skills.containerFS to list, create, open and close files.
        Edit manifest.library with skills.library.transaction using store "manifest" and key "root". Edit TypeScript through assets.
        Close all open files before debugging, previewing, verifying or publishing.
        """;

    internal static JsonArray Definitions() => new(
        Tools.Define("getContainer", "Return the current plugin draft ContainerURL.", new()));

    internal AgentSkill ContainerSkill(AgentAssetWatches? watches) => new("containerFS",
        "Manage files through a ContainerURL, FileURL and open AssetURL.", new JsonArray(
            Tools.Define("entries", "List paths, FileURLs and open handles in a container.",
                new() { ["container"] = Tools.String(), ["offset"] = Tools.Integer(), ["limit"] = Tools.Integer() }, "container"),
            Tools.Define("getFile", "Get a FileURL by path. Set create to create missing files, optionally copying a source Asset.",
                new() { ["container"] = Tools.String(), ["path"] = Tools.String(), ["create"] = Tools.Boolean(), ["source"] = Tools.String() },
                "container", "path"),
            Tools.Define("open", "Open a FileURL and return a writable AssetURL.", new() { ["file"] = Tools.String() }, "file"),
            Tools.Define("close", "Close an AssetURL, or supply a container and relative path. Use . to close all.",
                new() { ["url"] = Tools.String(), ["container"] = Tools.String(), ["path"] = Tools.String() }),
            Tools.Define("remove", "Remove a FileURL and invalidate all its handles.", new() { ["file"] = Tools.String() }, "file")),
        (method, args, ct) => Execute(method, args, ct, watches is null ? null : watches.Remove), Required: true,
        Instructions: "Use getFile({container,path}) then open({file}) to obtain an AssetURL. Use assets for bytes and library for databases. Close with close({url}).");

    private JsonObject State() => JsonValues.ParseObject(db.Get(Key) ?? "{}");

    internal bool HasHandle(string url) => IsHandle(url) && handles.ContainsKey(url);

    private (string Path, string Asset) Handle(string url)
    {
        var state = State();
        var path = IsHandle(url) ? handles.GetValueOrDefault(url, "") : "";
        var asset = state.GetObject("files").GetString(path);
        return path.Length > 0 && asset.Length > 0 ? (path, asset) :
            throw new UnauthorizedAccessException("This draft file URL is closed or unavailable. Open the file again.");
    }

    private static string Source(string url) => "minirp://hooks/minirp.draft/file-" + url[HandlePrefix.Length..];

    internal PluginRuntime.AssetContent Open(string url) => backing.Open(Handle(url).Asset) with { ChangeEvent = Source(url) };

    internal PluginRuntime.AssetWatchState Watch(string url)
    {
        var (_, asset) = Handle(url);
        var file = backing.Find(asset) ?? throw new FileNotFoundException("The draft file is unavailable.");
        return new(url, Source(url), file.GetString("id"), "write", file["size"]?.GetValue<long>());
    }

    internal Task<JsonObject> Edit(string method, string url, JsonObject args, CancellationToken ct) =>
        Update(url, (asset, token) => backing.Edit(method, asset, args, token), ct);

    internal async Task<JsonObject> Transaction(string url, JsonObject args, CancellationToken ct)
    {
        await fileGate.WaitAsync(ct);
        try
        {
            var (_, asset) = Handle(url);
            return await LibraryDb.Batch(backing.Open(asset), args, (input, token) => backing.Import(asset, input, token), ct);
        }
        finally { fileGate.Release(); }
    }

    internal Task<JsonObject> Import(string url, Stream input, CancellationToken ct) =>
        Update(url, (asset, token) => backing.Import(asset, input, token), ct);

    private async Task<JsonObject> Update(string url, Func<string, CancellationToken, Task<JsonObject>> write, CancellationToken ct)
    {
        await fileGate.WaitAsync(ct);
        try
        {
            var (path, asset) = Handle(url);
            var result = await write(asset, ct);
            result["url"] = url;
            result["path"] = path;
            return result;
        }
        finally { fileGate.Release(); }
    }

    internal async Task<JsonNode?> Execute(string tool, JsonObject args, CancellationToken ct, Action<string>? unwatch = null)
    {
        await fileGate.WaitAsync(ct);
        try
        {
            if (tool == "getContainer") return JsonValue.Create(ContainerUrl);
            if ((tool is "entries" or "getFile" || tool == "close" && args.GetString("url").Length == 0)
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
                    foreach (var entry in closed) unwatch?.Invoke(entry.GetString("url"));
                    return new JsonObject { ["closed"] = closed };
                case "remove":
                    path = FilePath(args.GetString("file"));
                    var matches = files.Where(item => item.Key == path).ToArray();
                    var paths = matches.Select(item => item.Key).ToHashSet(StringComparer.Ordinal);
                    var revoked = Close(opened, item => paths.Contains(JsonValues.GetText(item.Value)));
                    foreach (var entry in matches) files.Remove(entry.Key);
                    var retired = matches.Select(entry => JsonValues.GetText(entry.Value)).Distinct()
                        .Where(asset => backing.Find(asset) is not null && !files.Any(entry => JsonValues.GetText(entry.Value) == asset))
                        .Select(backing.RemoveDraft);
                    db.WriteInternal([(Key, JsonValues.Serialize(state)), .. retired]);
                    foreach (var entry in revoked) unwatch?.Invoke(entry.GetString("url"));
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
                    "execution", "Use containerFS.close({url}) or containerFS.close({container,path: \".\"}) to close all open files.",
                    new() { ["open_files"] = new JsonArray(openFiles.Select(item =>
                        (JsonNode?)FileReference(JsonValues.GetText(item.Value), item.Key)).ToArray()) });
            return await action();
        }
        finally { fileGate.Release(); }
    }

    internal async Task Stage(string destination, CancellationToken ct)
    {
        var files = (await Files(ct)).GetObject("files");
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
        if (files.ContainsKey(PluginPackage.ManifestFile)) throw new InvalidDataException("Conflicting draft manifests.");
        var old = files.GetString("manifest.json");
        var asset = backing.Find(old) is null ? open(old, new()) : backing.Open(old);
        using var input = new MemoryStream();
        await foreach (var chunk in asset.Chunks(ct))
        {
            if (input.Length + chunk.Length > PluginPackage.ManifestLimit) throw new InvalidDataException("Draft manifest too large.");
            input.Write(chunk);
        }
        input.Position = 0;
        var document = (await JsonNode.ParseAsync(input, cancellationToken: ct))!.AsObject();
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
            ["id"] = "draft-" + id, ["packageName"] = "local.minirp.p" + id, ["name"] = name,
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
