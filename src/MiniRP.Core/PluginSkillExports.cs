using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Handlers and event sources are local implementation details. Only Skills
// create public endpoints. Both discovery and dispatch use these bindings.
internal static class PluginSkillExports
{
    internal static string Url(PluginPackage package, string name) => $"minirp://skills/{package.PackageName}/{name}";

    internal static bool Public(JsonObject skill) => skill.ContainsKey("service");

    // Resolve identities and access from the signed manifest. Only visible text comes
    // from a localized projection, and service names need not match Skill names.
    internal readonly record struct Binding(JsonObject Skill, string Service, JsonObject Contract)
    {
        internal string Name => Skill.GetString("name");
        internal string ServiceUrl => Skill.GetString("service");
        internal string Text(PluginPackage package, string field, string? locale, string fallback = "") =>
            package.Localization?.Text(Skill, field, locale) ?? Skill.GetString(field, fallback);
        internal string Documentation => Skill.GetString("documentation");
        internal JsonObject DescribeAction(PluginPackage package, string name)
        {
            var method = Methods.GetObject(name).DeepClone().AsObject();
            method["name"] = name;
            method["description"] = package.MemberDescription(Documentation, "a:" + name, method);
            method["signature"] = CodeMode.ActionSignature(method);
            return method;
        }

        internal IEnumerable<JsonObject> DescribeHooks(PluginPackage package)
        {
            var urls = HookUrls(package.PackageName, Contract);
            foreach (var (field, spec) in Contract.GetObject("hooks"))
            {
                var hook = spec!.DeepClone().AsObject();
                var member = "event:" + field;
                hook["name"] = member;
                hook["kind"] = "event";
                hook["url"] = urls[field]!.DeepClone();
                hook["data"] = PluginRpc.HookData(hook).DeepClone();
                hook["description"] = package.MemberDescription(Documentation, "h:" + field, hook);
                yield return hook;
            }
        }

        internal JsonObject Methods => Contract.GetObject("methods");
        internal SkillReflection.Members Members(PluginPackage package)
        {
            var binding = this;
            return new(Methods.Select(pair => binding.DescribeAction(package, pair.Key)), DescribeHooks(package));
        }
        internal JsonObject Access => Skill.GetObject("access");
        internal bool ReturnsAsset(string name) => Skill.GetArray("assetResults").Any(value => JsonValues.GetText(value) == name);
    }

    internal static IEnumerable<Binding> Bindings(PluginPackage package)
    {
        var services = package.Manifest.GetObject("actions").GetObject("services");
        foreach (var skill in package.Manifest.GetArray("skills").OfType<JsonObject>())
        {
            if (!Public(skill)) continue;
            var (owner, id) = PluginRpc.Parse(skill.GetString("service"));
            if (owner != package.PackageName || services[id] is not JsonObject service)
                throw new InvalidDataException("Skill must bind a local Action service.");
            yield return new(skill, id, service);
        }
    }

    internal static Binding[] DocumentationBindings(PluginPackage package, string path) =>
        Bindings(package).Where(binding =>
        {
            var (_, id) = PluginRuntime.ParseAssetUrl(binding.Documentation);
            return package.Assets?.GetValueOrDefault(id)?.Path == path;
        }).ToArray();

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

    internal static void ValidateDeclarations(JsonObject manifest)
    {
        if (manifest.ContainsKey("skills") && (manifest["skills"] is not JsonArray skills || skills.Any(item => item is not JsonObject)))
            throw new InvalidDataException("Expected a list of Skill declarations.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var skill in manifest.GetArray("skills"))
        {
            var name = skill.GetString("name");
            if (!SkillNaming.Skill(name)) throw new InvalidDataException("An exported Skill requires a PascalCase name.");
            if (!names.Add(name)) throw new InvalidDataException("Duplicate Skill name.");
            if (skill!.AsObject().ContainsKey("title") && skill.GetString("title").Trim().Length is 0 or > 120)
                throw new InvalidDataException("Skill titles must be 1 to 120 characters.");
            if (skill.GetString("description").Trim().Length is 0 or > 1024)
                throw new InvalidDataException("Skill needs a description.");
        }
        if (manifest.GetObject("actions").ContainsKey("events"))
            throw new InvalidDataException("Declare event sources as Hook fields on a standard Skill.");
    }

    internal static void Validate(JsonObject manifest)
    {
        ValidateDeclarations(manifest);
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
                var value = result.GetString("type") == "array" ? result.GetObject("items") : result;
                if (value.GetString("format") != "typed-url" || value.GetString("kind") != "asset")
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
