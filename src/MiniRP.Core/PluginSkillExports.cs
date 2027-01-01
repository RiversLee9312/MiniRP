using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Handlers and event sources are local implementation details. Only Skills
// create public endpoints. Both discovery and dispatch use these bindings.
internal static class PluginSkillExports
{
    internal static string Url(PluginPackage package, string name) => $"minirp://skills/{package.PackageName}/{name}";

    internal static bool Available(JsonNode? member, string environment) =>
        member is JsonObject declaration && (!declaration.ContainsKey("availableIn") ||
            declaration.GetArray("availableIn").Any(value => JsonValues.GetText(value) == environment));

    // Only the signed Skill and its verified contract supply identity and access.
    // Localization is limited to display text.
    internal readonly record struct Binding(JsonObject Skill, JsonObject Contract)
    {
        internal string Name => Skill.GetString("name");
        internal string Text(PluginPackage package, string field, string? locale, string fallback = "") =>
            package.Localization?.Text(Skill, field, locale) ?? Skill.GetString(field, fallback);
        internal string Documentation => Skill.GetString("documentation");
        internal string? GuideLibrary => Skill["guide"] is JsonObject guide ? AssetUrlValue.Read(guide["library"]) : null;
        internal string GuideTable => Skill.GetObject("guide").GetString("table");
        internal JsonObject DescribeAction(PluginPackage package, string name)
        {
            var method = Methods.GetObject(name).DeepClone().AsObject();
            method["name"] = name;
            method["description"] = package.MemberDescription(Documentation, "a:" + name, method);
            method["signature"] = CodeMode.ActionSignature(method);
            return method;
        }

        internal IEnumerable<JsonObject> DescribeHooks(PluginPackage package, string environment)
        {
            foreach (var (field, spec) in Contract.GetObject("hooks"))
            {
                if (!Available(spec, environment)) continue;
                var hook = spec!.DeepClone().AsObject();
                var member = "event:" + field;
                hook["name"] = member;
                hook["kind"] = "event";
                hook["url"] = HookUrl(package, field);
                hook["data"] = PluginRpc.HookData(hook).DeepClone();
                hook["description"] = package.MemberDescription(Documentation, "h:" + field, hook);
                yield return hook;
            }
        }

        internal JsonObject Methods => Contract.GetObject("methods");
        internal SkillReflection.Members Members(PluginPackage package, string environment)
        {
            var binding = this;
            return new(Methods.Where(pair => Available(pair.Value, environment))
                .Select(pair => binding.DescribeAction(package, pair.Key)), DescribeHooks(package, environment));
        }
        internal JsonObject Access => Skill.GetObject("access");
        internal bool ReturnsAsset(string name) => Skill.GetArray("assetResults").Any(value => JsonValues.GetText(value) == name);
    }

    internal static IEnumerable<Binding> Bindings(PluginPackage package)
    {
        var contracts = package.Manifest.GetObject("actions").GetObject("contracts");
        foreach (var skill in package.Manifest.GetArray("skills").OfType<JsonObject>())
        {
            if (contracts[skill.GetString("name")] is not JsonObject contract)
                throw new InvalidDataException("Missing local Skill contract.");
            yield return new(skill, contract);
        }
    }

    // Check the archive path, not just the public ID. A second Asset URL
    // pointing at the same file must never fall through to raw byte access.
    internal static Binding[] DocumentationBindings(PluginPackage package, string path, bool guides = false) =>
        Bindings(package).Where(binding =>
        {
            var url = guides ? binding.GuideLibrary : binding.Documentation;
            if (url is null) return false;
            var (owner, id) = PluginRuntime.ParseAssetUrl(url);
            return owner == package.PackageName && package.Assets?.GetValueOrDefault(id)?.Path == path;
        }).ToArray();

    internal static JsonObject? Find(PluginPackage package, string name) =>
        package.Manifest.GetArray("skills").OfType<JsonObject>().SingleOrDefault(skill => skill.GetString("name") == name);

    internal static string EventId(string field) => string.Concat(field.Select(c =>
        char.IsAsciiLetterUpper(c) ? "-" + char.ToLowerInvariant(c) : c.ToString()));

    internal static JsonObject? HookSpec(JsonObject manifest, string id) =>
        manifest.GetObject("actions").GetObject("contracts")
            .SelectMany(pair => pair.Value.GetObject("hooks"))
            .FirstOrDefault(pair => EventId(pair.Key) == id).Value as JsonObject;

    internal static JsonObject? Hook(PluginPackage package, PluginActions.Address address, string? environment = null)
    {
        if (address.Package != package.PackageName || address.Kind == "hooks") return null;
        foreach (var (name, contract) in package.Manifest.GetObject("actions").GetObject("contracts"))
            if (contract.GetObject("hooks").Any(pair => EventId(pair.Key) == address.Id &&
                (environment is null || Available(pair.Value, environment)))) return Find(package, name);
        return null;
    }

    private static string HookUrl(PluginPackage package, string field) => $"minirp://hooks/{package.PackageName}/{EventId(field)}";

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
        var contracts = manifest.GetObject("actions").GetObject("contracts");
        var documents = new HashSet<string>(StringComparer.Ordinal);
        var endpoints = new HashSet<string>(StringComparer.Ordinal);
        var owner = manifest.GetString("packageName");
        foreach (var skill in manifest.GetArray("skills").OfType<JsonObject>())
        {
            if (skill.Any(field => field.Key is not ("name" or "version" or "title" or "description" or "important" or
                "documentation" or "guide" or "access" or "display" or "cards" or "stateEntries" or "assetResults")) ||
                skill.ContainsKey("important") && (skill["important"] is not JsonValue note ||
                    !note.TryGetValue<string>(out var text) || text.Length > 512))
                throw new InvalidDataException("Keep API instructions in the documentation Library and access rules on the Skill.");
            if (skill["access"] is not JsonObject access) throw new InvalidDataException("Each exported Skill requires explicit access.");
            PluginRpc.ValidateAccess(access);
            var docs = skill.GetString("documentation");
            if (PluginUrls.Route(docs, "assets").Split('/') is not [var package, var asset] || owner != package ||
                manifest.GetArray("assets").FirstOrDefault(item => item.GetString("id") == asset &&
                    item.GetString("accessibility") == "public" && item.GetString("type") == "file" &&
                    item.GetString("mimeType") == "application/vnd.sqlite3" && !item.GetBoolean("writable") &&
                    item.GetString("path").EndsWith(".library", StringComparison.Ordinal) &&
                    item.GetString("path") != PluginPackage.ManifestFile) is not { } document)
                throw new InvalidDataException("A Skill must reference its own public, read-only documentation Library.");
            if (!documents.Add(document.GetString("path")) || contracts[skill.GetString("name")] is not JsonObject contract)
                throw new InvalidDataException("Each Skill needs its own Library and matching local contract.");
            var methods = contract.GetObject("methods");
            var members = methods.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var (endpoint, _) in contract.GetObject("hooks"))
            {
                if (!endpoints.Add(EventId(endpoint)))
                    throw new InvalidDataException("A Hook source can belong to only one Skill.");
                if (!members.Add(endpoint))
                    throw new InvalidDataException("The flow field conflicts with another Skill member.");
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
        if (documents.Count != contracts.Count)
            throw new InvalidDataException("Every contract must belong to a documented Skill.");
    }
}
