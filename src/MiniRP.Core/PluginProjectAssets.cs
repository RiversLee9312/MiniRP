using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PluginProjectAssets(string root, string id, string preset, string name,
    MemoryDb db, AgentAssetStorage storage, Func<string, JsonObject, PluginRuntime.AssetContent> open)
{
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

    internal const string Instructions = """
        Use plugin_file_list to find paths and open URLs. Use plugin_file_open(path) to get a writable Asset URL for an existing file.
        To add a file, create or find a source Asset and call plugin_file_add(path, url). It copies the bytes into the draft and opens the new file.
        Use assets to read, edit or watch open file URLs. Close each URL when done, or close by path to close every URL for a file or directory.
        Close "." to close every file before debugging, previewing, verifying or publishing. Removing a draft path keeps the original source Asset.
        """;

    internal static JsonArray Definitions() => new(
        Tools.Define("plugin_file_list", "List draft paths and their currently open Asset URLs. Use next_offset for more files.",
            new() { ["offset"] = Tools.Integer(), ["limit"] = Tools.Integer() }),
        Tools.Define("plugin_file_add", "Copy an existing Asset URL into a new relative draft path and return its open file URL.",
            new() { ["path"] = Tools.String(), ["url"] = Tools.String() }, "path", "url"),
        Tools.Define("plugin_file_open", "Open an existing draft file for reading, writing, and watching. Returns a new Asset URL.",
            new() { ["path"] = Tools.String() }, "path"),
        Tools.Define("plugin_file_close", "Close one open Asset URL or all URLs for a relative file or directory path. Use . to close all files.",
            new() { ["path"] = Tools.String(), ["url"] = Tools.String() }),
        Tools.Define("plugin_file_remove", "Remove a file from the draft by path or open Asset URL. The original source Asset is kept.",
            new() { ["path"] = Tools.String(), ["url"] = Tools.String() }));

    private JsonObject State() => JsonValues.ParseObject(db.Get(Key) ?? "{}");

    internal bool HasHandle(string url) => IsHandle(url) && State().GetObject("open").ContainsKey(url);

    private (string Path, string Asset) Handle(string url)
    {
        var state = State();
        var path = IsHandle(url) ? state.GetObject("open").GetString(url) : "";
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
            var state = await Files(ct);
            var files = state.GetObject("files");
            var opened = state.GetObject("open");
            var path = args.GetString("path");
            var url = args.GetString("url");
            switch (tool)
            {
                case "plugin_file_list":
                    var offset = Math.Max(0, args.GetInt32("offset"));
                    var limit = Math.Clamp(args.GetInt32("limit", 20), 1, 50);
                    var page = files.OrderBy(item => item.Key, StringComparer.Ordinal).Skip(offset).Take(limit + 1).ToArray();
                    return new JsonObject
                    {
                        ["files"] = new JsonArray(page.Take(limit).Select(item => (JsonNode?)new JsonObject
                        {
                            ["path"] = item.Key,
                            ["open_urls"] = new JsonArray(opened.Where(entry => JsonValues.GetText(entry.Value) == item.Key)
                                .Select(entry => (JsonNode?)JsonValue.Create(entry.Key)).ToArray())
                        }).ToArray()),
                        ["next_offset"] = page.Length > limit ? JsonValue.Create(offset + limit) : null
                    };
                case "plugin_file_add":
                    ValidatePath(path);
                    if (url.Length == 0 || args.ContainsKey("text") || args.ContainsKey("mime"))
                        throw new ArgumentException("Supply a path and an existing Asset URL.");
                    if (files.Any(item => PathsConflict(item.Key, path)))
                        throw new ArgumentException("The draft path conflicts with an existing path. Remove the existing file first.");
                    return await OpenFile(state, path, open(url, new()), ct);
                case "plugin_file_open":
                    ValidatePath(path);
                    var asset = files.GetString(path);
                    if (asset.Length == 0) throw new FileNotFoundException("The draft has no file at that path.");
                    return await OpenFile(state, path, backing.Find(asset) is null ? open(asset, new()) : null, ct);
                case "plugin_file_close":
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
                    Save(state);
                    foreach (var entry in closed) unwatch?.Invoke(entry.GetString("url"));
                    return new JsonObject { ["closed"] = closed };
                case "plugin_file_remove":
                    if (path.Length > 0) ValidatePath(path);
                    if (path.Length == 0 && url.Length == 0) throw new ArgumentException("Supply a draft file path or URL.");
                    var selected = opened.GetString(url);
                    var matches = files.Where(item => (path.Length == 0 || item.Key == path) &&
                        (url.Length == 0 || item.Key == selected || JsonValues.GetText(item.Value) == url)).ToArray();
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
        state.GetObject("open")[url] = path;
        if (source is null) Save(state);
        else await StoreFile(state, path, source, ct);
        return FileReference(path, url);
    }

    private static JsonArray Close(JsonObject opened, Func<KeyValuePair<string, JsonNode?>, bool> predicate)
    {
        var closed = new JsonArray();
        foreach (var entry in opened.Where(predicate).ToArray())
        {
            closed.AddNode(FileReference(JsonValues.GetText(entry.Value), entry.Key));
            opened.Remove(entry.Key);
        }
        return closed;
    }

    internal async Task<JsonNode?> WithClosedFiles(Func<Task<JsonNode?>> action, CancellationToken ct)
    {
        await fileGate.WaitAsync(ct);
        try
        {
            var openFiles = State().GetObject("open");
            if (openFiles.Count > 0)
                throw new ToolFailure("Close every open draft file before running this operation.", "draft_files_open",
                    "execution", "Use plugin_file_close with a URL, path or . to close all open files.",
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
        if (state["open"] is not JsonObject) state["open"] = new JsonObject();
        if (state.GetBoolean("initialized")) return state;
        var files = state.GetObject("files");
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
        return state;
    }

    private Task<JsonObject> StoreFile(JsonObject state, string path, PluginRuntime.AssetContent source, CancellationToken ct) =>
        backing.Create(new() { ["name"] = Path.GetFileName(path) }, source, ct, asset =>
        {
            state.GetObject("files")[path] = asset;
            return (Key, JsonValues.Serialize(state));
        });

    private void Save(JsonObject state) => db.Write(Key, JsonValues.Serialize(state), internalWrite: true);

    private IEnumerable<(string Path, PluginRuntime.AssetContent Asset)> StarterFiles()
    {
        var manifest = JsonValues.Serialize(new JsonObject
        {
            ["id"] = "draft-" + id, ["packageName"] = "local.minirp.p" + id, ["name"] = name,
            ["presetId"] = preset, ["apiVersion"] = 2, ["entry"] = "index.js",
            ["actions"] = new JsonObject { ["handlers"] = new JsonObject() }
        });
        yield return ("manifest.json", Text(manifest, "application/json"));
        yield return ("index.js", Text("globalThis.handlers = {};\n", "text/javascript"));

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
