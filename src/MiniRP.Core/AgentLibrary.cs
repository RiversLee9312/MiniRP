using System.Text.Json.Nodes;
using System.Text;

namespace MiniRP.Core;

internal sealed class AgentLibrary(PluginRuntime runtime, AgentAssets assets, Func<JsonObject> context, string role)
{
    private const string Name = "library";

    internal AgentSkill Skill(AgentSkill? manual = null)
    {
        var tools = new JsonArray(
            Tools.Define("query", "Search the libraries you may read. Use a library Asset URL to browse it or search its text. Filter by category and use next_offset for more results.",
                new() { ["query"] = Tools.String(), ["library"] = Tools.String(), ["category"] = Tools.String(), ["offset"] = Tools.Integer(), ["limit"] = Tools.Integer() }),
            Tools.Define("transaction", "Run an atomic batch on a Library Asset. Provide url, store, mode (readonly, readwrite or versionchange), and operations. Each operation has op (get, put, add, delete, scan, count, clear, nearest, createStore, createIndex), optional key, value, index, vector and options. Version changes require version. Returns results in order. Use store manifest, key root for manifest.library.",
                new() { ["url"] = Tools.String(), ["store"] = Tools.String(), ["mode"] = Tools.String(), ["version"] = Tools.Integer(),
                    ["operations"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object" } } },
                "url", "store", "operations"),
            Tools.Define("read_library_entry", "Read a Library Asset. For long entries, use grep from the assets skill with the returned Asset URL.",
                new() { ["asset_url"] = Tools.String() }, "asset_url"),
            Tools.Define("write_library_entry", "Create an entry using its writable library URL, category, title and body. Omit library for preset knowledge. To update an entry, pass asset_url and its complete replacement body. Cached search results use JSON and keep their source URL. Plugin entries must be declared writable.",
                new() { ["library"] = Tools.String(), ["category"] = Tools.String(), ["title"] = Tools.String(), ["body"] = Tools.String(), ["asset_url"] = Tools.String() }, "body"),
            Tools.Define("delete_library_entry", "Delete an entry from a writable preset knowledge or world facts library.",
                new() { ["asset_url"] = Tools.String() }, "asset_url"),
            Tools.Define("cache_library_research", "Save fetched page or search result refs from the current turn in the research library. Pass page=true and ref for one page, or pass query and refs for search results.",
                new() { ["page"] = Tools.Boolean(), ["ref"] = Tools.String(), ["query"] = Tools.String(), ["refs"] = Tools.StringArray() }));
        if (runtime.EmbeddingProvider?.Invoke() is { Protocol: "openai" })
            tools.AddNode(Tools.Define("embed", "Send only the specified text to the configured embedding provider. Use the returned numeric vector for an opt-in index or nearest query. Keep the same model and dimensions for an index.",
                new() { ["text"] = Tools.String() }, "text"));
        if (role == "env" && Allows(RoomFacts.Key, write: true))
            foreach (var tool in RoomFacts.CompatibilityTools()) tools.AddNode(tool);
        if (role is "preset" or "plugin")
            tools.AddNode(Tools.Define("read_manual",
                "Read bundled MiniRP documentation. Use topic and query for a focused excerpt. For more of the same passage, pass next_offset as offset and omit query.",
                new() { ["topic"] = Tools.String(), ["query"] = Tools.String(), ["offset"] = Tools.Integer(), ["length"] = Tools.Integer() }));
        return new(Name, "Read and edit knowledge, world facts, cached web research, and plugin libraries. Each library owner sets its access rules.", tools,
            async (name, args, ct) =>
            {
                ct.ThrowIfCancellationRequested();
                return name switch
                {
                    "query" when args.GetString("source", "knowledge") == "knowledge" => await Task.Run(() => Search(args, ct), ct),
                    "embed" => await runtime.Embed(args.GetString("text"), ct),
                    "transaction" => await Transaction(args, ct),
                    "read_library_entry" => await Task.Run(() => Read(args, ct), ct),
                    "write_library_entry" => await Task.Run(() => Write(args, ct), ct),
                    "delete_library_entry" => await Task.Run(() => Delete(args.GetString("asset_url")), ct),
                    "cache_library_research" => await RetainResearch(args, ct),
                    "add_fact" or "replace_fact" or "remove_fact" => LegacyFactEdit(name, args),
                    "read_manual" => PluginDevelopmentDocs.Read(args, presetOnly: role == "preset"),
                    _ => throw new UnauthorizedAccessException("That library tool is unavailable to this Agent.")
                };
            }, Required: role == "env") { IsKnowledgeLibrary = true, PresentTool = manual?.PresentTool,
                PluginToolSource = tool => tool == "read_manual" ? manual?.PluginToolSource?.Invoke(tool) : null };
    }

    private async Task<JsonObject> Transaction(JsonObject args, CancellationToken ct)
    {
        var url = args.GetString("url");
        if (PluginProjectAssets.IsHandle(url) && assets.Project is { } draft)
            return await draft.Transaction(url, args, ct);
        var readOnly = args.GetString("mode", "readonly") == "readonly";
        var asset = assets.Open(url, new());
        return await LibraryDb.Batch(asset, args, readOnly ? null : assets.PrepareWrite(url), ct);
    }

    private bool Allows(string key, bool write = false) => PluginRuntime.CanUseCoreLibrary(key, role, write);

    private void Require(string key, bool write = false)
    {
        if (!Allows(key) || write && !Allows(key, write: true))
            throw new UnauthorizedAccessException("The library owner restricts this operation for your Agent.");
    }

    private async Task<JsonObject> Read(JsonObject args, CancellationToken ct)
    {
        var url = args.GetString("asset_url");
        if (RoomFacts.IsUrl(url) && url != RoomFacts.Library)
        {
            Require(RoomFacts.Key);
            return (assets.Facts ?? throw new FileNotFoundException("Open a room to read its world facts.")).Read(url);
        }
        if (assets.Knowledge is { } knowledge && url != knowledge.Library && knowledge.CanReference(url))
        {
            Require("preset");
            return knowledge.Read(args);
        }
        var package = FindPluginLibrary(url);
        if (package is not null) assets.Grant(package, JsonValue.Create(url));
        if (ResearchAssets.IsUrl(url))
        {
            Require("research");
            if (assets.CurrentResearch(true)?.Entries(ct).Any(entry => entry.Url == url) == true) assets.GrantResearch(url);
        }
        if (package is null && !ResearchAssets.IsUrl(url) && !url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal)
            && !url.StartsWith(PluginDevelopmentDocs.Prefix, StringComparison.Ordinal))
            throw new ArgumentException("Choose a Library Asset URL.");
        var asset = assets.Open(url, new());
        if (!IsText(asset)) throw new ArgumentException("Use assets to open this Library entry.");
        await using var stream = new AssetStream(asset, ct);
        using var reader = new StreamReader(stream);
        var body = new char[4001];
        var count = await reader.ReadBlockAsync(body, ct);
        var result = new JsonObject { ["asset_url"] = url, ["title"] = asset.Name };
        if (count < body.Length) result["text"] = new string(body, 0, count);
        else
        {
            result["text_in_asset"] = true;
            result["instructions"] = "Use grep in the assets skill with this Asset URL to read the relevant lines.";
        }
        return result;
    }

    private async Task<JsonObject> Write(JsonObject args, CancellationToken ct)
    {
        var target = args.GetString("asset_url");
        var library = args.GetString("library");
        if (RoomFacts.IsUrl(target) || library == RoomFacts.Library)
        {
            Require(RoomFacts.Key, write: true);
            return RequiringLibrary(RoomFacts.Library, () => assets.EditFacts(facts => facts.Write(args)));
        }
        if (ResearchAssets.IsUrl(target) || library == ResearchAssets.Library)
        {
            Require("research", write: true);
            if (library.Length > 0 && library != ResearchAssets.Library || !ResearchAssets.IsUrl(target))
                throw new ArgumentException("Choose a cached research entry or use cache_library_research for new results.");
            if (assets.CurrentResearch(true)?.Entries(ct).Any(entry => entry.Url == target) == true) assets.GrantResearch(target);
            return await assets.EditResearch(target, (store, token) => Task.FromResult(store.WriteEntry(target, args, token)), ct);
        }
        if (FindPluginLibrary(target, library) is { } package)
        {
            await using var body = new MemoryStream(Encoding.UTF8.GetBytes(args.GetString("body")), writable: false);
            return await runtime.PrepareAssetWrite(target, package.PackageName, package.Signer, assets.LibraryEnvironment(role))(body, ct);
        }
        Require("preset", write: true);
        var knowledge = assets.Knowledge ?? throw new FileNotFoundException("Open a preset to write its knowledge.");
        if (target.Length > 0 && !knowledge.CanReference(target))
            throw new UnauthorizedAccessException("The target is not available in a writable library.");
        return RequiringLibrary(knowledge.Library, () => knowledge.Write(args));

        JsonObject RequiringLibrary(string expected, Func<JsonObject> write) => library.Length == 0 || library == expected
            ? write() : throw new ArgumentException("The entry belongs to a different library.");
    }

    private JsonObject Delete(string url)
    {
        if (RoomFacts.IsUrl(url))
        {
            Require(RoomFacts.Key, write: true);
            return assets.EditFacts(facts => facts.Delete(url));
        }
        Require("preset", write: true);
        return (assets.Knowledge ?? throw new FileNotFoundException("Open a preset to edit its knowledge.")).Delete(url);
    }

    private JsonObject LegacyFactEdit(string tool, JsonObject args)
    {
        Require(RoomFacts.Key, write: true);
        return assets.EditFacts(facts => facts.LegacyEdit(tool, args));
    }

    private async Task<JsonNode?> RetainResearch(JsonObject args, CancellationToken ct)
    {
        Require("research", write: true);
        var turn = assets.Research?.Turn ?? throw new InvalidOperationException("Fetch a page or search for results in this turn first.");
        var input = turn.CacheInput(args, args.GetBoolean("page"));
        return await assets.CacheResearch(input, ct);
    }

    private PluginPackage? FindPluginLibrary(string url, string library = "")
    {
        if (url.Length == 0) return null;
        foreach (var (package, item) in runtime.Libraries(context().GetString("preset")))
        {
            var index = PluginRuntime.LibraryAssetUrl(package, item.GetString("asset"));
            if (library.Length > 0 && library != index) continue;
            if (url == index || item.GetArray("entries").Any(entry => PluginRuntime.LibraryAssetUrl(package, entry.GetString("asset")) == url))
                return package;
        }
        return null;
    }

    private async Task<JsonObject> Search(JsonObject args, CancellationToken token)
    {
        var library = args.GetString("library");
        var query = args.GetString("query").Trim();
        var category = args.GetString("category").Trim();
        if (query.Length > 500) throw new ArgumentException("Search for up to 500 characters.");
        var limit = Math.Clamp(args.GetInt32("limit", 12), 1, 30);
        var offset = Math.Max(0, args.GetInt32("offset"));
        var entries = new JsonArray();
        var matches = 0;
        foreach (var entry in Enumerate(library, token, query))
        {
            token.ThrowIfCancellationRequested();
            if (category.Length > 0 && !string.Equals(entry.Category, category, StringComparison.OrdinalIgnoreCase)) continue;
            var metadata = entry.Title + "\n" + entry.Description + "\n" + entry.Category;
            if (query.Length > 0 && !metadata.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                (entry.Text is not null ? !entry.Text.Contains(query, StringComparison.OrdinalIgnoreCase) :
                    library.Length == 0 || !await TextMatches(entry, query, token))) continue;
            if (matches++ < offset) continue;
            if (entries.Count == limit)
                return new() { ["items"] = entries, ["next_offset"] = offset + limit };
            if (entry.Package is { } package)
            {
                assets.Grant(package, JsonValue.Create(entry.Url));
                if (entry.Library != entry.Url) assets.Grant(package, JsonValue.Create(entry.Library));
            }
            var item = new JsonObject { ["title"] = entry.Title, ["description"] = entry.Description,
                ["asset_url"] = entry.Url, ["library"] = entry.Library, ["writable"] = entry.Writable };
            if (ResearchAssets.IsUrl(entry.Url))
            {
                assets.GrantResearch(entry.Url);
                if (assets.Research is { } research) item["ref"] = research.Turn.Reference(entry.Url);
            }
            if (entry.Category is not null) item["category"] = entry.Category;
            entries.AddNode(item);
        }
        return new() { ["items"] = entries, ["next_offset"] = null };
    }

    private async Task<bool> TextMatches(Entry entry, string query, CancellationToken token)
    {
        try
        {
            var asset = entry.Package is { } package
                ? runtime.OpenAgentAsset(entry.Url, package.PackageName, package.Signer, assets.LibraryEnvironment(role))
                : ResearchAssets.IsUrl(entry.Url) ? assets.CurrentResearch()!.Open(entry.Url) : PluginDevelopmentDocs.Open(entry.Url);
            if (!IsText(asset)) return false;
            await using var stream = new AssetStream(asset, token);
            using var reader = new StreamReader(stream);
            var chars = new char[65536];
            var count = await reader.ReadBlockAsync(chars, token);
            return chars.AsSpan(0, count).Contains(query, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
    }

    private static bool IsText(PluginRuntime.AssetContent asset) => asset.MimeType.Split(';', 2)[0] is var mime &&
        (mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || mime is "application/json" or "application/xml");

    private IEnumerable<Entry> Enumerate(string library, CancellationToken token, string query)
    {
        if (Allows("preset") && assets.Knowledge is { } knowledge)
        {
            var edit = Allows("preset", write: true);
            if (library.Length == 0)
                yield return new("Preset knowledge", "World, characters, and rules for this preset", knowledge.Library, knowledge.Library, Writable: edit);
            if (library.Length == 0 || library == knowledge.Library)
                foreach (var entry in knowledge.Entries(token, query))
                    yield return new(entry.Title, "", entry.Url, knowledge.Library, Text: entry.Body, Category: entry.Category, Writable: edit);
        }
        if ((library.Length == 0 || library == RoomFacts.Library) && Allows(RoomFacts.Key) && assets.Facts is { } facts)
        {
            var edit = Allows(RoomFacts.Key, write: true);
            if (library.Length == 0)
                yield return new("World facts", "Established facts in this room", RoomFacts.Library, RoomFacts.Library, Writable: edit);
            foreach (var entry in facts.Entries())
                yield return new(entry.Title, "", entry.Url, RoomFacts.Library, Text: entry.Body, Category: entry.Category, Writable: edit);
        }
        if ((library.Length == 0 || library == ResearchAssets.Library) && Allows("research") && assets.CurrentResearch(true) is { } research)
        {
            var edit = Allows("research", write: true);
            if (library.Length == 0)
                yield return new("Research cache", "Retained web pages and search results", ResearchAssets.Library, ResearchAssets.Library, Writable: edit);
            foreach (var entry in research.Entries(token))
                yield return new(entry.Title, entry.Description, entry.Url, ResearchAssets.Library, Category: entry.Category, Writable: edit);
        }
        var manual = PluginDevelopmentDocs.Library;
        if (library.Length == 0)
            yield return new("MiniRP manual", "Preset design, plugins, APIs, rooms, assets, and search", manual, manual);
        if (library == manual || library.Length == 0)
            foreach (var topic in PluginDevelopmentDocs.Names)
                yield return new(topic, PluginDevelopmentDocs.Description(topic), PluginDevelopmentDocs.Prefix + topic, manual);
        foreach (var (package, item) in runtime.Libraries(context().GetString("preset")))
        {
            var id = item.GetString("asset");
            var url = PluginRuntime.LibraryAssetUrl(package, id);
            if (library.Length > 0 && library != url) continue;
            if (!PluginRuntime.CanUseLibraryAsset(package, id, role)) continue;
            if (library.Length == 0)
                yield return new(item.GetString("title"), "", url, url, package, Writable: CanEdit(package, id));
            foreach (var entry in item.GetArray("entries"))
            {
                var entryId = entry.GetString("asset");
                if (PluginRuntime.CanUseLibraryAsset(package, entryId, role))
                    yield return new(entry.GetString("title"), entry.GetString("description"),
                        PluginRuntime.LibraryAssetUrl(package, entryId), url, package, Writable: CanEdit(package, entryId));
            }
        }
    }

    private bool CanEdit(PluginPackage package, string id) => package.Assets?.GetValueOrDefault(id)?.Writable == true &&
        WorkspaceIds.IsValid(context().GetString("preset")) && PluginRuntime.CanUseLibraryAsset(package, id, role, write: true);

    private sealed record Entry(string Title, string Description, string Url, string Library, PluginPackage? Package = null,
        string? Text = null, string? Category = null, bool Writable = false);
}
