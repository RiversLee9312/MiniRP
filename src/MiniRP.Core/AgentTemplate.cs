using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record AgentTemplate(string Url, string Role, string Name, string Instructions)
{
    internal const string Base = "minirp://assets/minirp.base/agent-";
    internal const string Preset = "minirp://assets/minirp.preset/";
    internal static readonly string[] Roles = ["chat", "env", "preset", "search", "fetch", "copilot", "plugin", "temporary",
        "title", "model-help", "media-description", "plugin-generation"];
    internal static string BaseUrl(string role) => Base + (role == "fetch" ? "browser" : role);
    internal static AgentTemplate BuiltIn(string role) => PluginRuntime.DefaultAgentTemplates[role];

    internal static AgentTemplate Parse(string url, JsonObject json)
    {
        var role = json.GetString("role");
        var name = json.GetString("name").Trim();
        if (!Roles.Contains(role, StringComparer.Ordinal) || name.Length is 0 or > 120 ||
            json["instructions"] is not JsonValue value || !value.TryGetValue<string>(out var instructions) || instructions.Length > 32000)
            throw new InvalidDataException("A template requires a supported role, a name and up to 32,000 characters of instructions.");
        return new(url, role, name, instructions);
    }

    internal static void ValidateDeclarations(JsonObject manifest, bool signed, IReadOnlyDictionary<string, PluginAsset> assets)
    {
        if (!manifest.ContainsKey("agentTemplates")) return;
        if (!signed || manifest["agentTemplates"] is not JsonArray templates || templates.Count > 64)
            throw new InvalidDataException("Declare up to 64 agent template Asset URLs in a signed manifest.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in templates)
        {
            var url = JsonValues.GetText(node);
            if (PluginUrls.Route(url, "assets").Split('/') is not [var package, var id] || package != manifest.GetString("packageName") ||
                !seen.Add(url) || !assets.TryGetValue(id, out var asset) || asset.Accessibility != "public" || asset.MimeType != "application/json")
                throw new InvalidDataException("A template must be a unique public JSON Asset owned by the declaring plugin.");
        }
    }

    internal static string PresetUrl(JsonObject config, string role) => Preset + "agent-" + config.GetString("id").Replace("-", "") + "-" + role;

    private static string LocalUrl(JsonObject config, AgentTemplate source) =>
        source.Url.StartsWith(Preset, StringComparison.Ordinal) ? source.Url :
        source.Url == BaseUrl(source.Role) ? PresetUrl(config, source.Role) :
        PresetUrl(config, source.Role) + "-" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(source.Url)))[..16];

    internal static AgentTemplate Save(JsonObject config, AgentTemplate source, string prompt)
    {
        var edited = source with { Url = LocalUrl(config, source), Instructions = prompt };
        var assets = config.GetObject("agentTemplateAssets");
        if (assets.Parent is null) config["agentTemplateAssets"] = assets;
        assets[edited.Url] = edited.Document();
        var roles = config.GetObject("agentTemplates");
        if (roles.Parent is null) config["agentTemplates"] = roles;
        roles[edited.Role] = edited.Url;
        return edited;
    }

    // Persist customizations in the preset document so branches, exports and imports carry their template Assets.
    internal static void Migrate(JsonObject config)
    {
        var references = config.GetObject("agentTemplates");
        var assets = config.GetObject("agentTemplateAssets");
        // A preset imported under a new UUID owns its own copies of the embedded template Assets.
        foreach (var (old, document) in assets.ToArray())
        {
            if (document is not JsonObject entry || !old.StartsWith(Preset + "agent-", StringComparison.Ordinal)) continue;
            var suffix = old[(Preset.Length + 6)..];
            if (suffix.Length < 34 || suffix[32] != '-' || !Guid.TryParseExact(suffix[..32], "N", out _)) continue;
            var target = Preset + "agent-" + config.GetString("id").Replace("-", "") + suffix[32..];
            if (target == old) continue;
            assets.Remove(old);
            entry["url"] = target;
            assets[target] = entry;
            foreach (var key in references.Where(item => JsonValues.GetText(item.Value) == old).Select(item => item.Key).ToArray())
                references[key] = target;
        }
        foreach (var role in Roles)
        {
            if (!references.ContainsKey(role)) references[role] = BaseUrl(role);
            if (config[role + "_agent"] is not JsonObject legacy || !legacy.Remove("system_prompt", out var value)) continue;
            var prompt = JsonValues.GetText(value);
            if (prompt.Length == 0) { references[role] = BaseUrl(role); continue; }
            var url = PresetUrl(config, role);
            assets[url] = (BuiltIn(role) with { Url = url, Instructions = prompt }).Document();
            references[role] = url;
        }
        if (references.Parent is null) config["agentTemplates"] = references;
        if (assets.Count > 0 && assets.Parent is null) config["agentTemplateAssets"] = assets;
    }

    internal static AgentSkill Editing(Workspace world, JsonObject staged, PluginRuntime? plugins)
    {
        return new("agents", "Discover agent template Assets and edit this preset's templates.", new(
            Tools.Define("list_agent_templates", "List available templates and their Asset URLs."),
            Tools.Define("assign_agent_template", "Use a declared or preset-owned template for its role in this preset.", new() { ["url"] = Tools.String() }, "url"),
            Tools.Define("read_agent_template", "Read a template by Asset URL.", new() { ["url"] = Tools.String() }, "url"),
            Tools.Define("edit_agent_template", "Save a preset-owned version of this template. The original plugin Asset stays available.",
                new() { ["url"] = Tools.String(), ["instructions"] = Tools.String() }, "url", "instructions")),
            async (tool, args, token) =>
            {
                if (tool == "list_agent_templates")
                    return new JsonArray(Roles.Select(BaseUrl).Concat(plugins?.TemplateUrls(world.PresetId) ?? [])
                        .Concat(staged.GetObject("agentTemplateAssets").Select(entry => entry.Key)).Distinct()
                        .Select(url => (JsonNode?)JsonValue.Create(url)).ToArray());
                var selected = await Resolve(args.GetString("url"), world, staged, plugins, token);
                if (tool == "read_agent_template") return selected.Document();
                var references = staged.GetObject("agentTemplates");
                if (references.Parent is null) staged["agentTemplates"] = references;
                if (tool == "assign_agent_template")
                {
                    references[selected.Role] = selected.Url;
                    return selected.Document();
                }
                if (args["instructions"] is not JsonValue value || !value.TryGetValue<string>(out var prompt) || prompt.Length > 16000)
                    throw new ArgumentException("Provide up to 16,000 characters of preset instructions.");
                return Save(staged, selected, prompt).Document();
            }, Required: true) { UsesSessionState = true };
    }

    internal static PluginRuntime.AssetContent AsAsset(JsonObject document)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(document.ToJsonString());
        return new("application/json", bytes.Length, ct => PluginRuntime.ReadBytes(bytes, ct), Name: document.GetString("role") + ".json");
    }

    internal JsonObject Document() => new() { ["url"] = Url, ["role"] = Role, ["name"] = Name, ["instructions"] = Instructions };

    internal static async Task<AgentTemplate> Assigned(string role, Workspace world, JsonObject config, PluginRuntime? plugins, CancellationToken ct)
    {
        var url = config.GetObject("agentTemplates").GetString(role, BaseUrl(role));
        try
        {
            var selected = await Resolve(url, world, config, plugins, ct);
            return selected.Role == role ? selected : throw new InvalidDataException("The assigned template has a different agent role.");
        }
        catch (UnauthorizedAccessException)
        {
            // Preserve the assignment so enabling the plugin restores its template.
            return BuiltIn(role);
        }
    }

    internal static async Task<AgentTemplate> Resolve(string url, Workspace world, JsonObject config, PluginRuntime? plugins, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var role in Roles)
        {
            if (url == BaseUrl(role)) return BuiltIn(role);

        }
        var localPrefix = Preset + "agent-" + world.PresetId.Replace("-", "") + "-";
        if (url.StartsWith(localPrefix, StringComparison.Ordinal) && config.GetObject("agentTemplateAssets")[url] is JsonObject data)
            return Parse(url, data);
        if (plugins is null) throw new ArgumentException("Choose a declared agent template Asset URL.");
        return await plugins.ReadAgentTemplate(url, world.PresetId, ct);
    }
}

