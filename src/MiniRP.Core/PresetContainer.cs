using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The turn owns a snapshot. A validated transaction replaces that staged
// snapshot, never the configuration in use by a running Agent.
internal sealed class PresetContainer(Workspace world, AgentSession? session, PluginRuntime? plugins, JsonObject config) : IDisposable
{
    private readonly string id = WorkspaceIds.New();
    private readonly Dictionary<string, (string Path, FileLease Lease)> handles = new(StringComparer.Ordinal);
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

    internal AgentSkill Editing()
    {
        var tools = new JsonArray(Tools.Define("getContainer", "Get the ContainerURL for this preset and its Agent templates."));
        if (config.GetString("setup_status") == "draft")
            tools.AddNode(Tools.Define("finish_preset_setup", "Finish after the user confirms the experience and search settings."));
        return new("preset-editing", "Open the current preset and its templates.", tools, async (name, _, ct) =>
        {
            if (name == "getContainer") return JsonValue.Create(Container);
            await gate.WaitAsync(ct);
            try
            {
                PresetDesign.RequireSetupChoices(config);
                config["setup_status"] = "complete";
                return new JsonObject { ["completed"] = true };
            }
            finally { gate.Release(); }
        }, Required: true, Instructions: """
            Open preset.library (store preset), catalog.library (read-only store catalog), or templates/<role>.library
            (store template) using containerFS. Read key root with library.transaction. Preserve unrelated fields,
            put the complete revised document at root with mode readwrite, then close the handle.
            The catalog lists template URLs and background Assets. Assign a matching URL in agentTemplates[role].
            To customize an assigned template, edit its instructions in the template file. The original stays intact.
            Set chat_mode to character, tabletop or ensemble, and agentic_search to a boolean. Set appearance.character_avatars
            by character id to an authorized image Asset URL. Read back the normalized preset after writing it.
            """) { UsesSessionState = true };
    }

    internal AgentSkill Files() => new("containerFS", "Open and close preset files.", new(
        Tools.Define("entries", "List the available file paths and FileURLs.", new() { ["container"] = Tools.String() }, "container"),
        Tools.Define("getFile", "Return the FileURL for a relative path.", new() { ["container"] = Tools.String(), ["path"] = Tools.String() }, "container", "path"),
        Tools.Define("open", "Open a FileURL and get an AssetURL for Library transactions.", new() { ["file"] = Tools.String() }, "file"),
        Tools.Define("close", "Release the open AssetURL.", new() { ["url"] = Tools.String() }, "url")),
        FileOperation, Required: true) { UsesSessionState = true, FileLibrary = Transaction };

    private async Task<JsonNode?> FileOperation(string method, JsonObject args, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (method is "entries" or "getFile" && args.GetString("container") != Container)
                throw new UnauthorizedAccessException("Choose this preset's container.");
            switch (method)
            {
                case "entries":
                    return new JsonObject { ["files"] = new JsonArray(Paths.Select(path =>
                        (JsonNode)new JsonObject { ["path"] = path, ["file"] = FileUrl(path) }).ToArray()) };
                case "getFile":
                    var path = args.GetString("path");
                    if (!Paths.Contains(path)) throw new FileNotFoundException("Unknown preset file.");
                    return FileUrl(path);
                case "open":
                    var entry = Paths.FirstOrDefault(p => FileUrl(p) == args.GetString("file"))
                        ?? throw new UnauthorizedAccessException("Use a FileURL from this preset.");
                    var handle = "minirp://assets/minirp.preset/file-" + WorkspaceIds.New();
                    handles.Add(handle, (entry, new FileLease(Path.Combine(location, entry), entry != "catalog.library")));
                    return handle;
                case "close":
                    if (!handles.Remove(args.GetString("url"), out var closed)) throw new UnauthorizedAccessException("Unknown preset handle.");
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
            .Select(url => (JsonNode?)JsonValue.Create(url)).ToArray()),
        ["backgrounds"] = plugins?.PresetBackgroundAssets(world.PresetId) ?? new JsonArray()
    };

