using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The editor reads its durable working document. Existing Agent sessions retain
// the templates they opened until their next safe reload boundary.
internal sealed class PresetContainer(Workspace world, AgentSession? session, PluginRuntime? plugins, JsonObject config) : IDisposable
{
    private JsonObject Runnable => session is null ? config : world.Config;
    private const string WorkingKey = "_context/editor/preset";
    private readonly string id = WorkspaceIds.New();
    private readonly string preset = world.PresetId;

    internal async Task OpenEditingHead(CancellationToken ct)
    {
        if (session is null) return;
        if (session.Db.Get(WorkingKey) is { } stored)
        {
            var record = JsonValues.ParseObject(stored);
            if (record["basis"] is JsonObject basis && record["document"] is JsonObject document)
                ReplaceView(LegacyTurnEdits.Rebase(world.Config, basis, document));
            return;
        }
        if (LegacyTurnEdits.Read(session, world.Config) is not { } migrated) return;
        await SaveDocument(migrated, ct);
        LegacyTurnEdits.PreserveOriginal(session);
    }

    private void ReplaceView(JsonObject document)
    {
        config.Clear();
        foreach (var field in document) config[field.Key] = field.Value?.DeepClone();
    }

    private void Publish(JsonObject next)
    {
        if (world.PresetId != preset) throw new InvalidOperationException("The preset changed during editing.");
        if (session is not null)
        {
            world.CommitConfig(next);
            if (session.Db.Get(WorkingKey) is not null) session.Db.WriteInternal((WorkingKey, null));
        }
        ReplaceView(next);
    }