internal sealed partial class PluginRuntime
{
    private static readonly Lazy<Dictionary<string, AgentTemplate>> defaultAgentTemplates = new(() =>
    {
        var package = Base!.Value;
        return package.Manifest.GetArray("agentTemplates").Select(item =>
        {
            var url = JsonValues.GetText(item);
            var asset = package.Assets![PluginUrls.Route(url, "assets").Split('/')[1]];
            return AgentTemplate.Parse(url, JsonValues.ParseObject(Resource(package.Resources![asset.Path])));
        }).ToDictionary(template => template.Role, StringComparer.Ordinal);
    });

    internal static IReadOnlyDictionary<string, AgentTemplate> DefaultAgentTemplates => defaultAgentTemplates.Value;

    internal IEnumerable<string> TemplateUrls(string preset) => Volatile.Read(ref packages)
        .Where(package => Available(package, preset)).SelectMany(package => package.Manifest.GetArray("agentTemplates").Select(item => JsonValues.GetText(item)));

    internal async Task<AgentTemplate> ReadAgentTemplate(string url, string preset, CancellationToken ct)
    {
        var owner = Volatile.Read(ref packages).FirstOrDefault(package => Available(package, preset) &&
            package.Manifest.GetArray("agentTemplates").Any(item => JsonValues.GetText(item) == url))
            ?? throw new UnauthorizedAccessException("Choose an available declared template in this preset.");
        var asset = OpenAgentAsset(url, owner.PackageName, owner.Signer, new() { ["preset"] = preset });
        await using var stream = new AssetStream(asset, ct);
        using var reader = new StreamReader(stream);
        var buffer = new char[65537];
        var length = await reader.ReadBlockAsync(buffer, ct);
        if (length == buffer.Length) throw new InvalidDataException("The agent template is too large.");
        return AgentTemplate.Parse(url, JsonValues.ParseObject(new string(buffer, 0, length)));
    }
}
