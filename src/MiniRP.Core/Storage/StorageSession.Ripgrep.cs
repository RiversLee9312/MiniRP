using System.IO.Enumeration;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class StorageSession
{
    // Agent-owned handles use the same validation and version checks as plugin
    // storage. The caller supplies the authorized snapshot and atomic writer.
    internal static (JsonObject Result, byte[]? Updated) RipgrepImage(byte[] data, JsonObject args, bool replace, CancellationToken ct,
        Action<string, JsonObject>? validate = null)
    {
        var results = new Results(args);
        byte[]? updated;
        if (data.AsSpan().StartsWith("SQLite format 3\0"u8))
        {
            using var library = replace ? LibraryDb.EditImage(data) : LibraryDb.ReadImage(data);
            SearchRecords(library, "", args, replace, results, null, ct, validate);
            if (replace && !args.GetBoolean("dryRun")) { library.Commit(); updated = library.Image(); }
            else { library.Abort(); updated = null; }
        }
        else updated = SearchBytes(data, "", args, replace, results, ct);
        if (results.Total > 0) results.AddFile("", results.Total, args.GetString("asset"));
        return (results.Finish(replace), updated);
    }

    internal static JsonObject RipgrepLibrary(LibraryDb library, JsonObject args, bool replace, Action<bool>? authorize, Action<string, JsonObject>? validate, CancellationToken ct)
    {
        var results = new Results(args);
        SearchRecords(library, "", args, replace, results, null, ct, validate);
        if (replace && !args.GetBoolean("dryRun"))
        {
            ct.ThrowIfCancellationRequested();
            authorize?.Invoke(true);
            library.Commit();
        }
        else library.Abort();
        if (results.Total > 0) results.AddFile("", results.Total, args.GetString("asset"));
        return results.Finish(replace);
    }
    private sealed class Results(JsonObject request)
    {
        private readonly int limit = request.GetInt32("limit", 100);
        private readonly int offset = request.GetInt32("offset");
        private readonly JsonArray matches = [];
        private readonly JsonArray files = [];
        internal int Total, Files, Changes;

        internal void AddFile(string path, int count, string asset = "")
        {
            if (Files >= offset && files.Count < limit)
            {
                var item = new JsonObject { ["count"] = count };
                if (path.Length > 0) item["path"] = path;
                else if (asset.Length > 0) item["asset"] = asset;
                files.Add((JsonNode)item);
            }
            Files++;
        }

        internal void Search(string? text, byte[]? bytes, JsonObject location, CancellationToken ct)
        {
            var query = Query();
            var page = text is not null ? RipgrepEngine.Search(text, query, ct) : RipgrepEngine.Search(bytes!, query, ct);
            AddPage(page, location);
        }

        internal JsonObject Query()
        {
            if (limit is < 1 or > 10000 || offset < 0) throw new ArgumentException("Invalid search page.");
            var query = (JsonObject)request.DeepClone();
            query["offset"] = Math.Max(0, offset - Total);
            query["limit"] = Math.Max(1, limit - matches.Count);
            if (matches.Count == limit) query["mode"] = "count";
            return query;
        }

        internal void AddPage(JsonObject page, JsonObject location)
        {
            Total = checked(Total + page.GetInt32("total"));
            foreach (var item in page.GetArray("matches").OfType<JsonObject>())
            {
                var match = (JsonObject)item.DeepClone();
                foreach (var pair in location) match[pair.Key] = pair.Value?.DeepClone();
                matches.AddNode(match);
            }
        }

        internal JsonObject Finish(bool replace)
        {
            if (replace) return new() { ["changes"] = Changes };
            var result = new JsonObject { ["matches"] = matches, ["total"] = Total };
            if (request.GetString("mode") == "files")
            {
                result["files"] = files; result["fileCount"] = Files;
                if ((long)offset + files.Count < Files) result["nextOffset"] = offset + files.Count;
            }
            else if (matches.Count > 0 && matches.Count + offset < Total) result["nextOffset"] = matches.Count + offset;
            return result;
        }
    }

    internal async Task<JsonObject> Ripgrep(JsonObject args, bool replace,
        Func<string, PluginRuntime.AssetContent> resolve, CancellationToken ct, Action<string>? authorize = null)
    {
        var path = args.GetString("path");
        var asset = args.GetString("asset");
        if (SearchCache.IsManagedLibraryUrl(asset) || AgentLibraryBridge.IsLocator(asset))
            throw new UnauthorizedAccessException("This managed Library is only available through Library scopes.");
        if (args.ContainsKey("path") == args.ContainsKey("asset") || (path.Length == 0 && asset.Length == 0) ||
            args.ContainsKey("string") || args.ContainsKey("blob"))
            throw new ArgumentException("Specify exactly one AssetURL or PathURL.");
        var results = new Results(args);
        if (asset.Length != 0)
            await Process(asset, "", "", args, results);
        else
        {
            var pending = new Stack<string>();
            pending.Push(path);
            var targets = new List<(string Url, string Name, JsonObject Request)>();
            var assigned = 0;
            while (pending.TryPop(out var url))
            {
                ct.ThrowIfCancellationRequested();
                var info = await Call("containerFS.stat", new() { ["url"] = url }, ct);
                var name = info.GetString("path");
                if (info.GetString("kind") == "directory")
                {
                    var container = mountedFiles.TryGetValue(url, out var mount) ? mount.Container :
                        workspaceFiles.ContainsKey(url) ? workspace!.Url : fs.Container(owner);
                    var entries = (JsonArray)(await Call("containerFS.list", new() { ["url"] = container, ["path"] = name }, ct))!;
                    foreach (var entry in entries.Reverse()) pending.Push(entry.GetString("url"));
                    continue;
                }
                bool Matches(string filter) => args.GetArray(filter).Any(pattern =>
                    FileSystemName.MatchesSimpleExpression(JsonValues.GetText(pattern), name, false));
                if (Matches("exclude") || args.GetArray("include").Count > 0 && !Matches("include")) continue;
                var request = args;
                if (replace)
                {
                    var edits = new JsonArray();
                    foreach (var edit in args.GetArray("edits"))
                        if (edit.GetString("path", path) == url) edits.AddNode(edit!.DeepClone());
                    if (edits.Count == 0) continue;
                    assigned += edits.Count;
                    request = (JsonObject)args.DeepClone();
                    request["edits"] = edits;
                }
                targets.Add((url, name, request));
            }
            if (replace && (assigned == 0 || assigned != args.GetArray("edits").Count))
                throw new ArgumentException("Each directory edit needs an included file PathURL.");
            if (replace && targets.Count > 1 && !args.GetBoolean("dryRun"))
            {
                foreach (var target in targets)
                {
                    var handle = JsonValues.GetText(await Call("containerFS.open", new() { ["url"] = target.Url,
                        ["access"] = new JsonArray("read", "write") }, ct));
                    try
                    {
                        var preview = (JsonObject)target.Request.DeepClone(); preview["dryRun"] = true;
                        try { await Process(handle, target.Url, target.Name, preview, new Results(preview)); }
                        catch (Exception error) when (error is not OperationCanceledException)
                        { throw new IOException("Ripgrep preflight failed for " + target.Url, error); }
                    }
                    finally { await Call("containerFS.close", new() { ["url"] = handle }, CancellationToken.None); }
                }
            }
            foreach (var target in targets)
            {
                var open = new JsonObject { ["url"] = target.Url, ["access"] = replace ? new JsonArray("read", "write") : new JsonArray("read") };
                var handle = JsonValues.GetText(await Call("containerFS.open", open, ct));
                try
                {
                    try { await Process(handle, target.Url, target.Name, target.Request, results); }
                    catch (Exception error) when (replace && error is not OperationCanceledException)
                    { throw new IOException("Ripgrep commit failed for " + target.Url + "; earlier files may already be committed.", error); }
                }
                finally { await Call("containerFS.close", new() { ["url"] = handle }, CancellationToken.None); }
            }
        }
        return results.Finish(replace);

        async Task Process(string url, string file, string name, JsonObject request, Results collector)
        {
            var before = collector.Total;
            var opened = Owns(url) && !outputs.ContainsKey(url)
                ? Resolve(url, replace ? ResourceAccess.Read | ResourceAccess.Write : ResourceAccess.Read) : null;
            if (replace && opened is null) throw new UnauthorizedAccessException("Read-only asset.");
            var library = name.EndsWith(".library", StringComparison.OrdinalIgnoreCase) ||
                opened is not null && (opened.Managed is not null || opened.Database is not null ||
                (opened.Remote is null ? fs.IsLibrary(owner, opened.File) :
                    workspaceFiles[opened.File.File].EndsWith(".library", StringComparison.OrdinalIgnoreCase)));
            if (library)
                await SearchLibrary(url, file, request, replace, collector, ct);
            else
            {
                var content = resolve(url);
                if (content.IsLibrary && opened is null)
                {
                    using var db = await LibraryDb.ReadSnapshot(fs.TemporaryDirectory, content, ct);
                    SearchRecords(db, file, request, false, collector, null, ct);
                    if (authorize is null) _ = resolve(url);
                    else authorize(url);
                    if (collector.Total > before) collector.AddFile(file, collector.Total - before, url);
                    return;
                }
                if (!content.IsLibrary && !replace && await RipgrepStream.TrySearch(content, collector.Query(), ct) is { } streamed)
                {
                    var location = new JsonObject();
                    if (file.Length > 0) location["path"] = file;
                    collector.AddPage(streamed, location);
                    if (collector.Total > before) collector.AddFile(file, collector.Total - before, file.Length == 0 ? request.GetString("asset") : "");
                    return;
                }
                if (!content.IsLibrary && replace && RipgrepEngine.CanStreamRanges(request))
                {
                    async Task Apply(Stream output, CancellationToken token)
                    {
                        var changes = await RipgrepEngine.WriteRanges(content, output, request, token);
                        collector.Changes = checked(collector.Changes + changes);
                    }
                    if (request.GetBoolean("dryRun")) await Apply(Stream.Null, ct);
                    else await WriteVersion(opened!, Apply, ct);
                    return;
                }
                var data = await LibraryDb.ReadBytes(content, MessageAttachments.MaxAssetBytes, ct);
                var sqlite = data.AsSpan().StartsWith("SQLite format 3\0"u8);
                if (content.IsLibrary && !sqlite) throw new InvalidDataException("Expected a MiniRP library.");
                if (sqlite)
                {
                    if (opened is null)
                    {
                        using var db = LibraryDb.ReadImage(data);
                        SearchRecords(db, file, request, false, collector, null, ct);
                    }
                    else await SearchLibrary(url, file, request, replace, collector, ct);
                }
                else
                {
                    var updated = SearchBytes(data, file, request, replace, collector, ct);
                    if (updated is not null && !request.GetBoolean("dryRun"))
                        await PrepareWrite(url)(new MemoryStream(updated, writable: false), ct);
                }
            }
            if (collector.Total > before) collector.AddFile(file, collector.Total - before, file.Length == 0 ? request.GetString("asset") : "");
        }
    }

    internal static void VerifyVersion(JsonNode? request, string version)
    {
        if (request is JsonObject obj && obj.ContainsKey("version") && obj.GetString("version") != version)
            throw new IOException("The resource changed. Search again before editing.");
    }

    private static byte[]? SearchBytes(byte[] data, string file, JsonObject request, bool replace, Results results, CancellationToken ct)
    {
        var version = Convert.ToHexStringLower(ContentHash.Compute(data));
        VerifyVersion(request, version);
        var binary = request["pattern"] is JsonObject;
        foreach (var edit in request.GetArray("edits"))
        {
            VerifyVersion(edit, version);
            binary |= edit?["find"] is JsonObject || edit?["expect"] is JsonObject || edit?["replace"] is JsonObject;
            if (edit is JsonObject obj && (obj.ContainsKey("store") || obj.ContainsKey("pointer") || obj.ContainsKey("key")))
                throw new ArgumentException("Library edit on a plain file.");
        }
        var (encoding, skip) = binary ? (Encoding.UTF8, 0) : AssetText.Resolve(data, request);
        var text = binary ? null : encoding.GetString(data.AsSpan(skip));
        if (!replace)
        {
            var location = new JsonObject { ["version"] = version };
            if (file.Length != 0) location["path"] = file;
            results.Search(text, data, location, ct);
            return null;
        }
        if (binary)
        {
            var (bytes, count) = RipgrepEngine.Replace(data, request, ct);
            results.Changes += count;
            return bytes;
        }
        var (value, changes) = RipgrepEngine.Replace(text!, request, ct);
        results.Changes += changes;
        return [.. data.AsSpan(0, skip), .. encoding.GetBytes(value)];
    }
}
