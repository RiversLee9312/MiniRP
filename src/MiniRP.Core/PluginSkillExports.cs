using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Handlers and event sources are local implementation details. Only Skills
// create public endpoints. Both discovery and dispatch use these bindings.
internal static class PluginSkillExports
{
    internal static bool Public(JsonObject skill) => skill.ContainsKey("service");

    internal static JsonObject? Service(PluginPackage package, string id) =>
        package.Manifest.GetArray("skills").OfType<JsonObject>().SingleOrDefault(skill =>
            skill.GetString("service") == $"minirp://actions/{package.PackageName}/{id}");

    internal static string EventId(string field) => string.Concat(field.Select(c =>
        char.IsAsciiLetterUpper(c) ? "-" + char.ToLowerInvariant(c) : c.ToString()));

    internal static JsonObject? HookSpec(JsonObject manifest, string id) =>
        manifest.GetObject("actions").GetObject("services")
            .SelectMany(pair => pair.Value.GetObject("hooks"))
            .FirstOrDefault(pair => EventId(pair.Key) == id).Value as JsonObject;

    internal static JsonObject? Hook(PluginPackage package, PluginActions.Address address)
    {
        if (address.Package != package.PackageName || address.Kind == "hooks") return null;
        foreach (var (id, service) in package.Manifest.GetObject("actions").GetObject("services"))
            if (service.GetObject("hooks").Any(pair => EventId(pair.Key) == address.Id)) return Service(package, id);
        return null;
    }

    internal static JsonObject HookUrls(string package, JsonObject service) => new(
        service.GetObject("hooks").Select(pair => new KeyValuePair<string, JsonNode?>(
            pair.Key, JsonValue.Create($"minirp://hooks/{package}/{EventId(pair.Key)}"))));

    internal static void Validate(JsonObject manifest)
    {
        if (manifest.ContainsKey("skills") && (manifest["skills"] is not JsonArray skills || skills.Any(item => item is not JsonObject)))
            throw new InvalidDataException("Expected a list of Skill declarations.");
        var services = manifest.GetObject("actions").GetObject("services");
        var used = new HashSet<string>(StringComparer.Ordinal);
        var endpoints = new HashSet<string>(StringComparer.Ordinal);
        var owner = manifest.GetString("packageName");
        foreach (var skill in manifest.GetArray("skills").OfType<JsonObject>())
        {
            if (!Public(skill))
                throw new InvalidDataException("Migrate the Skill to a TypeScript service with access and documentation. Ask PresetAgent to upgrade legacy plugins.");
            if (skill.Any(field => field.Key is not ("name" or "title" or "description" or "important" or "service" or
                "documentation" or "access" or "display" or "cards" or "stateEntries" or "assetResults")) ||
                skill.ContainsKey("important") && (skill["important"] is not JsonValue note ||
                    !note.TryGetValue<string>(out var text) || text.Length > 512))
                throw new InvalidDataException("Keep API instructions in the documentation Library and access rules on the Skill.");
            if (skill["access"] is not JsonObject access) throw new InvalidDataException("Each exported Skill requires explicit access.");
            PluginRpc.ValidateAccess(access);
            var docs = skill.GetString("documentation");
            if (PluginUrls.Route(docs, "assets").Split('/') is not [var package, var asset] || owner != package ||
                !manifest.GetArray("assets").Any(item => item.GetString("id") == asset &&
                    item.GetString("accessibility") == "public" && item.GetString("type") == "file" &&
                    item.GetString("mimeType") == "application/vnd.sqlite3" && !item.GetBoolean("writable") &&
                    item.GetString("path").EndsWith(".library", StringComparison.Ordinal) &&
                    item.GetString("path") != PluginPackage.ManifestFile))
                throw new InvalidDataException("A Skill must reference its own public, read-only documentation Library.");
            var (host, id) = PluginRpc.Parse(skill.GetString("service"));
            if (host != owner || !services.ContainsKey(id) || !used.Add(id))
                throw new InvalidDataException("Each service must belong to exactly one local Skill.");
            var methods = services.GetObject(id).GetObject("methods");
            var members = methods.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var (endpoint, _) in services.GetObject(id).GetObject("hooks"))
            {
                if (!endpoints.Add(EventId(endpoint)))
                    throw new InvalidDataException("A Hook source can belong to only one Skill.");
                if (!members.Add(endpoint))
                    throw new InvalidDataException("The flow field conflicts with another service member.");
            }
            foreach (var key in new[] { "cards", "stateEntries", "assetResults" })
                if (skill.ContainsKey(key) && skill[key] is not JsonArray { Count: > 0 })
                    throw new InvalidDataException("Expected a nonempty list of identifiers.");
            foreach (var name in skill.GetArray("assetResults"))
            {
                var result = methods.GetObject(JsonValues.GetText(name)).GetObject("returns");
                if (result.GetString("type") != "string" &&
                    !(result.GetString("type") == "array" && result.GetObject("items").GetString("type") == "string"))
                    throw new InvalidDataException("An Asset result must return a URL or URL array.");
            }
            if (skill.ContainsKey("display") && skill["display"] is not JsonObject)
                throw new InvalidDataException("Expected display metadata by method name.");
            foreach (var (name, meta) in skill.GetObject("display"))
                if (!methods.ContainsKey(name) || meta is not JsonObject display ||
                    display.Any(entry => entry.Key is not ("title" or "presentation")) ||
                    display.ContainsKey("title") && display.GetString("title").Trim().Length is 0 or > 120)
                    throw new InvalidDataException("Invalid method display metadata.");
        }
        if (used.Count != services.Count)
            throw new InvalidDataException("Bind every Action service to a documented Skill before publishing.");
    }
}