    private async Task SaveDocument(JsonObject document, CancellationToken ct, bool dryRun = false)
    {
        var next = document.DeepClone().AsObject();
        try { await Validate(next, ct); }
        catch (ArgumentException error) when (session is not null && !dryRun)
        {
            ct.ThrowIfCancellationRequested();
            var record = new JsonObject
            {
                ["basis"] = world.Config.DeepClone(), ["document"] = document.DeepClone(),
                ["diagnostic"] = error.Message
            };
            session.Db.WriteInternal((WorkingKey, record.ToJsonString()));
            ReplaceView(document);
            return;
        }
        if (!dryRun) Publish(next);
    }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Path, FileLease Lease)> handles = new(StringComparer.Ordinal);
    private readonly string location = PresetLibrary.Location(world.Root, world.PresetId);

    public void Dispose()
    {
        foreach (var handle in handles.Values) handle.Lease.Dispose();
        handles.Clear();
        gate.Dispose();
    }

    private readonly SemaphoreSlim gate = new(1);
    private string Container => "minirp://containers/" + id;
    private string FileUrl(string path) => "minirp://files/" + id + "/" + Uri.EscapeDataString(path);
    private static string TemplatePath(string role) => $"templates/{role}.library";
    private static readonly Dictionary<string, string> Templates = AgentTemplate.Roles.ToDictionary(TemplatePath);
    private static readonly string[] Paths = ["preset.library", "catalog.library", .. Templates.Keys];

    internal AgentSkill Editing() => new("PresetEditing", "Edit preset.library (preset/root) and templates/<role>.library (template/root). Start with the guide's editPresetFile helper.\n- Only installed assets in catalog.library (catalog/root.backgrounds) can be used for appearance.background_url. Set appearance.background_blur as a boolean. Delegate missing assets to PluginAgent.", new(),
        (_, _, _) => throw new InvalidOperationException(), Required: true,
        Important: "Use the PresetEditing documentation root for file access and a working example. Validate the draft before completing setup.",
        Instructions: """
            Character setup. You need only preset.library and templates/chat.library. Both use key root. File listing is optional via await api.ContainerFS.entries(dir). Store names are in db.objectStoreNames.
            First exec: copy and run the entire block below. editPresetFile is example code you define here. The top-level function persists automatically on success. No globalThis. The first call only reads.
            ```js
            async function editPresetFile(path, store, change) {
              const fs = api.ContainerFS, dir = await api.Storage.getContainer("preset")
              const url = await fs.open(await fs.getFile(dir, path), change ? ["read","write"] : ["read"])
              try {
                const db = await (change ? api.Library.transform(url) : api.Library.read(url))
                try {
                  const doc = await db.get(store, "root")
                  if (change) { change(doc); await db.put(store, doc, "root") }
                  const saved = await db.get(store, "root")
                  await db.finish()
                  return {name:saved.name, mode:saved.chat_mode, search:saved.agentic_search, setup:saved.setup_status, instructions:saved.instructions, diagnostic:db.diagnostic}
                } finally { await db[Symbol.asyncDispose]() }
              } finally { await fs.close(url) }
            }
            return await editPresetFile("preset.library","preset")
            ```
            Next exec: adapt the example to the user's choices. Do not overwrite unrelated settings. Check the diagnostic before continuing.
            ```js
            return await editPresetFile("preset.library","preset", d => {
              d.name = "The Orchard"; d.chat_mode = "character"; d.agentic_search = false
              d.chat_agent.greeting_system_message = "Offer the visitor a basket of apples."
              d.copilot = {enabled:false, player_prompt:""}
            })
            ```
            Next exec: update the character's voice, situation, boundaries and player role. Preserve role and URL. For existing characters read the template first by omitting the callback.
            ```js
            return await editPresetFile("templates/chat.library","template", t => { t.instructions = "You play the orchard keeper. Speak in short, warm phrases. Never decide the visitor's actions." })
            ```
            Final exec: once authorized and verified, finish a draft in a separate write. Verify setup and diagnostic.
            ```js
            return await editPresetFile("preset.library","preset", d => { d.setup_status = "complete" })
            ```
            For existing presets keep the chosen mode and settings unless asked to change them. The optional catalog.library uses read-only store catalog, key root. Use templates/<role>.library for other roles. For ensembles, imports and repairs see manual topic preset-creation.
            """) { ManagedFiles = FileOperation, FileRipgrep = Ripgrep, FileLibraryResource = OpenLibrary };

    private async Task<JsonNode?> FileOperation(string method, JsonObject args, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (method is "entries" or "getFile" or "getDirectory" && args.GetString("container") != Container)
                throw new UnauthorizedAccessException("Choose this preset's container.");
            switch (method)
            {
                case "getContainer": return Container;
                case "entries":
                    return new JsonObject { ["files"] = new JsonArray(Paths.Select(path =>
                        (JsonNode)new JsonObject { ["path"] = path, ["file"] = FileUrl(path) }).ToArray()) };
                case "getFile":
                    var path = args.GetString("path");
                    if (!Paths.Contains(path)) throw new FileNotFoundException("Unknown preset file.");
                    return FileUrl(path);
                case "getDirectory":
                    var directory = args.GetString("path");
                    if (directory is not ("" or "templates")) throw new DirectoryNotFoundException("Unknown preset directory.");
                    return FileUrl(directory);
                case "stat":
                    var selected = args.GetString("file");
                    if (selected == FileUrl("") || selected == FileUrl("templates"))
                        return new JsonObject { ["path"] = selected == FileUrl("") ? "" : "templates", ["kind"] = "directory", ["size"] = 0 };
                    var item = Paths.FirstOrDefault(p => FileUrl(p) == selected)
                        ?? throw new UnauthorizedAccessException("Use a PathURL from this preset.");
                    var (store, _, document) = await Snapshot(item, ct);
                    using (var view = LibraryDb.Projection(store, false, db => db.Put(store, "root", document)))
                        return new JsonObject { ["path"] = item, ["kind"] = "file", ["size"] = view.SizeBytes };
                case "rename": throw new UnauthorizedAccessException("Preset file names are managed by the host.");
                case "open":
                    var entry = Paths.FirstOrDefault(p => FileUrl(p) == args.GetString("file"))
                        ?? throw new UnauthorizedAccessException("Use a PathURL from this preset.");
                    var handle = "minirp://assets/minirp.preset/file-" + WorkspaceIds.New();
                    if (!handles.TryAdd(handle, (entry, new FileLease(Path.Combine(location, entry), entry != "catalog.library"))))
                        throw new IOException("Unable to allocate preset handle.");
                    return handle;
                case "close":
                    if (!handles.TryRemove(args.GetString("url"), out var closed)) throw new UnauthorizedAccessException("Unknown preset handle.");
                    closed.Lease.Dispose();
                    return new JsonObject { ["closed"] = true };
                default: throw new ArgumentException("Unknown file operation.");
            }
        }
        finally { gate.Release(); }
    }

    private JsonObject Catalog() => new()
    {
        ["templates"] = new JsonArray(AgentTemplate.Roles.Select(AgentTemplate.BaseUrl)
            .Concat(plugins?.TemplateUrls(world.PresetId) ?? [])
            .Concat(config.GetObject("agentTemplateAssets").Select(entry => entry.Key)).Distinct()
            .Select(url => (JsonNode?)AssetUrlValue.Write(url)).ToArray()),
        ["backgrounds"] = plugins?.PresetBackgroundAssets(world.PresetId) ?? new JsonArray()
    };

    private async Task<(string Store, AgentTemplate? Template, JsonObject Document)> Snapshot(string path, CancellationToken ct)
    {
        var store = path switch { "preset.library" => "preset", "catalog.library" => "catalog", _ => "template" };
        var template = store == "template" ? await AgentTemplate.Assigned(Templates[path], world, config, plugins, ct) : null;
        var current = template?.Document() ?? (store == "catalog" ? Catalog() : config);
        return (store, template, current == config ? config.DeepClone().AsObject() : current);
    }

    private async Task SaveSnapshot(string store, AgentTemplate? template, JsonObject next, bool dryRun, CancellationToken ct)
    {
        if (store == "catalog") throw new UnauthorizedAccessException("The preset catalog is read-only.");
        if (template is null) await SaveDocument(next, ct, dryRun);
        else
        {
            var updated = AgentTemplate.Parse(template.Url, next);
            if (updated.Role != template.Role || AssetUrlValue.Read(next["url"]) != template.Url)
                throw new ArgumentException("Keep the assigned template identity and role.");
            var assigned = Runnable.DeepClone().AsObject();
            AgentTemplate.Save(assigned, updated, updated.Instructions);
            if (session?.Db.Get(WorkingKey) is not null) throw new InvalidOperationException("Resolve preset diagnostics before assigning a template.");
            if (!dryRun) Publish(assigned);
        }
    }

    private async Task<AgentLibraryBridge.Resource?> OpenLibrary(string url, CancellationToken ct)
    {
        if (!url.StartsWith("minirp://assets/minirp.preset/file-", StringComparison.Ordinal)) return null;
        await gate.WaitAsync(ct);
        try
        {
            if (!handles.TryGetValue(url, out var opened)) throw new UnauthorizedAccessException("This preset handle is closed.");
            var (store, _, baseline) = await Snapshot(opened.Path, ct);
            void Check(bool _)
            {
                if (!handles.TryGetValue(url, out var current) || current.Path != opened.Path)
                    throw new UnauthorizedAccessException("This preset handle is closed.");
            }
            async Task<JsonObject> Apply(JsonObject next, bool dryRun, CancellationToken token)
            {
                await gate.WaitAsync(token);
                try
                {
                    Check(true);
                    var (_, template, current) = await Snapshot(opened.Path, token);
                    if (!JsonNode.DeepEquals(current, baseline))
                        throw new IOException("The preset changed. Reopen the library before editing.");
                    await SaveSnapshot(store, template, next, dryRun, token);
                    if (!dryRun) baseline = (await Snapshot(opened.Path, token)).Document;
                    return baseline;
                }
                finally { gate.Release(); }
            }
            return AgentLibraryBridge.Document(store, baseline, store == "catalog" ? null : Apply, Check) with
            {
                Diagnostic = () => store == "preset" && session?.Db.Get(WorkingKey) is { } working
                    ? JsonValues.ParseObject(working).GetString("diagnostic") : null
            };
        }
        finally { gate.Release(); }
    }

    private async Task<JsonObject?> Ripgrep(JsonObject args, bool replace, CancellationToken ct)
    {
        var resource = await OpenLibrary(args.GetString("asset"), ct);
        if (resource is null) return null;
        var result = await resource.Ripgrep(args, replace, ct);
        if (replace && resource.Diagnostic?.Invoke() is { } diagnostic) result["diagnostic"] = diagnostic;
        return result;
    }

    private async Task Validate(JsonObject next, CancellationToken ct)
    {
        var config = Runnable;
        bool Changed(string field) => !JsonNode.DeepEquals(next[field], config[field]);
        foreach (var field in next.Select(p => p.Key).Concat(config.Select(p => p.Key)).Distinct())
        {
            if (!Changed(field)) continue;
            if (field is not ("groupId" or "name" or "default_room_name" or "subtitle" or "world" or "phase" or "canon" or "chat_mode" or "agentic_search"
                or "ensemble" or "date_mode" or "sim_date" or "appearance" or "copilot" or "chat_agent" or "env_agent"
                or "agentTemplates" or "search_editor" or "page_editor" or "page_generator" or "stage" or "setup_status"))
                throw new UnauthorizedAccessException("Cannot edit this field in the preset document: " + field);
        }
        if (Changed("setup_status"))
        {
            if (next.GetString("setup_status") != "complete") throw new UnauthorizedAccessException("Only completion of a draft is allowed.");
            PresetDesign.RequireSetupChoices(config);
            if (session?.Db.Get(WorkingKey) is not null) throw new InvalidOperationException("Resolve preset diagnostics before completing setup.");
        }
        if (Changed("groupId"))
        {
            try { PrincipalGroup.FromPreset(world.PresetId, next); }
            catch (InvalidDataException error) { throw new ArgumentException("Invalid preset groupId.", error); }
        }
        if (Changed("name")) next["name"] = PresetDesign.Name(next.GetString("name"));
        if (Changed("default_room_name") && next.ContainsKey("default_room_name"))
        {
            if (next["default_room_name"] is not JsonValue roomName || !roomName.TryGetValue<string>(out var value))
                throw new ArgumentException("Use a string for default_room_name.");
            next["default_room_name"] = value.Trim().Length == 0 ? "" : PresetDesign.Name(value);
        }
        if (Changed("agentic_search") && (next["agentic_search"] is not JsonValue search || !search.TryGetValue<bool>(out _)))
            throw new ArgumentException("Use a boolean for agentic_search.");
        if (Changed("chat_mode") || Changed("ensemble"))
        {
            var target = config.DeepClone().AsObject();
            var mode = next.GetString("chat_mode");
            PresetDesign.SetExperience(target, new()
            {
                ["mode"] = mode, ["agentic_search"] = next["agentic_search"]?.DeepClone(),
                ["ensemble"] = next["ensemble"]?.DeepClone()
            }, () => world.ChatEntries(world.PresetId).Any());
            if (mode == "ensemble") next["ensemble"] = target["ensemble"]!.DeepClone();
            else if (Changed("ensemble")) throw new ArgumentException("Ensemble data needs ensemble mode.");
        }
        if (Changed("date_mode")) WorldCalendar.Configure(next, next.GetString("date_mode"), WorldCalendar.Today);
        if (Changed("sim_date")) WorldCalendar.RequireDate(next.GetString("sim_date"));
        if (Changed("copilot") && (next["copilot"] is not JsonObject copilot || copilot["enabled"] is not JsonValue enabled ||
            !enabled.TryGetValue<bool>(out _) || next.GetObject("copilot").GetString("player_prompt").Length > 16000))
            throw new ArgumentException("Provide a Copilot switch and up to 16,000 characters of instructions.");
        foreach (var (section, key) in new[] { ("chat_agent", "greeting_system_message"), ("env_agent", "chat_identity") })
        {
            if (!Changed(section)) continue;
            var previous = config.GetObject(section);
            var document = next[section] as JsonObject ?? throw new ArgumentException("Expected Agent settings.");
            if (document.Select(e => e.Key).Concat(previous.Select(e => e.Key)).Any(field =>
                    field != key && !JsonNode.DeepEquals(document[field], previous[field])))
                throw new ArgumentException("Edit system instructions through the assigned template Library.");
            var text = document.GetString(key);
            if (key == "chat_identity")
            {
                if (string.IsNullOrWhiteSpace(text)) document.Remove(key);
                else document[key] = PresetDesign.Name(text);
            }
        }
        if (Changed("agentTemplates"))
        {
            var roles = next.GetObject("agentTemplates");
            if (roles.Count != AgentTemplate.Roles.Length) throw new ArgumentException("Keep all Agent roles.");
            foreach (var role in AgentTemplate.Roles)
            {
                var url = AssetUrlValue.Read(roles[role]);
                if (url == PresetLibrary.AssetReference(config.GetObject("agentTemplates"), role)) continue;
                if ((await AgentTemplate.Resolve(url, world, next, plugins, ct)).Role != role)
                    throw new ArgumentException("Choose a declared template with the matching role.");
            }
        }
        if (Changed("appearance")) await ValidateAppearance(next, ct);
        ct.ThrowIfCancellationRequested();

    }

    private async Task ValidateAppearance(JsonObject next, CancellationToken ct)
    {
        var config = Runnable;
        var value = next["appearance"] as JsonObject ?? throw new ArgumentException("Expected appearance settings.");
        var background = PresetLibrary.AssetReference(value, "background_url");
        if (background != "" && background != PresetLibrary.AssetReference(config.GetObject("appearance"), "background_url"))
            (plugins ?? throw new InvalidOperationException("Preset assets are unavailable.")).RequirePresetBackground(background, world.PresetId);
        if (value.ContainsKey("background_blur") &&
            (value["background_blur"] is not JsonValue blur || !blur.TryGetValue<bool>(out _)))
            throw new ArgumentException("Use a boolean for background_blur.");
        var color = value.GetString("theme_color");
        if (color.Length == 0) value.Remove("theme_color");
        else if (color.Length == 7 && color[0] == '#' && color[1..].All(char.IsAsciiHexDigit))
            value["theme_color"] = color.ToUpperInvariant();
        else throw new ArgumentException("Provide a #RRGGBB theme color or an empty string.");
        var previous = PresetAvatars.Entries(Runnable);
        foreach (var (character, avatar) in PresetAvatars.Entries(next).ToArray())
        {
            if (JsonNode.DeepEquals(avatar, previous[character])) continue;
            var url = AssetUrlValue.Read(avatar);
            await PresetAvatars.Set(world, next, character, url,
                source => (session?.Assets ?? throw new InvalidOperationException("Preset assets are unavailable.")).Open(source, new()), ct);
        }
    }
}
