using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core;

internal sealed class AgentAssets(PluginRuntime runtime, MemoryDb db, string directory,
    Func<JsonObject> environment, Func<Workspace>? workspace = null, PresetResearch? presetResearch = null,
    bool protectDraftAssets = false, string role = "", Workspace? templateWorkspace = null, MemoryDb? sessionDb = null)
{
    private const string Grants = "_context/asset-grants";
    private const string FileGrants = "_context/asset-file/";
    private const string ResearchGrants = "_context/research-asset/";
    private const string ReceivedGrants = "_context/received-asset/";
    private readonly MessageAttachments files = new(directory);
    private readonly MemoryDb history = sessionDb ?? db;
    private readonly AgentAssetStorage storage = new(runtime, db, directory, protectDraftAssets);
    private static readonly Regex AssetLinks = new(@"minirp://assets/[a-z0-9._]+/[A-Za-z0-9_.-]+", RegexOptions.NonBacktracking);
    internal AgentAssetStorage Files => storage;
    internal StorageSession FileSession() => runtime.FileSession();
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
    private string KnowledgeRole => string.IsNullOrEmpty(LibraryRole) || LibraryRole == "*" ? "temporary" : LibraryRole;
    private bool CanAccessKnowledge(bool write)
    {
        var preset = environment().GetString("preset");
        return WorkspaceIds.IsValid(preset) &&
            MiniRP.Core.KnowledgeLibrary.CanAccess(KnowledgeRole, write, preset: CurrentRoom() is null);
    }
    internal string KnowledgeLibrary()
    {
        var preset = environment().GetString("preset");
        if (!WorkspaceIds.IsValid(preset) || !CanAccessKnowledge(false)) throw MissingGrant();
        return MiniRP.Core.KnowledgeLibrary.LibraryUrl(preset);
    }
    internal bool CanTransformLibrary(string kind) => kind switch
    {
        "knowledge" => CanAccessKnowledge(true),
        _ => false
    };
    internal string? KnowledgeLibraryContext => CanAccessKnowledge(false) ? CurrentRoom() is null ? "preset" : "room" : null;
    private bool CanReadResearch(string url) => url == SearchCache.Library
        ? CanUseLibrary("searchCache") || CanUseLibrary("research")
        : CanUseLibrary("research");
    private bool CanObserveResearch => CanUseLibrary("searchCache") || CanUseLibrary("research");
    internal bool CanReadManual => LibraryRole == "preset";
    internal string ManualLibrary() => CanReadManual ? PluginDevelopmentDocs.Library : throw MissingGrant();
    internal AgentLibraryBridge.Resource PluginLibraryCatalog()
    {
        var preset = environment().GetString("preset");
        var role = LibraryRole;
        var granted = new List<(string Package, string Signer, string Id)>();
        var entries = new List<(string Url, JsonObject Record)>();
        foreach (var (package, declaration) in runtime.Libraries(preset))
        {
            var libraryId = declaration.GetString("asset");
            if (!PluginRuntime.CanUseLibraryAsset(package, libraryId, role)) continue;
            var libraryUrl = PluginRuntime.LibraryAssetUrl(package, libraryId);
            Add(libraryId, declaration.GetString("title"), "", libraryUrl);
            foreach (var entry in declaration.GetArray("entries"))
                Add(entry.GetString("asset"), entry.GetString("title"), entry.GetString("description"), libraryUrl);

            void Add(string id, string title, string description, string library)
            {
                if (!PluginRuntime.CanUseLibraryAsset(package, id, role)) return;
                var url = PluginRuntime.LibraryAssetUrl(package, id);
                Grant(package, AssetUrlValue.Write(url));
                granted.Add((package.PackageName, package.Signer, id));
                var writable = package.Assets?.GetValueOrDefault(id)?.Writable == true &&
                    PluginRuntime.CanUseLibraryAsset(package, id, role, write: true);
                entries.Add((url, new JsonObject { ["title"] = title, ["description"] = description,
                    ["assetUrl"] = AssetUrlValue.Write(url), ["library"] = AssetUrlValue.Write(library), ["writable"] = writable }));
            }
        }
        return new([], _ =>
        {
            if (environment().GetString("preset") != preset || LibraryRole != role) throw MissingGrant();
            var current = runtime.Libraries(preset).Select(pair => pair.Package).ToArray();
            if (granted.Any(item => !current.Any(package => package.PackageName == item.Package && package.Signer == item.Signer &&
                PluginRuntime.CanUseLibraryAsset(package, item.Id, role)))) throw MissingGrant();
        }, Connect: () => LibraryDb.Projection("entries", false, db =>
        {
            foreach (var (url, record) in entries) db.Put("entries", AssetUrlValue.Write(url), record);
        }));
    }
    internal PresetKnowledge? Knowledge => environment().GetString("preset") is { } preset && WorkspaceIds.IsValid(preset)
        ? new(Path.GetDirectoryName(Path.GetFullPath(directory))!, preset, () => runtime.WakeLocalFlows(preset)) : null;
    internal PresetResearch? PresetResearch => presetResearch;
    internal PluginProjectAssets? Project { get; private set; }
    internal PluginDevelopmentProject? Development { get; private set; }
    internal string? DevelopmentId { get; private set; }
    internal Func<PluginProjectAssets>? EnsureDevelopment { get; set; }
    internal sealed record Reading(JsonObject Result, JsonObject? Attachment = null);
    internal sealed record ResearchScope(SearchTurn Turn, PageSource Source);
    internal ResearchScope? Research { get; set; }

    private Workspace? CurrentRoom()
    {
        var owner = workspace?.Invoke();
        var context = environment();
        return owner is not null && owner.ChatId.Length > 0 && owner.PresetId == context.GetString("preset") &&
            owner.ChatId == context.GetString("room", context.GetString("chat")) ? owner : null;
    }

    internal RoomLibrarySource? ResearchObservation => presetResearch is null && CanObserveResearch && CurrentRoom() is { } room
        ? new(room.ChatId, RoomLibraryView.Research) : null;

    private AgentLibraryBridge.Resource ObserveResearch(AgentLibraryBridge.Resource resource)
    {
        if (presetResearch is { CanObserve: true } && CanObserveResearch)
            return resource with
            {
                ObservationPath = presetResearch.ObservationPath, LockPath = presetResearch.ObservationPath, PublishesChanges = true,
                PresetObservation = PresetLibraryView.Research
            };
        if (ResearchObservation is not { } source || CurrentRoom() is not { } room) return resource;
        return resource with
        {
            RoomObservation = source,
            ObservationPath = RoomLibrary.Observation(room.ChatRoot, source.View),
            LockPath = RoomLibrary.Observation(room.ChatRoot, source.View),
            PublishesChanges = true
        };
    }

    internal LibraryChangeFeed? ReadPresetObservation(PresetLibraryView view, string href) => view switch
    {
        PresetLibraryView.Knowledge when CurrentRoom() is null && CanAccessKnowledge(false) &&
            Knowledge is { } knowledge && knowledge.Library == href => knowledge.ReadObservation(),
        PresetLibraryView.Research when CanObserveResearch && ResearchAssets.IsLibraryUrl(href) && presetResearch is { CanObserve: true } =>
            presetResearch.ReadObservation(),
        _ => null
    };

    internal bool CanWatchResearch => ResearchObservation is not null || presetResearch is { CanObserve: true } && CanObserveResearch;

    internal RoomFacts? Facts => CurrentRoom() is { } owner && RoomFacts.CanAccess(owner, LibraryRole) ? new(owner) : null;

    internal Task<AgentLibraryBridge.Resource?> DirectFactsLibrary(string kind, JsonObject scope, CancellationToken ct) =>
        Task.FromResult<AgentLibraryBridge.Resource?>(kind == "facts" && LibraryRole is ("chat" or "copilot") &&
            CurrentRoom() is { } owner && RoomFacts.CanAccess(owner, LibraryRole)
            ? new WorldStateSkill(owner, null).FactsLibrary(scope, ct, LibraryRole) : null);

    internal PluginProjectAssets BindProject(string root, string id, string preset, string name, PluginDevelopmentProject? development = null)
    {
        Development = development;
        DevelopmentId = id;
        return Project = new PluginProjectAssets(root, id, preset, name, db, storage, Open);
    }

    internal void UnbindProject()
    {
        Project?.Dispose();
        Project = null;
        Development = null;
        DevelopmentId = null;
    }

    internal PluginProjectAssets EnsureDevelopmentProject()
    {
        if (Project is not null) return Project;
        return EnsureDevelopment?.Invoke() ??
            throw new InvalidOperationException("Open or create a project with PluginDev.");
    }

    internal ResearchAssets? CurrentResearch(bool migrate = false)
    {
        if (Research is { } active) return active.Turn.Assets;
        if (presetResearch is not null)
        {
            if (migrate) presetResearch.EnsureSearchCache();
            return presetResearch.Assets();
        }
        var room = CurrentRoom();
        if (room is null) return null;
        if (migrate) SearchCache.ForRoom(room).EnsureMigrated();
        return new(room, room.State);
    }

    private void GrantCacheAsset(JsonObject record)
    {
        if (record["assetUrl"] is not JsonObject reference) return;
        var url = AssetUrlValue.Read(reference);
        if (ResearchAssets.IsUrl(url)) GrantResearch(url);
    }

    private ResearchAssets ResearchFor(string url) =>
        CanUseLibrary("research") && db.Get(ResearchGrants + url) is not null && CurrentResearch() is { } store && store.Contains(url)
            ? store : throw MissingGrant();

    internal void GrantResearch(string url)
    {
        if (ResearchAssets.IsUrl(url) && CurrentResearch()?.Contains(url) == true && db.Get(ResearchGrants + url) is null)
            db.Write(ResearchGrants + url, "1", internalWrite: true);
    }

    internal string SearchCacheLibrary() => CanReadResearch(SearchCache.Library) && CurrentResearch() is not null
        ? SearchCache.Library : throw MissingGrant();

    internal string? SearchCacheLibraryContext => CanReadResearch(SearchCache.Library)
        ? Research?.Turn.LibraryContext ?? (presetResearch is not null ? "preset" : CurrentRoom() is not null ? "room" : null)
        : null;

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
            if (MessageAttachments.IsQuote(file)) grant["kind"] = "quote";
            db.Write(key, JsonValues.Serialize(grant), internalWrite: true);
        }
        return url;
    }

    internal void RegisterMessage(JsonObject message, CancellationToken ct = default)
    {
        var role = message.GetString("role");
        if (role is not ("user" or "system")) return;
        RegisterForwarded(message.GetObject("_shared_assets"));
        foreach (var file in message.GetArray("attachments").OfType<JsonObject>())
        {
            if (MessageAttachments.IsQuote(file)) continue;
            var url = StoreFile(file);
            file["url"] = AssetUrlValue.Write(url);
            file.Remove("_history_blob");
            if (role == "user" && !message.GetBoolean("_harness_hidden") &&
                HistoryAttachments.Retain(history, url, file, files.FileFor(file), ct))
                file["_history_blob"] = true;
        }
    }

    internal JsonObject Forward(JsonArray attachments)
    {
        var shared = new JsonObject();
        var grants = Load();
        if (attachments.Count > 32) throw new ArgumentException("Use up to 32 Asset URLs.");
        foreach (var item in attachments)
        {
            var url = AssetUrlValue.Read(item);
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
            var url = item is JsonObject ? AssetUrlValue.Read(item) : AssetUrlValue.RequireHref(JsonValues.GetText(item));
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
                    if (obj is { Count: 2 } && obj.GetString("type") == "asset")
                    {
                        Collect(obj["href"]);
                        break;
                    }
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

    private bool CanReferenceCoreLibrary(string url)
    {
        if (ResearchAssets.IsLibraryUrl(url))
            return CanReadResearch(url) && CurrentResearch() is not null;
        if (!url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal) || !CanAccessKnowledge(false)) return false;
        return CurrentRoom() is { } room
            ? new MiniRP.Core.KnowledgeLibrary(room).ContainsReference(url)
            : Knowledge?.CanReference(url) == true;
    }

    internal PluginRuntime.AssetContent Open(string url, JsonObject options) => Open(url, options, forLibrary: false);

    internal PluginRuntime.AssetContent Open(string url, JsonObject options, bool forLibrary)
    {
        var asset = ResolveAsset(url, options);
        return forLibrary ? asset : LibraryAssetAccess.Protect(asset);
    }

    private PluginRuntime.AssetContent ResolveAsset(string url, JsonObject options)
    {
        if (AgentLibraryBridge.IsLocator(url))
            throw new UnauthorizedAccessException("This Library projection exposes records. Use the Library Skill to read them.");
        if (url == CodeMode.GuideUrl || url == CodeMode.LibraryUrl)
            return PresetKnowledge.TextAsset(PluginRuntime.Resource(url == CodeMode.GuideUrl
                ? "MiniRP.BasePlugin.codemode.guide" : "MiniRP.BasePlugin.codemode.index"), "codemode.md");
        if (PluginProjectAssets.IsHandle(url)) return (Project ?? throw MissingGrant()).Open(url);
        if (url.StartsWith(AgentTemplate.Preset, StringComparison.Ordinal) && templateWorkspace is { } owner &&
            owner.PresetId == environment().GetString("preset"))
        {
            JsonObject? document;
            try { document = AgentTemplate.ReadLocalDocument(owner, owner.Config, url); }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { document = null; }
            if (document is not null) return AgentTemplate.AsAsset(document);
        }
        if (url.StartsWith(PluginRuntime.HostSkillAsset, StringComparison.Ordinal) && role == "preset")
            return PluginRuntime.HostSkillReference(url);
        if (url.StartsWith(PluginDevelopmentDocs.Prefix, StringComparison.Ordinal)) return PluginDevelopmentDocs.Open(url);
        if (url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal))
        {
            if (!CanReferenceCoreLibrary(url)) throw MissingGrant();
            if (ResearchAssets.IsLibraryUrl(url))
            {
                var entries = CurrentResearch(true)!.Entries(default);
                var contents = string.Join('\n', entries.Select(entry => $"- {entry.Title}: {entry.Url}"));
                return PresetKnowledge.TextAsset("# Search cache\n\n" + contents, "search-cache.md");
            }
            if (CurrentRoom() is { } room) return new MiniRP.Core.KnowledgeLibrary(room).Open(url);
            return Knowledge!.Open(url);
        }
        if (AgentAssetStorage.IsUrl(url))
            return storage.Find(url) is not null ? storage.Open(url) with { AccessBinding = OwnedLibraryBinding() } :
                runtime.OpenAttachmentAsset(ReceivedFile(url) ?? throw MissingGrant()) with { Writable = false };
        if (ResearchAssets.IsUrl(url))
        {
            var research = ResearchFor(url);
            return research.Open(url) with { Writable = research.IsDraft(url) };
        }
        if (MessageAttachments.IsAttachmentUrl(url))
        {
            var file = FileGrant(url) ?? throw MissingGrant();
            void CheckGrant() { if (FileGrant(url) is null) throw MissingGrant(); }
            return MessageAttachments.IsQuote(file)
                ? PresetKnowledge.TextAsset(file.GetString("text"), "quote.txt") with { MimeType = "text/plain" }
                : HistoryAttachments.Open(history, url, file.GetString("text"), CheckGrant) ?? runtime.OpenAttachmentAsset(file);
        }
        var grant = Load()[url] as JsonObject;
        if (grant is null)
            return Development?.OpenPublicAsset(url, options) ?? throw MissingGrant();
        var asset = runtime.OpenAgentAsset(url, grant.GetString("package"), grant.GetString("signer"), LibraryEnvironment(), options);
        return grant.GetBoolean("read_only") ? asset with { Writable = false } : asset;
    }

    internal PluginRuntime.AssetWatchState Watch(string url) => (Project ?? throw MissingGrant()).Watch(url);

    internal bool CanObserve(string url) => Load()[url] is JsonObject grant &&
        runtime.CanObserveAgentAsset(url, grant.GetString("package"), grant.GetString("signer"), environment().GetString("preset"));

    internal FlowSession.Binding WatchFlow(string url, bool library = false) => PluginProjectAssets.IsHandle(url)
        ? (Project ?? throw MissingGrant()).WatchFlow(url, library)
        : runtime.AgentAssetFlow(url, environment().GetString("preset"), () => Load()[url] as JsonObject ?? throw MissingGrant(), library);

    private LibraryAccessBinding? OwnedLibraryBinding() => LibraryAccessBinding.Available("session", environment().GetString("session"));

    internal Task<JsonObject> Edit(string method, string url, JsonObject args, CancellationToken ct)
    {
        if (SearchCache.IsManagedLibraryUrl(url) || AgentLibraryBridge.IsLocator(url))
            throw new UnauthorizedAccessException("This Library is read-only.");
        if (PluginProjectAssets.IsHandle(url)) return (Project ?? throw MissingGrant()).Edit(method, url, args, ct);
        if (protectDraftAssets) PluginProjectAssets.RequireWritable(db, url);
        if (AgentAssetStorage.IsUrl(url)) return storage.Edit(method, url, args, ct);
        if (ResearchAssets.IsUrl(url)) return EditResearch(url, (store, token) => store.Edit(method, url, args, token), ct);
        var grant = Load()[url] as JsonObject ?? throw MissingGrant();
        if (grant.GetBoolean("read_only")) throw new UnauthorizedAccessException("The agent shared read access to this Asset.");
        var context = LibraryEnvironment();
        void CheckGrant()
        {
            var current = LibraryEnvironment();
            if (current.GetString("preset") != context.GetString("preset") ||
                current.GetString("_library_role") != context.GetString("_library_role") ||
                !JsonNode.DeepEquals(grant, Load()[url])) throw MissingGrant();
        }
        return runtime.EditAgentAsset(url, grant.GetString("package"), grant.GetString("signer"), context, method, args, ct, CheckGrant);
    }

    internal async Task<JsonObject> Ripgrep(JsonObject args, bool replace, CancellationToken ct, AgentLibraryBridge? libraries = null)
    {
        var url = args.GetString("asset");
        if (url.Length == 0 || args.ContainsKey("path") || args.ContainsKey("string") || args.ContainsKey("blob"))
            throw new ArgumentException("Supply one authorized AssetURL.");
        if (AgentLibraryBridge.IsLocator(url))
            throw new UnauthorizedAccessException("This Library projection exposes records. Use the Library Skill to read them.");
        if (SearchCache.IsManagedLibraryUrl(url))
        {
            if (replace) throw new UnauthorizedAccessException("This Library is read-only.");
            if (libraries is not null) return await libraries.Ripgrep(url, args, replace, ct);
            var resource = await LibraryResource(url, ct);
            using var bridge = new AgentLibraryBridge((_, _) => Task.FromResult(resource));
            return await bridge.Ripgrep(url, args, false, ct);
        }
        var content = Open(url, new());
        var library = content.IsLibrary;
        if (library && (PluginProjectAssets.IsHandle(url) || AgentAssetStorage.IsUrl(url) || !replace))
        {
            if (libraries is not null) return await libraries.Ripgrep(url, args, replace, ct);
            var resource = await LibraryResource(url, ct);
            return await resource.Ripgrep(args, replace, ct);
        }
        if (replace && (library || !args.GetBoolean("dryRun"))) return await Edit("ripgrep", url, args, ct);
        if (replace) _ = PrepareWrite(url);
        if (!library && !replace && await RipgrepStream.TrySearch(content, args, ct) is { } streamed)
        {
            foreach (var file in streamed.GetArray("files").OfType<JsonObject>()) file["asset"] = url;
            return streamed;
        }
        if (!replace && content.Text.Length > 0 && args["pattern"] is JsonValue)
            return StorageSession.RipgrepImage(System.Text.Encoding.UTF8.GetBytes(content.Text), args, false, ct).Result;
        var data = await LibraryDb.ReadBytes(content, MessageAttachments.MaxAssetBytes, ct);
        return StorageSession.RipgrepImage(data, args, replace, ct).Result;
    }

    internal Func<Stream, CancellationToken, Task<JsonObject>> PrepareWrite(string url)
    {
        if (SearchCache.IsManagedLibraryUrl(url) || AgentLibraryBridge.IsLocator(url))
            throw new UnauthorizedAccessException("This Library is read-only.");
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

    internal async Task<AgentLibraryBridge.Resource> LibraryResource(string url, CancellationToken ct)
    {
        if (ResearchAssets.IsLibraryUrl(url))
        {
            if (!CanReadResearch(url) || CurrentResearch(migrate: true) is not { } store) throw MissingGrant();
            var cache = store.Cache;
            cache.EnsureMigrated(ct);
            foreach (var record in cache.PageRecords().Values) GrantCacheAsset(record);
            foreach (var records in cache.QueryRecords().Values)
                foreach (var record in records.OfType<JsonObject>()) GrantCacheAsset(record);
            var researchContext = environment();
            var preset = researchContext.GetString("preset");
            var room = researchContext.GetString("room", researchContext.GetString("chat"));
            var role = LibraryRole;
            if (string.IsNullOrEmpty(role) || role == "*") role = "reader";
            void Check(bool write)
            {
                var current = environment();
                if (write || !CanReadResearch(url) || current.GetString("preset") != preset ||
                    current.GetString("room", current.GetString("chat")) != room || CurrentResearch() is not { } active ||
                    active.Cache.FilePath != cache.FilePath)
                    throw MissingGrant();
            }
            return ObserveResearch(new([], Check, ReadOnlyPath: cache.FilePath, DirectWrite: false,
                Policy: SearchCache.Policy, Role: role,
                AccessBinding: presetResearch is not null ? LibraryAccessBinding.Available("preset", preset) :
                    LibraryAccessBinding.Available("room", room),
                Diagnostic: () => "This cache Library is read-only."));
        }
        if (url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal) && !ResearchAssets.IsLibraryUrl(url))
        {
            var knowledgePreset = environment().GetString("preset");
            if (!WorkspaceIds.IsValid(knowledgePreset)) throw MissingGrant();
            var canonical = MiniRP.Core.KnowledgeLibrary.LibraryUrl(knowledgePreset);
            var legacyFacts = MiniRP.Core.KnowledgeLibrary.LegacyFactsUrl;
            if (url is var target && (target == canonical || target == legacyFacts))
            {
                if (!CanAccessKnowledge(false)) throw MissingGrant();
                var knowledgeRole = KnowledgeRole;
                if (CurrentRoom() is { } room)
                {
                    if (!MiniRP.Core.KnowledgeLibrary.CanAccess(knowledgeRole, false, preset: false)) throw MissingGrant();
                    var library = new MiniRP.Core.KnowledgeLibrary(room);
                    library.EnsureMigrated(ct);
                    var view = url == legacyFacts ? RoomLibraryView.Facts : RoomLibraryView.Knowledge;
                    void CheckRoom(bool write)
                    {
                        if (!MiniRP.Core.KnowledgeLibrary.CanAccess(knowledgeRole, write, preset: false) ||
                            environment().GetString("preset") != knowledgePreset || CurrentRoom() is not { } current ||
                            current.PresetId != knowledgePreset || current.ChatId != room.ChatId) throw MissingGrant();
                    }
                    return new([], CheckRoom, library.FilePath,
                        DirectWrite: MiniRP.Core.KnowledgeLibrary.CanAccess(knowledgeRole, true, preset: false),
                        ConfigureWritable: library.ObserveLibrary,
                        LockPath: library.FilePath,
                        ObservationPath: RoomLibrary.Observation(room.ChatRoot, view),
                        PublishesChanges: true,
                        RoomObservation: new(room.ChatId, view),
                        Policy: MiniRP.Core.KnowledgeLibrary.RoomPolicy, Role: knowledgeRole);
                }
                if (!MiniRP.Core.KnowledgeLibrary.CanAccess(knowledgeRole, false, preset: true) ||
                    Knowledge is not { } presetKnowledge) throw MissingGrant();
                presetKnowledge.EnsureMigrated(ct);
                void CheckPreset(bool write)
                {
                    if (!MiniRP.Core.KnowledgeLibrary.CanAccess(knowledgeRole, write, preset: true) ||
                        environment().GetString("preset") != knowledgePreset || CurrentRoom() is not null) throw MissingGrant();
                }
                return new([], CheckPreset, presetKnowledge.LibraryPath,
                    DirectWrite: MiniRP.Core.KnowledgeLibrary.CanAccess(knowledgeRole, true, preset: true),
                    ConfigureWritable: presetKnowledge.ObserveLibrary,
                    LockPath: presetKnowledge.LibraryPath,
                    ObservationPath: presetKnowledge.LibraryPath,
                    PublishesChanges: true,
                    Policy: MiniRP.Core.KnowledgeLibrary.PresetPolicy, Role: knowledgeRole,
                    PresetObservation: PresetLibraryView.Knowledge, AccessBinding: new("preset", knowledgePreset));
            }
        }
        if (PluginProjectAssets.IsHandle(url))
            return await (Project ?? throw MissingGrant()).OpenLibrary(url, ct);
        var source = Open(url, new(), forLibrary: true);
        if (AgentAssetStorage.IsUrl(url) && source.Writable && storage.Find(url) is not null)
            return storage.Library(url) with { AccessBinding = source.AccessBinding };
        var sourcePreset = environment().GetString("preset");
        return new([], write =>
        {
            if (write) throw new UnauthorizedAccessException("This library is read-only.");
            if (environment().GetString("preset") != sourcePreset || Open(url, new()).Generation != source.Generation)
                throw MissingGrant();
        }, ConnectAsync: token => LibraryDb.ReadSnapshot(directory, source, token), AccessBinding: source.AccessBinding);
    }

    private ResearchAssets RequireResearchWrite(string url) =>
        CanUseLibrary("research") && ResearchFor(url) is { } store && store.IsDraft(url)
            ? store : throw new UnauthorizedAccessException("Only the current uncommitted research draft can be edited.");


    internal async Task<JsonObject> EditResearch(string url, Func<ResearchAssets, CancellationToken, Task<JsonObject>> edit, CancellationToken ct)
    {
        var store = RequireResearchWrite(url);
        if (Research is not null || presetResearch is not null || store.CacheReady) return await edit(store, ct);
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
            else if (!ResearchAssets.IsLibraryUrl(url) && url.StartsWith(PresetKnowledge.Prefix, StringComparison.Ordinal) && CanReferenceCoreLibrary(url))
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
            try { Import(file, key); }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error))
            {
                // Do not mark a failed import complete. One damaged worker must not
                // prevent opening PresetAgent or importing the other workers.
            }
        }

        void Import(string file, string key)
        {
            using var source = MemoryDb.ReadOnly(file);
            if (!source.HasEntriesTable()) return;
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
