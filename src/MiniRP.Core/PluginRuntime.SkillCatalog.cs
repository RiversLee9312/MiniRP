using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal const string HostSkillAsset = "minirp://assets/minirp.api/";
    internal const string HostSkillUrl = "minirp://skills/minirp.api/";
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
                if (native.Contract.Visibility == "private") continue;
                throw new InvalidDataException($"Missing SDK binding for {native.Id}.");
            }
            var methods = host.GetObject("methods");
            if (native.Contract.Visibility != host.GetString("visibility") ||
                native.Actions.Length != 0 && methods.Count != native.Actions.Length)
                throw new InvalidDataException($"Mismatched host Skill contract for {native.Id}.");
            var hooks = native.DescribeHooks();
            if (hooks.Length > 0) host["events"] = new JsonArray(hooks);
            foreach (var definition in native.Describe())
            {
                var function = definition.GetObject("function");
                var name = function.GetString("name");
                if (methods[name] is not JsonObject method)
                    throw new InvalidDataException($"Missing SDK binding for {native.Id}.{name}.");
                method["description"] = function.GetString("description");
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

    private static readonly Dictionary<string, NativeSkillContract> NativeContracts =
        NativeSkillDirectory.Entries.ToDictionary(item => item.Id, item => item.Contract, StringComparer.Ordinal);

    private static bool CanUseHostSkill(PluginPackage package, string name)
    {
        if (HostSkills.Value[name] is not JsonObject declaration || !(package.Signed || package.BuiltIn)) return false;
        if (NativeContracts.TryGetValue(declaration.GetString("name"), out var contract))
        {
            if (!contract.AllowsHostPlugin(package)) return false;
        }
        else if (!new PrincipalAccess("host", PrincipalGroup.Host)
            .Allows(declaration.GetString("visibility"), PrincipalAccess.Plugin(package))) return false;
        var required = declaration.GetArray("permissions");
        if (declaration["requiredPermissions"] is JsonArray all && !all.All(key => package.Has(JsonValues.GetText(key)))) return false;
        return required.Count == 0 || required.Any(key => package.Has(JsonValues.GetText(key)));
    }

    private static bool CanUseMethod(PluginPackage caller, string skill, string method) =>
        HostSkills.Value.GetObject(skill).GetObject("methods")[method] is JsonObject declaration &&
        (declaration.GetString("permission") is not { Length: > 0 } permission || caller.Has(permission));

    private AgentWorkspace? ActiveWorkspace(Invocation invocation) =>
        !preview && invocation.Package.Signed ? invocation.Workspace : null;

    private static bool AvailableHostSkill(string name, AgentWorkspace? workspace) => name != "workspace" || workspace is not null;

    private static IEnumerable<JsonObject> VisibleHostHooks(string name, JsonNode? skill, PluginPackage? caller,
        AgentWorkspace? workspace) => caller is not null && name == "workspace" && workspace?.HasShellJobs != true
        ? [] : skill.GetArray("events").OfType<JsonObject>().Where(hook => caller is null ||
            hook.GetString("permission") is not { Length: > 0 } permission || caller.Has(permission));

    private static void RequireHostHook(PluginPackage caller, string skill, string url, AgentWorkspace? workspace = null)
    {
        if (!AvailableHostSkill(skill, workspace) || !CanUseHostSkill(caller, skill) ||
            !VisibleHostHooks(skill, HostSkills.Value[skill], caller, workspace)
            .Any(hook => hook.GetString("url") == url))
            throw new UnauthorizedAccessException("This host Hook is unavailable.");
    }

    private static IEnumerable<KeyValuePair<string, JsonNode?>> HostCatalog(PluginPackage caller, string? source, AgentWorkspace? workspace) =>
        HostSkills.Value.Where(pair => AvailableHostSkill(pair.Key, workspace) &&
            CanUseHostSkill(caller, pair.Key) && MatchesSource(pair.Value!, source));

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

    internal static JsonObject HostSkillBindings(PluginPackage caller, string? source = null, AgentWorkspace? workspace = null)
    {
        var bindings = new JsonObject();
        foreach (var (name, skill) in HostCatalog(caller, source, workspace))
        {
            var symbol = skill.GetString("name");
            var binding = new JsonObject { ["name"] = symbol, ["methods"] = new JsonArray(skill.GetObject("methods")
                .Where(method => CanUseMethod(caller, name, method.Key)).Select(pair => (JsonNode?)JsonValue.Create(pair.Key)).ToArray()) };
            if (NativeContracts.TryGetValue(symbol, out var contract) && skill.GetArray("events").Count > 0)
            {
                binding["service"] = contract.Service;
                binding["hooks"] = new JsonObject(VisibleHostHooks(name, skill, caller, workspace).Select(hook =>
                    new KeyValuePair<string, JsonNode?>(hook.GetString("name")["event:".Length..], hook["url"]?.DeepClone())));
            }
            bindings[name] = binding;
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

    private sealed record SkillView(JsonObject Summary, Func<JsonObject> Inspect);

    private IEnumerable<SkillView> SkillViews(Invocation invocation)
    {
        var caller = invocation.Package;
        var environment = invocation.Environment;
        var workspace = ActiveWorkspace(invocation);
        foreach (var (name, host) in HostCatalog(caller, invocation.SkillSource, workspace))
        {
            var summary = new JsonObject { ["name"] = host.GetString("name"), ["url"] = HostSkillUrl + name,
                ["description"] = host.GetString("description"), ["documentation"] = HostSkillAsset + name };
            if (NativeContracts.TryGetValue(host.GetString("name"), out var native) && host.GetArray("events").Count > 0)
                summary["service"] = native.Service;
            yield return new(summary, () =>
            {
                var info = SkillReflection.Inspect(summary, host.GetObject("methods")
                        .Where(pair => CanUseMethod(caller, name, pair.Key)).Select(pair => pair.Value!.AsObject()),
                    VisibleHostHooks(name, host, caller, workspace));
                info["types"] = host!["types"]?.DeepClone();
                return info;
            });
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
            yield return new(summary, () =>
            {
                RequireScope(target, environment.GetString("preset"));
                if (!PluginRpc.AllowsPlugin(binding.Access, caller, target))
                    throw new UnauthorizedAccessException("Skill unavailable.");
                var info = SkillReflection.Inspect(summary, binding.Methods.Select(pair => binding.DescribeAction(target, pair.Key)),
                    binding.DescribeHooks(target));
                if (binding.Skill["cards"] is JsonArray cards) info["cards"] = cards.DeepClone();
                return info;
            });
        }
    }

    private JsonArray DiscoverSkills(Invocation invocation) =>
        new(SkillViews(invocation).Select(view => (JsonNode)view.Summary).ToArray());

    private JsonObject InspectSkill(Invocation invocation, string url)
    {
        if (!url.StartsWith("minirp://skills/", StringComparison.Ordinal))
            throw new ArgumentException("Choose a Skill URL from list().");
        var view = SkillViews(invocation).FirstOrDefault(item => item.Summary.GetString("url") == url);
        return view?.Inspect() ?? throw new UnauthorizedAccessException("Skill unavailable.");
    }

    internal static string NativeSkillUrl(string id)
    {
        foreach (var (name, skill) in HostSkills.Value)
            if (skill.GetString("name") == id) return HostSkillUrl + name;
        return HostSkillUrl + id;
    }

    private static void RequireHostReference(PluginPackage caller, string url, string? source, AgentWorkspace? workspace)
    {
        var name = url[HostSkillAsset.Length..];
        if (!AvailableHostSkill(name, workspace) || !CanUseHostSkill(caller, name) || !MatchesSource(HostSkills.Value[name]!, source))
            throw new UnauthorizedAccessException("Skill unavailable.");
    }

    internal static AssetContent HostSkillReference(PluginPackage caller, string url, string? source = null, AgentWorkspace? workspace = null)
    {
        RequireHostReference(caller, url, source, workspace);
        return HostSkillReference(url, PrincipalGroup.Plugin(caller), caller, workspace);
    }

    internal static AssetContent HostSkillReference(string url, PrincipalGroup? group = null) =>
        HostSkillReference(url, group, null, null);

    private static AssetContent HostSkillReference(string url, PrincipalGroup? group, PluginPackage? caller, AgentWorkspace? workspace)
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
            .Concat(VisibleHostHooks(name, host, caller, workspace)));
        return new("application/vnd.sqlite3", bytes.Length, token => ReadBytes(bytes, token), Name: name + ".library");
    }
}
