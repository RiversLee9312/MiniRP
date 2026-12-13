using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core;

internal sealed class AgentAssets(PluginRuntime runtime, MemoryDb db, string directory,
    Func<JsonObject> environment, Func<Workspace>? workspace = null, PresetResearch? presetResearch = null,
    bool protectDraftAssets = false, string role = "", Workspace? templateWorkspace = null)
{
    private const string Grants = "_context/asset-grants";
    private const string FileGrants = "_context/asset-file/";
    private const string ResearchGrants = "_context/research-asset/";
    private const string ReceivedGrants = "_context/received-asset/";
    private readonly MessageAttachments files = new(directory);
    private readonly AgentAssetStorage storage = new(runtime, db, directory, protectDraftAssets);
    private static readonly Regex AssetLinks = new(@"minirp://assets/[a-z0-9._]+/[A-Za-z0-9_.-]+", RegexOptions.NonBacktracking);
    internal Task<JsonNode?> Manage(string tool, JsonObject args, CancellationToken ct) => storage.Manage(tool, args, Open, ct);
    internal AgentToolOutput Output => new(storage);
    internal string DatabasePath => db.Path;
    internal JsonObject LibraryEnvironment(string? agentRole = null)
    {
        var scope = (JsonObject)environment().DeepClone();
        scope["_library_role"] = agentRole ?? LibraryRole;
        return scope;
    }
    private string LibraryRole => role.Length > 0 ? role : environment().GetString("agent");
    private bool CanUseLibrary(string key, bool write = false) => PluginRuntime.CanUseCoreLibrary(key, LibraryRole, write);
    internal PresetKnowledge? Knowledge => environment().GetString("preset") is { } preset && WorkspaceIds.IsValid(preset)
        ? new(Path.GetDirectoryName(Path.GetFullPath(directory))!, preset) : null;
    internal PresetResearch? PresetResearch => presetResearch;
    internal PluginProjectAssets? Project { get; private set; }
    internal PluginDevelopmentProject? Development { get; private set; }
    internal sealed record Reading(JsonObject Result, JsonObject? Attachment = null);
    internal sealed record ResearchScope(SearchTurn Turn, PageSource Source);
    internal ResearchScope? Research { get; set; }
    internal JsonObject? StagedFacts { get; set; }

    private Workspace? CurrentRoom()
    {
        var owner = workspace?.Invoke();
        var context = environment();
        return owner is not null && owner.ChatId.Length > 0 && owner.PresetId == context.GetString("preset") &&
            owner.ChatId == context.GetString("room", context.GetString("chat")) ? owner : null;
    }

    internal RoomFacts? Facts => StagedFacts is { } staged ? new(staged) : CurrentRoom() is { } owner ? new(owner.State) : null;

    internal JsonObject EditFacts(Func<RoomFacts, JsonObject> edit)
    {
        if (StagedFacts is { } staged) return edit(new(staged));
        var room = CurrentRoom() ?? throw MissingGrant();
        lock (room.RoomGate)
        {
            var state = (JsonObject)room.State.DeepClone();
            var result = edit(new(state));
            room.Commit(state);
            return result;
        }
    }

    internal PluginProjectAssets BindProject(string root, string id, string preset, string name, PluginDevelopmentProject? development = null)
    {
        Development = development;
        return Project = new PluginProjectAssets(root, id, preset, name, db, storage, Open);
    }

    internal ResearchAssets? CurrentResearch(bool migrate = false)
    {
        if (Research is { } active) return active.Turn.Assets;
        if (presetResearch is not null) return presetResearch.Assets();
        var room = CurrentRoom();
        if (room is null) return null;
        if (!migrate || !ResearchAssets.NeedsMigration(room.State)) return new(room, room.State);
        lock (room.RoomGate)
        {
            var state = (JsonObject)room.State.DeepClone();
            var store = new ResearchAssets(room, state);
            store.Migrate();
            if (store.Changed) room.Commit(state);
            return store;
        }
    }

    private ResearchAssets ResearchFor(string url) =>
        CanUseLibrary("research") && db.Get(ResearchGrants + url) is not null && CurrentResearch() is { } store && store.Contains(url)
            ? store : throw MissingGrant();

    internal void GrantResearch(string url)
    {
        if (ResearchAssets.IsUrl(url) && CurrentResearch()?.Contains(url) == true && db.Get(ResearchGrants + url) is null)
            db.Write(ResearchGrants + url, "1", internalWrite: true);
    }

    internal Task<JsonNode?> CacheResearch(JsonObject args, CancellationToken ct) =>
        runtime.CacheResearch(environment(), Research ?? throw MissingGrant(), args, ct);

    internal string StoreFile(JsonObject file)
    {
        var url = MessageAttachments.AssetUrl(file);
        var key = FileGrants + Workspace.Safe(file.GetString("id"));
        if (db.Get(key) is null)
        {
            var grant = new JsonObject
            {
                ["id"] = file.GetString("id"), ["mime"] = MessageAttachments.Mime(file),
                ["name"] = file.GetString("name"), ["text"] = JsonValues.Clone(file["text"]),
                ["preset"] = environment().GetString("preset")
            };
            db.Write(key, JsonValues.Serialize(grant), internalWrite: true);
        }
        return url;
    }

    internal void RegisterMessage(JsonObject message)
    {
        var role = message.GetString("role");
        if (message.GetBoolean("_harness_asset") || role is not ("user" or "system")) return;
        RegisterForwarded(message.GetObject("_shared_assets"));
        foreach (var file in message.GetArray("attachments").OfType<JsonObject>())
            if (!MessageAttachments.IsQuote(file)) file["url"] = StoreFile(file);
    }

    internal JsonObject Forward(JsonArray attachments)
    {
        var shared = new JsonObject();
        var grants = Load();
        if (attachments.Count > 32) throw new ArgumentException("Use up to 32 Asset URLs.");
        foreach (var item in attachments)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var url) ||
                PluginUrls.Route(url, "assets").Length == 0)
                throw new ArgumentException("Each attachment must be an Asset URL.");
            Add(url);
            if (!shared.ContainsKey(url)) throw MissingGrant();
        }
        return new() { ["preset"] = environment().GetString("preset"), ["items"] = shared };

        void Add(string url)
        {
            if ((storage.Find(url) ?? ReceivedFile(url)) is { } owned)
                shared[url] = new JsonObject { ["file"] = owned.DeepClone() };
            else if (FileGrant(url) is { } file)
                shared[url] = new JsonObject { ["file"] = file.DeepClone() };
            else if (ResearchAssets.IsUrl(url) && db.Get(ResearchGrants + url) is not null && CurrentResearch()?.Contains(url) == true)
                shared[url] = new JsonObject { ["research"] = true };
            else if (grants[url] is JsonObject grant)
            {
                _ = Open(url, new());
                var copy = (JsonObject)grant.DeepClone();
                copy["read_only"] = true;
                shared[url] = copy;
            }
        }
    }

    private void RegisterForwarded(JsonObject shared)
    {
        var preset = environment().GetString("preset");
        if (preset.Length == 0 || shared.GetString("preset") != preset) return;
        foreach (var (url, grant) in shared.GetObject("items"))
            if (grant?["file"] is JsonObject file)
            {
                if (MessageAttachments.IsAttachmentUrl(url))
                    db.Write(FileGrants + Workspace.Safe(file.GetString("id")), JsonValues.Serialize(file), internalWrite: true);
                else if (AgentAssetStorage.IsUrl(url))
                    db.Write(ReceivedGrants + url, JsonValues.Serialize(file), internalWrite: true);
            }
            else if (grant.GetBoolean("research")) GrantResearch(url);
            else if (grant is JsonObject package && package.GetString("package").Length > 0)
                MergeGrants(db, new() { [url] = package.DeepClone() }, replace: false);
    }

    private JsonObject? ReceivedFile(string url)
    {
        if (db.Get(ReceivedGrants + url) is not { } metadata) return null;
        var file = JsonValues.ParseObject(metadata);
        return (file["expires_at"]?.GetValue<long>() ?? long.MaxValue) > DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? file : null;
    }

    private JsonObject? FileGrant(string url)
    {
        if (!url.StartsWith(MessageAttachments.AssetPrefix, StringComparison.Ordinal)) return null;
        var id = url[MessageAttachments.AssetPrefix.Length..];
        if (id.Length == 0 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))) return null;
        if (db.Get(FileGrants + id) is not { } stored) return null;
        var file = JsonValues.ParseObject(stored);
        return file.GetString("preset") == environment().GetString("preset") ? file : null;
    }

    public void Grant(PluginPackage publisher, JsonNode? output, IReadOnlySet<string>? supplied = null)
    {
        var urls = output is JsonArray array ? array.AsEnumerable() : new[] { output };
        var pending = new JsonObject();
        foreach (var item in urls)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var url))
                throw new InvalidDataException("An asset-url tool must return an Asset URL or an array of Asset URLs.");
            if (MessageAttachments.IsAttachmentUrl(url))
            {
                if (supplied?.Contains(url) != true || FileGrant(url) is null)
                    throw new UnauthorizedAccessException("The file was not supplied to this tool.");
                continue;
            }
            if (supplied?.Contains(url) == true)
            {
                Open(url, new());
                continue;
            }
            runtime.OpenAgentAsset(url, publisher.PackageName, publisher.Signer, LibraryEnvironment());
            pending[url] = new JsonObject { ["package"] = publisher.PackageName, ["signer"] = publisher.Signer };
        }
        if (pending.Count > 0) MergeGrants(db, pending);
    }

    internal IReadOnlySet<string> SuppliedUrls(JsonNode? arguments)
    {
        var allowed = new HashSet<string>(StringComparer.Ordinal);
        var grants = Load();
        Collect(arguments);
        return allowed;

        void Collect(JsonNode? node)
        {
            switch (node)
            {
                case JsonObject obj:
                    foreach (var entry in obj) Collect(entry.Value);
                    break;
                case JsonArray array:
                    foreach (var child in array) Collect(child);
                    break;
                case JsonValue value when value.TryGetValue<string>(out var url) &&
                    PluginUrls.Route(url, "assets").Length > 0:
                    if (url.StartsWith(PluginDevelopmentDocs.Prefix, StringComparison.Ordinal) ||
                        CanReferenceCoreLibrary(url) ||
                        (PluginProjectAssets.IsHandle(url) ? Project?.HasHandle(url) == true :
                        AgentAssetStorage.IsUrl(url) ? (storage.Find(url) ?? ReceivedFile(url)) is not null :
                        ResearchAssets.IsUrl(url) ? db.Get(ResearchGrants + url) is not null && CurrentResearch()?.Contains(url) == true :
                        MessageAttachments.IsAttachmentUrl(url) ? FileGrant(url) is not null : grants.ContainsKey(url)))
                        allowed.Add(url);
                    break;
            }
        }
    }

    private bool CanReferenceCoreLibrary(string url) =>
        RoomFacts.IsUrl(url) ? CanUseLibrary(RoomFacts.Key) && Facts?.Contains(url) == true :
        url == ResearchAssets.Library ? CanUseLibrary("research") && CurrentResearch() is not null :
        url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal) && CanUseLibrary("preset") && Knowledge?.CanReference(url) == true;

    internal PluginRuntime.AssetContent Open(string url, JsonObject options)
    {
        if (PluginProjectAssets.IsHandle(url)) return (Project ?? throw MissingGrant()).Open(url);
        if (url.StartsWith(AgentTemplate.Preset, StringComparison.Ordinal) && templateWorkspace is { } owner &&
            owner.PresetId == environment().GetString("preset") && owner.Config.GetObject("agentTemplateAssets")[url] is JsonObject document)
            return AgentTemplate.AsAsset(document);
        if (url.StartsWith(PluginRuntime.HostSkillAsset, StringComparison.Ordinal) && role is "plugin" or "preset")
            return PluginRuntime.HostSkillReference(url);
        if (url.StartsWith(PluginDevelopmentDocs.Prefix, StringComparison.Ordinal)) return PluginDevelopmentDocs.Open(url);
        if (url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal))
        {
            if (!CanReferenceCoreLibrary(url)) throw MissingGrant();
            if (RoomFacts.IsUrl(url)) return Facts!.Open(url);
            if (url == ResearchAssets.Library)
            {
                var entries = CurrentResearch(true)!.Entries(default);
                var contents = string.Join('\n', entries.Select(entry => $"- {entry.Title}: {entry.Url}"));
                return PresetKnowledge.TextAsset("# Research cache\n\n" + contents, "research-cache.md");
            }
            return Knowledge!.Open(url);
        }
        if (AgentAssetStorage.IsUrl(url))
            return storage.Find(url) is not null ? storage.Open(url) :
                runtime.OpenAttachmentAsset(ReceivedFile(url) ?? throw MissingGrant()) with { Writable = false };
        if (ResearchAssets.IsUrl(url)) return ResearchFor(url).Open(url) with { Writable = CanUseLibrary("research", write: true) };
        if (MessageAttachments.IsAttachmentUrl(url))
            return runtime.OpenAttachmentAsset(FileGrant(url) ?? throw MissingGrant());
        var grant = Load()[url] as JsonObject ?? throw MissingGrant();
        var asset = runtime.OpenAgentAsset(url, grant.GetString("package"), grant.GetString("signer"), LibraryEnvironment(), options);
        return grant.GetBoolean("read_only") ? asset with { Writable = false } : asset;
    }

    internal PluginRuntime.AssetWatchState Watch(string url)
    {
        if (PluginProjectAssets.IsHandle(url)) return (Project ?? throw MissingGrant()).Watch(url);
        if (Load()[url] is JsonObject grant)
            return runtime.WatchAgentAsset(url, grant.GetString("package"), grant.GetString("signer"), environment().GetString("preset"));
        _ = Open(url, new());
        throw new InvalidOperationException("This Asset does not declare a change event.");
    }

    internal Task<JsonObject> Edit(string method, string url, JsonObject args, CancellationToken ct)
    {
        if (PluginProjectAssets.IsHandle(url)) return (Project ?? throw MissingGrant()).Edit(method, url, args, ct);
        if (protectDraftAssets) PluginProjectAssets.RequireWritable(db, url);
        if (AgentAssetStorage.IsUrl(url)) return storage.Edit(method, url, args, ct);
        if (ResearchAssets.IsUrl(url)) return EditResearch(url, (store, token) => store.Edit(method, url, args, token), ct);
        var grant = Load()[url] as JsonObject ?? throw MissingGrant();
        if (grant.GetBoolean("read_only")) throw new UnauthorizedAccessException("The agent shared read access to this Asset.");
        return runtime.EditAgentAsset(url, grant.GetString("package"), grant.GetString("signer"), LibraryEnvironment(), method, args, ct);
    }

    internal Func<Stream, CancellationToken, Task<JsonObject>> PrepareWrite(string url)
    {
        if (PluginProjectAssets.IsHandle(url))
        {
            var project = Project ?? throw MissingGrant();
            _ = project.Open(url);
            return (input, ct) => project.Import(url, input, ct);
        }
        if (protectDraftAssets) PluginProjectAssets.RequireWritable(db, url);
        if (AgentAssetStorage.IsUrl(url))
        {
            storage.RequireWritable(url);
            return (input, ct) => storage.Import(url, input, ct);
        }
        if (ResearchAssets.IsUrl(url))
        {
            RequireResearchWrite(url);
            return (input, ct) => EditResearch(url, (store, token) => store.Import(url, input, token), ct);
        }
        var grant = Load()[url] as JsonObject ?? throw MissingGrant();
        if (grant.GetBoolean("read_only")) throw new UnauthorizedAccessException("The agent shared read access to this Asset.");
        return runtime.PrepareAssetWrite(url, grant.GetString("package"), grant.GetString("signer"), LibraryEnvironment());
    }

    private ResearchAssets RequireResearchWrite(string url) => CanUseLibrary("research", write: true) ? ResearchFor(url) : throw MissingGrant();

    internal async Task<JsonObject> EditResearch(string url, Func<ResearchAssets, CancellationToken, Task<JsonObject>> edit, CancellationToken ct)
    {
        var store = RequireResearchWrite(url);
        if (Research is not null || presetResearch is not null) return await edit(store, ct);
        var room = CurrentRoom() ?? throw MissingGrant();
        var initial = room.State;
        var staged = new ResearchAssets(room, (JsonObject)initial.DeepClone());
        var result = await edit(staged, ct);
        lock (room.RoomGate)
        {
            ct.ThrowIfCancellationRequested();
            if (CurrentRoom() != room || !JsonNode.DeepEquals(initial[ResearchAssets.Index]?[url], room.State[ResearchAssets.Index]?[url]))
                throw new InvalidOperationException("The cached entry changed while you were editing it. Read it again before retrying.");
            var current = (JsonObject)room.State.DeepClone();
            current[ResearchAssets.Index]![url] = staged.Published(url);
            room.Commit(current);
        }
        return result;
    }

    private static UnauthorizedAccessException MissingGrant() => new("Use an Asset URL supplied in this session.");

    internal JsonObject Published(string text)
    {
        var result = new JsonObject();
        var grants = Load();
        foreach (var url in PublishedUrls(text))
        {
            if (result.Count >= 64) break;
            if (result.ContainsKey(url)) continue;
            if ((storage.Find(url) ?? ReceivedFile(url) ?? FileGrant(url)) is { } file)
                result[url] = new JsonObject { ["attachment"] = file };
            else if (RoomFacts.IsUrl(url) && CanReferenceCoreLibrary(url))
                result[url] = new JsonObject { ["room_facts"] = true };
            else if (url != ResearchAssets.Library && url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal) && CanReferenceCoreLibrary(url))
                result[url] = new JsonObject { ["preset_knowledge"] = true };
            else if (ResearchAssets.IsUrl(url) && db.Get(ResearchGrants + url) is not null &&
                     CurrentResearch()?.Published(url) is { } research)
                result[url] = new JsonObject { ["research"] = research };
            else if (grants[url] is JsonObject grant)
            {
                var copy = (JsonObject)grant.DeepClone();
                copy["environment"] ??= new JsonObject { ["_library_role"] = LibraryRole };
                result[url] = new JsonObject { ["plugin"] = copy };
            }
        }
        return result;
    }

    internal static IEnumerable<string> PublishedUrls(string text)
    {
        foreach (Match match in AssetLinks.Matches(text))
        {
            if (match.Index + match.Length < text.Length && text[match.Index + match.Length] is '?' or '/' or '#') continue;
            if (match.Length <= 512) yield return match.Value;
        }
    }

    internal async Task<Reading> Present(PluginRuntime.AssetContent asset, Provider provider, string url, HostPort port, CancellationToken ct)
    {
        var mime = asset.MimeType.Split(';', 2)[0].Trim().ToLowerInvariant();
        using var codecs = new AssetCodecs(directory, port);
        if (!MessageAttachments.Supports(provider, mime))
        {
            var format = mime.StartsWith("image/", StringComparison.Ordinal) ?
                new[] { "jpeg", "png", "webp" }.FirstOrDefault(format => MessageAttachments.Supports(provider, "image/" + format)) : null;
            if (format is null)
                throw new InvalidOperationException("The selected model or protocol does not accept this media.");
            var (_, converted) = await codecs.Media("image_encode", asset, new() { ["format"] = format }, ct, ImageViewport.MaxSide);
            mime = "image/" + format;
            if (converted is null || converted.MimeType != mime) throw new IOException("The image codec returned a different format.");
            asset = converted with { Name = Path.ChangeExtension(converted.Name, format) };
        }
        var path = await AssetCodecs.Stage(directory, asset, "asset-sample-", null, ct);
        var retained = false;
        try
        {
            if (new FileInfo(path).Length == 0) throw new IOException("The Asset contains no media.");
            var attachment = new JsonObject { ["id"] = Path.GetFileName(path), ["mime"] = mime,
                ["name"] = asset.Name.Length > 0 ? asset.Name : url[(url.LastIndexOf('/') + 1)..] };
            files.Validate(new JsonArray(attachment.DeepClone()), provider);
            var result = new JsonObject
            {
                ["sample_url"] = StoreFile(attachment), ["sample_mime"] = mime,
                ["sample"] = "Attached after the tool response."
            };
            retained = true;
            return new(result, attachment);
        }
        finally { if (!retained) File.Delete(path); }
    }

    private JsonObject Load() => JsonValues.ParseObject(db.Get(Grants) ?? "{}");

    private static void MergeGrants(MemoryDb target, JsonObject pending, bool replace = true) =>
        target.UpdateInternal(Grants, stored =>
        {
            var grants = JsonValues.ParseObject(stored ?? "{}");
            foreach (var (url, grant) in pending)
                if (replace || grants[url] is null) grants[url] = grant?.DeepClone();
            return JsonValues.Serialize(grants);
        });

    internal static void ImportPluginGrants(MemoryDb target, string workers)
    {
        if (!Directory.Exists(workers)) return;
        foreach (var folder in Directory.EnumerateDirectories(workers))
        {
            var file = Path.Combine(folder, "session.sqlite");
            var key = "_context/plugin-asset-import/" + Path.GetFileName(folder);
            if (!File.Exists(file) || target.Get(key) is not null) continue;
            using var source = MemoryDb.ReadOnly(file);
            if (!source.HasEntriesTable()) continue;
            foreach (var row in source.Query(
                "SELECT key,content FROM entries WHERE key GLOB ? OR key GLOB ? OR key GLOB ? OR key GLOB ?",
                AgentAssetStorage.EntryPrefix + "*", AgentAssetStorage.OutputPrefix + "*", FileGrants + "*", ResearchGrants + "*"))
                target.Execute("INSERT OR IGNORE INTO entries VALUES(?,?,1,?)",
                    row["key"], row["content"], DateTimeOffset.UtcNow.ToString("O"));
            if (source.Get(Grants) is { } grants) MergeGrants(target, JsonValues.ParseObject(grants), replace: false);
            target.Write(key, "1", internalWrite: true);
        }
    }
}
