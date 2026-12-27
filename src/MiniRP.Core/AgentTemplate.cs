using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed record AgentTemplate
{
    internal string Url { get; private init; }
    internal string Role { get; }
    internal string Name { get; }
    internal string Instructions { get; private init; }

    private AgentTemplate(string url, string role, string name, string instructions) =>
        (Url, Role, Name, Instructions) = (url, role, name, instructions);

    internal const string Base = "minirp://assets/minirp.base/agent-";
    internal const string Preset = "minirp://assets/minirp.preset/";
    internal static readonly string[] Roles = AgentRoles.All;
    internal static string BaseUrl(string role) => Base + (role == "fetch" ? "browser" : role);
    // Retired personas keep their old trace labels and events, but presets must
    // no longer assign templates to them.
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

    internal const int MaxBytes = 2 * 1024 * 1024;

    internal static AgentTemplate Read(string url, Stream input, long length)
    {
        if (length is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid template Library size.");
        var bytes = new byte[length];
        input.ReadExactly(bytes);
        return Decode(url, bytes);
    }

    internal static AgentTemplate Decode(string url, byte[] bytes) =>
        Parse(url, LibraryDb.ReadDocument("template", bytes));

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
                !seen.Add(url) || !assets.TryGetValue(id, out var asset) || asset.Accessibility != "public" || asset.MimeType != "application/vnd.sqlite3" ||
                !asset.Path.EndsWith(".library", StringComparison.Ordinal))
                throw new InvalidDataException("A template must be a unique public template Library owned by the declaring plugin.");
        }
    }

    internal static string PresetUrl(JsonObject config, string role) => Preset + "agent-" + config.GetString("id").Replace("-", "") + "-" + role;

    // Retire old assignments on import/read without interpreting retired role
    // values as live roles. Existing files retain a migration backup.
    internal static bool RemoveRetiredTitle(JsonObject config)
    {
        var changed = config.Remove("title_agent");
        changed |= config.GetObject("agentTemplates").Remove("title");
        var assets = config.GetObject("agentTemplateAssets");
        foreach (var (key, value) in assets.ToArray())
            if (value.GetString("role") == "title") changed |= assets.Remove(key);
        return changed;
    }

    internal static bool RetireSearchRoles(JsonObject config)
    {
        var changed = false;
        if (config["agentTemplates"] is JsonObject references)
            foreach (var role in AgentRoles.Retired) changed |= references.Remove(role);
        if (config["agentTemplateAssets"] is JsonObject assets)
            foreach (var (key, value) in assets.ToArray())
                if (value is JsonObject entry && AgentRoles.Retired.Contains(entry.GetString("role")))
                    changed |= assets.Remove(key);
        foreach (var role in AgentRoles.Retired) changed |= config.Remove(role + "_agent");
        return changed;
    }

    // Both legacy agentic_search values previously allowed research. The new
    // preset-wide switch defaults on and records its value explicitly.
    internal static bool MigrateSearchSwitch(JsonObject config)
    {
        var changed = false;
        var explicitSwitch = config.ContainsKey("search_enabled");
        if (explicitSwitch)
        {
            if (config["search_enabled"] is not JsonValue current || !current.TryGetValue<bool>(out _))
                throw new InvalidDataException("Use a boolean for search_enabled.");
        }
        // Both legacy values allowed search. Remove the old field; presets
        // without an explicit new switch default on.
        if (config.Remove("agentic_search"))
        {
            if (!explicitSwitch) config["search_enabled"] = true;
            changed = true;
        }
        return changed;
    }

    internal static string LocalUrl(string presetId, string role, string sourceUrl) =>
        sourceUrl.StartsWith(Preset, StringComparison.Ordinal) ? sourceUrl :
        sourceUrl == BaseUrl(role) ? Preset + "agent-" + presetId.Replace("-", "") + "-" + role :
        Preset + "agent-" + presetId.Replace("-", "") + "-" + role + "-" + AgentSkill.ReferenceId(sourceUrl)[..16];

    internal static string LocalUrl(JsonObject config, AgentTemplate source) =>
        LocalUrl(config.GetString("id"), source.Role, source.Url);

    internal static AgentTemplate Save(JsonObject config, AgentTemplate source, string prompt)
    {
        var edited = source with { Url = LocalUrl(config, source), Instructions = prompt };
        var assets = config.GetObject("agentTemplateAssets");
        if (assets.Parent is null) config["agentTemplateAssets"] = assets;
        assets[edited.Url] = edited.Document();
        var roles = config.GetObject("agentTemplates");
        if (roles.Parent is null) config["agentTemplates"] = roles;
        roles[edited.Role] = AssetUrlValue.Write(edited.Url);
        return edited;
    }

    // Persist customizations in the preset document so branches, exports and imports carry their template Assets.
    internal static void Migrate(JsonObject config)
    {
        RemoveRetiredTitle(config);
        RetireSearchRoles(config);
        MigrateSearchSwitch(config);
        PresetLibrary.NormalizeUrls(config);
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
            entry["url"] = AssetUrlValue.Write(target);
            assets[target] = entry;
            foreach (var key in references.Where(item => PresetLibrary.AssetReference(references, item.Key) == old).Select(item => item.Key).ToArray())
                references[key] = AssetUrlValue.Write(target);
        }
        foreach (var role in Roles)
        {
            if (!references.ContainsKey(role)) references[role] = AssetUrlValue.Write(BaseUrl(role));
            if (config[role + "_agent"] is not JsonObject legacy || !legacy.Remove("system_prompt", out var value)) continue;
            var prompt = JsonValues.GetText(value);
            if (prompt.Length == 0) { references[role] = AssetUrlValue.Write(BaseUrl(role)); continue; }
            var url = PresetUrl(config, role);
            assets[url] = (BuiltIn(role) with { Url = url, Instructions = prompt }).Document();
            references[role] = AssetUrlValue.Write(url);
        }
        if (references.Parent is null) config["agentTemplates"] = references;
        if (assets.Count > 0 && assets.Parent is null) config["agentTemplateAssets"] = assets;
    }

    internal static PluginRuntime.AssetContent AsAsset(JsonObject document)
    {
        var bytes = LibraryDb.Document("template", document);
        return new("application/vnd.sqlite3", bytes.Length, ct => PluginRuntime.ReadBytes(bytes, ct), Name: document.GetString("role") + ".library");
    }

    internal JsonObject Document() => new() { ["url"] = AssetUrlValue.Write(Url), ["role"] = Role, ["name"] = Name, ["instructions"] = Instructions };

    internal static async Task<AgentTemplate> Assigned(string role, Workspace world, JsonObject config, PluginRuntime? plugins, CancellationToken ct)
    {
        var url = PresetLibrary.AssetReference(config.GetObject("agentTemplates"), role, BaseUrl(role));
        try
        {
            var selected = await Resolve(url, world, config, plugins, ct);
            return selected.Role == role ? selected : throw new InvalidDataException("The assigned template has a different agent role.");
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidDataException ||
            error is ArgumentException && plugins is null)
        {
            // A broken or unavailable assignment must not disable the editor used to repair it.
            // Explicit assignment and editing still validate through Resolve and Parse.
            return BuiltIn(role);
        }
    }

    internal static JsonObject? ReadLocalDocument(Workspace world, JsonObject config, string url)
    {
        if (PresetTemplateStore.TryReadRunnableForUrl(world.Root, world.PresetId, config, url, out var document))
            return document;
        return config.GetObject("agentTemplateAssets")[url] is JsonObject legacy ? legacy : null;
    }

    internal static string Prompt(Workspace world, JsonObject config, string role)
    {
        var url = PresetLibrary.AssetReference(config.GetObject("agentTemplates"), role);
        var fallback = config.GetObject(role + "_agent").GetString("system_prompt");
        if (url.Length == 0 || !PresetTemplateStore.IsLocalUrl(url)) return fallback;
        try
        {
            if (PresetTemplateStore.TryReadRunnableForUrl(world.Root, world.PresetId, config, url, out var document))
                return document.GetString("instructions", fallback);
        }
        catch (Exception error) when (PresetLibrary.IsUnreadable(error))
        {
            // A damaged template is isolated; the last host fallback remains readable.
        }
        return config.GetObject("agentTemplateAssets")[url] is JsonObject legacy
            ? legacy.GetString("instructions", fallback) : fallback;
    }

    internal static async Task<AgentTemplate> Resolve(string url, Workspace world, JsonObject config, PluginRuntime? plugins, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var role in Roles)
        {
            if (url == BaseUrl(role)) return BuiltIn(role);

        }
        if (url == BaseUrl("plugin"))
            throw new UnauthorizedAccessException("Legacy PluginAgent templates are read-only history.");
        if (PresetTemplateStore.IsLocalUrl(url) ||
            url.StartsWith(Preset + "agent-" + world.PresetId.Replace("-", "") + "-", StringComparison.Ordinal))
        {
            var document = ReadLocalDocument(world, config, url)
                ?? throw new UnauthorizedAccessException("The local template is unavailable.");
            return Parse(url, document);
        }
        if (plugins is null) throw new ArgumentException("Choose a declared agent template Asset URL.");
        return await plugins.ReadAgentTemplate(url, world.PresetId, ct);
    }
}

