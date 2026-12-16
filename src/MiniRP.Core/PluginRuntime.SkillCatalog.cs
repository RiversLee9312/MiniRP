using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal const string HostSkillAsset = "minirp://assets/minirp.api/";
    private const string HostSkillUrl = "minirp://skills/minirp.api/";
    private static readonly Lazy<JsonObject> HostSkills = new(() =>
        BindHostContracts(JsonValues.ParseObject(Resource("MiniRP.HostSkills.json"))));

    // The SDK supplies the transport and permission requirements. For methods
    // shared with Code Mode the same native codec drives dispatch and reference docs.
    internal static JsonObject BindHostContracts(JsonObject catalog)
    {
        var bySymbol = catalog.Select(pair => pair.Value!.AsObject())
            .ToDictionary(skill => skill.GetString("name"), StringComparer.Ordinal);
        foreach (var native in NativeSkillDirectory.Entries)
        {
            if (!bySymbol.TryGetValue(native.Id, out var host))
            {
                if (native.Visibility == "private") continue;
                throw new InvalidDataException($"Missing SDK binding for {native.Id}.");
            }
            var methods = host.GetObject("methods");
            if (native.Visibility != host.GetString("visibility") || methods.Count != native.Actions.Length)
                throw new InvalidDataException($"Mismatched host Skill contract for {native.Id}.");
            foreach (var definition in native.Describe())
            {
                var function = definition.GetObject("function");
                var name = function.GetString("name");
                if (methods[name] is not JsonObject method)
                    throw new InvalidDataException($"Missing SDK binding for {native.Id}.{name}.");
                method["parameters"] = function["parameters"]!.DeepClone();
                method["returns"] = function["returns"]!.DeepClone();
            }
        }
        return catalog;
    }

    private static readonly Lazy<HashSet<string>> Lifecycle = new(() =>
        HostSkills.Value.GetObject("hooks").GetArray("events")
            .SelectMany(item => new[] { item.GetString("event"), item.GetString("url") }).ToHashSet(StringComparer.Ordinal));

    internal static bool ExportsLifecycle(string key) => Lifecycle.Value.Contains(key);

    private static bool CanUseHostSkill(PluginPackage package, string name)
    {
        if (HostSkills.Value[name] is not JsonObject declaration || !(package.Signed || package.BuiltIn)) return false;
        var visibility = declaration.GetString("visibility");
        if (visibility != "public" && !new PrincipalAccess("host", PrincipalGroup.Host)
            .Allows(visibility, PrincipalAccess.Plugin(package))) return false;
        var required = declaration.GetArray("permissions");
        if (declaration["requiredPermissions"] is JsonArray all && !all.All(key => package.Has(JsonValues.GetText(key)))) return false;
        return required.Count == 0 || required.Any(key => package.Has(JsonValues.GetText(key)));
    }

    private static bool CanUseMethod(PluginPackage caller, string skill, string method) =>
        HostSkills.Value.GetObject(skill).GetObject("methods")[method] is JsonObject declaration &&
        (declaration.GetString("permission") is not { Length: > 0 } permission || caller.Has(permission));

    private static IEnumerable<KeyValuePair<string, JsonNode?>> HostCatalog(PluginPackage caller, string? source) =>
        HostSkills.Value.Where(pair => CanUseHostSkill(caller, pair.Key) && MatchesSource(pair.Value!, source));

    private static bool MatchesSource(JsonNode declaration, string? source) =>
        declaration.GetString("agentSkill") is not { Length: > 0 } expected || source == expected;

    // Both bridges resolve wire operations against the generated SDK declaration.
    // This lookup alone never grants resource access or selects an Agent role.
    internal static (string Skill, string Method) ResolveHostOperation(string operation) =>
        HostOperations.TryGetValue(operation, out var binding) ? binding :
            throw new UnauthorizedAccessException("Unknown host Skill operation.");

    internal static void RequireHostSkill(PluginPackage caller, string operation, string? source = null)
    {
        var (skill, method) = ResolveHostOperation(operation);
        if (!CanUseHostSkill(caller, skill) || !MatchesSource(HostSkills.Value[skill]!, source) ||
            !CanUseMethod(caller, skill, method))
            throw new UnauthorizedAccessException("This host Skill method is unavailable.");
    }

    internal static JsonObject HostSkillBindings(PluginPackage caller, string? source = null)
    {
        var bindings = new JsonObject();
        foreach (var (name, skill) in HostCatalog(caller, source))
        {
            bindings[name] = new JsonObject { ["name"] = skill.GetString("name"), ["methods"] = new JsonArray(skill.GetObject("methods")
                .Where(method => CanUseMethod(caller, name, method.Key)).Select(pair => (JsonNode?)JsonValue.Create(pair.Key)).ToArray()) };
        }
        return bindings;
    }

    private IEnumerable<(PluginPackage Package, PluginSkillExports.Binding Binding, bool Read)> ServiceCatalog(
        PluginPackage caller, string preset)
    {
        if (preview || !caller.Signed) yield break;
        foreach (var target in catalog.Current)
        {
            if (!Available(target, preset)) continue;
            foreach (var binding in PluginSkillExports.Bindings(target))
            {
                var read = PluginRpc.AllowsPlugin(binding.Access, caller, target);
                if (read || target == caller) yield return (target, binding, read);
            }
        }
    }

    private JsonObject ServiceBindings(PluginPackage caller, string preset)
    {
        var result = new JsonObject();
        foreach (var (target, binding, read) in ServiceCatalog(caller, preset))
            result[binding.ServiceUrl] = new JsonObject
            {
                ["read"] = read, ["emit"] = target == caller,
                ["methods"] = new JsonArray(binding.Methods.Select(m => (JsonNode?)JsonValue.Create(m.Key)).ToArray()),
                ["hooks"] = PluginSkillExports.HookUrls(target.PackageName, binding.Contract)
            };
        return result;
    }

    private JsonArray DiscoverSkills(PluginPackage caller, JsonObject environment, string? source)
    {
        var available = new JsonArray();
        foreach (var (name, host) in HostCatalog(caller, source))
        {
            var summary = new JsonObject { ["name"] = host.GetString("name"), ["url"] = HostSkillUrl + name,
                ["description"] = host.GetString("description"), ["documentation"] = HostSkillAsset + name };
            available.AddNode(summary);
        }
        var locale = environment.GetString("locale");
        foreach (var (target, binding, read) in ServiceCatalog(caller, environment.GetString("preset")))
        {
            if (!read) continue;
            var summary = new JsonObject
            {
                ["name"] = PluginSkillExports.Symbol(binding.Name),
                ["url"] = PluginSkillExports.Url(target, binding.Name),
                ["service"] = binding.ServiceUrl,
                ["documentation"] = binding.Skill.GetString("documentation")
            };
            foreach (var field in new[] { "title", "description", "important" })
                if (binding.Skill.ContainsKey(field))
                    summary[field] = binding.Text(target, field, locale);
            available.AddNode(summary);
        }
        return available;
    }

    private static void RequireHostReference(PluginPackage caller, string url, string? source)
    {
        var name = url[HostSkillAsset.Length..];
        if (!CanUseHostSkill(caller, name) || !MatchesSource(HostSkills.Value[name]!, source))
            throw new UnauthorizedAccessException("Skill unavailable.");
    }

    internal static AssetContent HostSkillReference(PluginPackage caller, string url, string? source = null)
    {
        RequireHostReference(caller, url, source);
        return HostSkillReference(url, PrincipalGroup.Plugin(caller), caller);
    }

    internal static AssetContent HostSkillReference(string url, PrincipalGroup? group = null) =>
        HostSkillReference(url, group, null);

    private static AssetContent HostSkillReference(string url, PrincipalGroup? group, PluginPackage? caller)
    {
        var name = url[HostSkillAsset.Length..];
        if (HostSkills.Value[name] is not JsonObject host) throw new FileNotFoundException("Unknown host Skill.");
        if (host.GetString("visibility") != "public" && group != PrincipalGroup.Host)
            throw new UnauthorizedAccessException("Skill unavailable.");
        var guide = LibraryDb.Document("documentation", new() { ["name"] = host.GetString("name"),
            ["description"] = host.GetString("description"), ["permissions"] = host.GetArray("permissions").DeepClone(),
            ["types"] = host.GetObject("types").DeepClone() });
        var bytes = LibraryDb.WithReference(guide, host.GetObject("methods")
            .Where(pair => caller is null || CanUseMethod(caller, name, pair.Key))
            .Select(pair => pair.Value!.AsObject())
            .Concat(host.GetArray("events").OfType<JsonObject>()));
        return new("application/vnd.sqlite3", bytes.Length, token => ReadBytes(bytes, token), Name: name + ".library");
    }
}
