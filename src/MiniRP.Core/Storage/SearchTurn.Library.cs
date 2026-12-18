using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class SearchTurn
{
    internal static LibraryDb ResearchProjection(JsonObject basis, Func<string, JsonObject> entry, CancellationToken ct)
    {
        var db = new LibraryDb(":memory:", true);
        try
        {
            db.LimitProjectionSize();
            db.Begin([], "versionchange", 1);
            db.CreateStore("queries", new());
            db.CreateStore("pages", new());
            RefreshProjection(db, new(), basis, entry, [], ct);
            db.Commit();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    // Rebuild only changed previews. External edits can replace a payload
    // without changing its URL, so compare the referenced revisions too.
    private static void RefreshProjection(LibraryDb db, JsonObject before, JsonObject after,
        Func<string, JsonObject> entry, HashSet<(string Store, string Key)> pending, CancellationToken ct)
    {
        bool Unchanged(JsonNode? reference)
        {
            var id = ResearchAssets.CachedReference(reference);
            return JsonNode.DeepEquals(before[ResearchAssets.Index]?[id], after[ResearchAssets.Index]?[id]);
        }
        foreach (var (store, section) in new[] { ("pages", "pages"), ("queries", "search_cache") })
        {
            var previous = store == "pages" ? ResearchAssets.PageIndex(before) : before.GetObject(section);
            var current = store == "pages" ? ResearchAssets.PageIndex(after) : after.GetObject(section);
            foreach (var (key, _) in previous)
            {
                ct.ThrowIfCancellationRequested();
                if (!current.ContainsKey(key)) db.Delete(store, ResearchKey(store, key));
            }
            foreach (var (key, value) in current)
            {
                ct.ThrowIfCancellationRequested();
                if (!pending.Contains((store, key)) && JsonNode.DeepEquals(previous[key], value) &&
                    (store == "pages" ? Unchanged(value) : value!.AsArray().All(Unchanged))) continue;
                db.Put(store, ResearchKey(store, key), store == "pages" ? entry(ResearchAssets.CachedReference(value)) :
                    new JsonArray(value!.AsArray().Select(item => (JsonNode?)entry(ResearchAssets.CachedReference(item))).ToArray()));
            }
        }
    }

    private static JsonNode ResearchKey(string store, string key) =>
        store == "pages" ? WebUrl.Parse(key)?.ToJson() ?? throw new InvalidDataException("Invalid research page address.")
            : JsonValue.Create(key)!;

    internal static void ValidateResearchKey(string method, JsonObject args)
    {
        if (args.GetString("store") != "pages") return;
        if (method is "get" or "add" or "put" or "delete")
            _ = SkillUrlValue.Read(args["key"], "web");
        if (method is "scan" or "count")
            foreach (var bound in new[] { "only", "lower", "upper", "afterKey", "afterPrimaryKey" })
                if (args.GetObject("options").ContainsKey(bound))
                    _ = SkillUrlValue.Read(args.GetObject("options")[bound], "web");
    }

    // Cache records contain references and bounded previews. The content store stays
    // authoritative for full pages. Only a ref issued by this turn can reuse a body.
    internal AgentLibraryBridge.Resource OpenResearch(Action<bool> authorize, CancellationToken token)
    {
        authorize(false);
        var pending = new HashSet<(string Store, string Key)>();
        JsonObject basis = new();
        LibraryDb Snapshot(LibraryDb? existing, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var current = shared?.Read() ?? State;
            var snapshot = new JsonObject();
            foreach (var section in CacheSections) snapshot[section] = current[section]?.DeepClone();
            var source = new ResearchAssets(workspace, snapshot);
            var references = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (id, url) in documents) references[url] = id;
            JsonObject Entry(string url)
            {
                ct.ThrowIfCancellationRequested();
                if (!references.TryGetValue(url, out var id)) references[url] = id = Reference(url);
                var preview = PreviewDocument(source.DocumentAt(url), 512);
                preview["ref"] = id;
                return PluginRuntime.PublicResult(preview);
            }
            if (existing is null) existing = ResearchProjection(snapshot, Entry, ct);
            else
            {
                existing.Begin(["queries", "pages"], "readwrite");
                RefreshProjection(existing, basis, snapshot, Entry, pending, ct);
                existing.Commit();
            }
            basis = snapshot;
            pending.Clear();
            return existing;
        }
        void Validate(string method, JsonObject args)
        {
            ValidateResearchKey(method, args);
            if (method == "begin") pending.Clear();
            if (method == "begin" && args.GetString("mode") == "versionchange" ||
                method is "createStore" or "deleteStore" or "createIndex" or "deleteIndex" or "delete" or "clear")
                throw new UnauthorizedAccessException("Only research entries may be added or replaced.");
            if (method is not ("add" or "put")) return;
            var store = args.GetString("store");
            if (store == "pages")
            {
                var address = SkillUrlValue.Read(args["key"], "web");
                pending.Add((store, address));
                return;
            }
            if (store != "queries" || args["key"] is not JsonValue key ||
                !key.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("Expected a web URL or search query.");
            pending.Add((store, text));
        }
        void Apply(LibraryDb db, bool dryRun, CancellationToken ct)
        {
            authorize(true);
            ct.ThrowIfCancellationRequested();
            db.Begin(["queries", "pages"], "readonly");
            var next = new JsonObject { ["pages"] = new JsonObject(), ["search_cache"] = new JsonObject() };
            var content = new ResearchAssets(workspace, next);
            string Retain(JsonNode? value, string? page)
            {
                ct.ThrowIfCancellationRequested();
                var input = value as JsonObject ?? throw new ArgumentException("Expected a research record.");
                if (input.Count == 1 && input.ContainsKey("ref"))
                {
                    var url = Address(input.GetString("ref"));
                    if (page != null && Assets.DocumentAt(url).GetString("url").TrimEnd('/') != page.TrimEnd('/'))
                        throw new ArgumentException("The page must match its URL.");
                    return content.CopyFrom(Assets, url, page != null, ct, dryRun);
                }
                var doc = input.ContainsKey("ref") ? Get(input.GetString("ref")) : (JsonObject)input.DeepClone();
                // Only a host-issued ref can select an existing body.
                doc.Remove("asset_url");
                doc.Remove("assetUrl");
                if (input.ContainsKey("ref"))
                {
                    var preview = PluginRuntime.PublicResult(Preview(input.GetString("ref"), 512));
                    foreach (var (key, item) in input)
                        if (!JsonNode.DeepEquals(preview[key], item) && key is not ("ref" or "assetUrl" or "asset_url" or "totalChars" or "total_chars"))
                            doc[key] = key == "url" ? SkillUrlValue.Read(item, "web") : item?.DeepClone();
                }
                else if (doc.ContainsKey("url")) GuestResourceUrls.ReadField(doc, "url", "web");
                if (doc.Remove("resolvedUrl", out var resolved)) doc["resolved_url"] = SkillUrlValue.Read(resolved, "web");
                if (page != null && !doc.ContainsKey("url")) doc["url"] = page;
                SearchAgent.ValidateUrl(doc.GetString("url"));
                if (page != null)
                {
                    if (doc.GetString("url").TrimEnd('/') != page.TrimEnd('/') || string.IsNullOrWhiteSpace(doc.GetString("content")))
                        throw new ArgumentException("A page must match its URL and contain text.");
                    WebPageMarkdown.Normalize(doc, page);
                }
                else if (string.IsNullOrWhiteSpace(doc.GetString("title")))
                    throw new ArgumentException("A result needs a title.");
                return dryRun ? content.Draft(doc, page != null) : content.Retain(doc, page != null);
            }
            foreach (var (store, key) in pending)
            {
                var value = db.Get(store, ResearchKey(store, key));
                if (store == "pages") next["pages"]![key] = AssetUrlValue.Write(Retain(value, key));
                else if (value is JsonArray results)
                    next["search_cache"]![key] = new JsonArray(results.Select(item => (JsonNode?)AssetUrlValue.Write(Retain(item, null))).ToArray());
                else throw new ArgumentException("A query needs an ordered array of results.");
            }
            db.Commit();
            ct.ThrowIfCancellationRequested();
            authorize(true);
            if (pending.Count != 0) PublishResearch(basis, next, dryRun);
            if (!dryRun) Snapshot(db, ct);
        }
        return new([], authorize, DirectWrite: true, Validate: Validate,
            Connect: () => Snapshot(null, token), PublishProjection: (db, dryRun, ct) =>
            {
                Apply(db, dryRun, ct);
                return Task.CompletedTask;
            });
    }

    private void PublishResearch(JsonObject basis, JsonObject delta, bool dryRun)
    {
        JsonObject Merge(JsonObject current)
        {
            var result = dryRun ? current : (JsonObject)current.DeepClone();
            foreach (var section in CacheSections)
            foreach (var (key, value) in delta.GetObject(section))
            {
                if (!JsonNode.DeepEquals(current[section]?[key], basis[section]?[key]))
                    throw new InvalidOperationException("Research changed. Reopen the Library.");
                if (dryRun) continue;
                result[section] ??= new JsonObject();
                result[section]![key] = value?.DeepClone();
            }
            return result;
        }
        lock (workspace.RoomGate)
        {
            var local = Merge(State);
            if (dryRun)
            {
                if (shared is not null) Merge(shared.Read());
                else if (persist) Merge(workspace.State);
                return;
            }
            if (shared is not null) shared.Update(Merge);
            else if (persist) workspace.Commit(Merge(workspace.State));
            foreach (var section in CacheSections)
            {
                if (local[section] is not null) State[section] = local[section]!.DeepClone();
                if (!persist || shared is not null) continue;
                foreach (var (key, value) in delta.GetObject(section))
                {
                    initial[section] ??= new JsonObject();
                    initial[section]![key] = value?.DeepClone();
                }
            }
            changed = true;
            if (Mode == "search" && delta["search_cache"]?[Target] is JsonArray results)
                selected = results.Select(item => Reference(AssetUrlValue.Read(item))).ToList();
            if (Mode == "page" && delta["pages"]?[Target] is { } page)
                selectedPage = Reference(AssetUrlValue.Read(page));
        }
    }
}