    private async Task<JsonObject?> Transaction(JsonObject args, CancellationToken ct)
    {
        var url = args.GetString("url");
        if (!url.StartsWith("minirp://assets/minirp.preset/file-", StringComparison.Ordinal)) return null;
        await gate.WaitAsync(ct);
        try
        {
            if (!handles.TryGetValue(url, out var opened)) throw new UnauthorizedAccessException("This preset handle is closed.");
            var path = opened.Path;
            var store = path switch { "preset.library" => "preset", "catalog.library" => "catalog", _ => "template" };
            if (args.GetString("store") != store || args.GetString("mode") == "versionchange" ||
                args.GetArray("operations").Any(item => item.GetString("op") is not ("get" or "scan" or "count") &&
                    !(item.GetString("op") == "put" && item.GetString("key") == "root")))
                throw new ArgumentException("Read the document or replace its root record.");
            var template = store == "template" ? await AgentTemplate.Assigned(Templates[path], world, config, plugins, ct) : null;
            var current = template?.Document() ?? (store == "catalog" ? Catalog() : config);
            var bytes = LibraryDb.Document(store, current);
            var source = new PluginRuntime.AssetContent("application/vnd.sqlite3", bytes.Length, token => PluginRuntime.ReadBytes(bytes, token));
            async Task<JsonObject> Save(Stream input, CancellationToken token)
            {
                using var buffer = new MemoryStream();
                await input.CopyToAsync(buffer, token);
                var next = LibraryDb.ReadDocument(store, buffer.ToArray());
                if (template is null) await Validate(next, token);
                else
                {
                    var updated = AgentTemplate.Parse(template.Url, next);
                    if (updated.Role != template.Role || next.GetString("url") != template.Url)
                        throw new ArgumentException("Keep the assigned template identity and role.");
                    AgentTemplate.Save(config, updated, updated.Instructions);
                }
                return new();
            }
            return await LibraryDb.Batch(source, args, store == "catalog" ? null : Save, ct);
        }
        finally { gate.Release(); }
    }

    private async Task Validate(JsonObject next, CancellationToken ct)
    {
        bool Changed(string field) => !JsonNode.DeepEquals(next[field], config[field]);
        foreach (var field in next.Select(p => p.Key).Concat(config.Select(p => p.Key)).Distinct())
        {
            if (!Changed(field)) continue;
            if (field is not ("name" or "subtitle" or "world" or "phase" or "canon" or "chat_mode" or "agentic_search"
                or "ensemble" or "date_mode" or "sim_date" or "appearance" or "copilot" or "chat_agent" or "env_agent"
                or "agentTemplates" or "search_editor" or "page_editor" or "page_generator" or "stage"))
                throw new ArgumentException("Cannot edit this field in the preset document: " + field);
        }
        if (Changed("name")) next["name"] = PresetDesign.Name(next.GetString("name"));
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
        if (Changed("copilot") && (next["copilot"]?["enabled"] is not JsonValue enabled ||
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
                var url = roles.GetString(role);
                if (url == config.GetObject("agentTemplates").GetString(role)) continue;
                if ((await AgentTemplate.Resolve(url, world, next, plugins, ct)).Role != role)
                    throw new ArgumentException("Choose a declared template with the matching role.");
            }
        }
        if (Changed("appearance")) await ValidateAppearance(next, ct);
        ct.ThrowIfCancellationRequested();
        config.Clear();
        foreach (var field in next) config[field.Key] = field.Value?.DeepClone();
    }

    private async Task ValidateAppearance(JsonObject next, CancellationToken ct)
    {
        var value = next["appearance"] as JsonObject ?? throw new ArgumentException("Expected appearance settings.");
        var background = value.GetString("background_url");
        if (background.Length == 0) value.Remove("background_url");
        else if (background != config.GetObject("appearance").GetString("background_url"))
            (plugins ?? throw new InvalidOperationException("Preset assets are unavailable.")).RequirePresetBackground(background, world.PresetId);
        if (value.ContainsKey("background_blur") &&
            (value["background_blur"] is not JsonValue blur || !blur.TryGetValue<bool>(out _)))
            throw new ArgumentException("Use a boolean for background_blur.");
        var color = value.GetString("theme_color");
        if (color.Length == 0) value.Remove("theme_color");
        else if (color.Length == 7 && color[0] == '#' && color[1..].All(char.IsAsciiHexDigit))
            value["theme_color"] = color.ToUpperInvariant();
        else throw new ArgumentException("Provide a #RRGGBB theme color or an empty string.");
        var previous = PresetAvatars.Entries(config);
        foreach (var (character, avatar) in PresetAvatars.Entries(next).ToArray())
        {
            if (JsonNode.DeepEquals(avatar, previous[character])) continue;
            if (avatar is not JsonValue data || !data.TryGetValue<string>(out var url))
                throw new ArgumentException("Use a granted image Asset URL for a new avatar.");
            await PresetAvatars.Set(world, next, character, url,
                source => (session?.Assets ?? throw new InvalidOperationException("Preset assets are unavailable.")).Open(source, new()), ct);
        }
    }
}