internal sealed partial class PluginRuntime
{
    private static readonly Lazy<Dictionary<string, AgentTemplate>> defaultAgentTemplates = new(() =>
    {
        var package = Base!.Value;
        var templates = package.Manifest.GetArray("agentTemplates").Select(item =>
        {
            var url = JsonValues.GetText(item);
            var asset = package.Assets![PluginUrls.Route(url, "assets").Split('/')[1]];
            using var source = typeof(PluginRuntime).Assembly.GetManifestResourceStream(package.Resources![asset.Path])!;
            var template = AgentTemplate.Read(url, source, source.Length);
            if (template.Url != AgentTemplate.BaseUrl(template.Role)) throw new InvalidDataException("Mismatched built-in template role.");
            return template;
        }).ToDictionary(template => template.Role, StringComparer.Ordinal);
        if (!templates.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(AgentTemplate.Roles))
            throw new InvalidDataException("Every runtime role must have a declared template Library.");
        return templates;
    });

    internal static IReadOnlyDictionary<string, AgentTemplate> DefaultAgentTemplates => defaultAgentTemplates.Value;

    internal IEnumerable<string> TemplateUrls(string preset) => catalog.Current
        .Where(package => Available(package, preset)).SelectMany(package => package.Manifest.GetArray("agentTemplates").Select(item => JsonValues.GetText(item)));

    internal async Task<AgentTemplate> ReadAgentTemplate(string url, string preset, CancellationToken ct)
    {
        var owner = catalog.Current.FirstOrDefault(package => Available(package, preset) &&
            package.Manifest.GetArray("agentTemplates").Any(item => JsonValues.GetText(item) == url))
            ?? throw new UnauthorizedAccessException("Choose an available declared template in this preset.");
        var asset = OpenAgentAsset(url, owner.PackageName, owner.Signer, new() { ["preset"] = preset });
        return AgentTemplate.Decode(url, await LibraryDb.ReadBytes(asset, AgentTemplate.MaxBytes, ct));
    }
}
