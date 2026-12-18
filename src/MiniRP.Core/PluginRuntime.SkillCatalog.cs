using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal const string HostSkillAsset = "minirp://assets/minirp.api/";
    internal const string HostSkillUrl = "minirp://skills/minirp.api/";
    private static string HostServiceUrl(string symbol) =>
        "minirp://actions/minirp.app/" + PluginSkillExports.EventId(System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(symbol));
    private static readonly Lazy<JsonObject> HostSkills = new(() =>
        BindHostContracts(JsonValues.ParseObject(Resource("MiniRP.HostSkills.json"))));

    // The SDK supplies the transport and permission requirements. For methods
    // shared with Code Mode the same native codec drives dispatch and reference docs.
    internal static JsonObject BindHostContracts(JsonObject catalog)
    {
        var bySymbol = catalog.Select(pair => pair.Value!.AsObject())
            .ToDictionary(skill => skill.GetString("name"), StringComparer.Ordinal);
        if (bySymbol.Any(skill => !SkillNaming.Skill(skill.Key) ||
            skill.Value.GetObject("methods").Any(method => !SkillNaming.Member(method.Key))))
            throw new InvalidDataException("Invalid host Skill or Action name.");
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
                if ((method.GetString("kind") == "stream") != (function.GetString("kind") == "stream"))
                    throw new InvalidDataException($"Mismatched return shape for {native.Id}.{name}.");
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

    internal static IEnumerable<JsonObject> SkillReflectionMethods =>
        HostSkills.Value.GetObject("skills").GetObject("methods").Select(item => item.Value!.AsObject())
            .Append(new JsonObject
            {
                ["name"] = "listActive",
                ["description"] = "List Skills active in this execution.",
                ["signature"] = "listActive(): Promise<CodeModeSkillSummary[]>"
            });

    internal static IEnumerable<JsonObject> LibraryReflectionMethods(bool embedding) =>
        HostSkills.Value.GetObject(AgentLibrary.Name).GetObject("methods")
            .Where(item => item.Key is "read" or "transform" or "watch" || embedding && item.Key == "embed")
            .Select(item => item.Value!.AsObject());

    internal static JsonObject AssetWatchReflection => HostSkills.Value.GetObject("assets").GetObject("methods").GetObject("watch");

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

    private static bool AvailableHostMethod(string skill, string method, AgentWorkspace? workspace) =>
        skill != "workspace" || method == "shell" || (method == "watchShell" ? workspace?.CanWatchShell == true :
            workspace?.ShellControls.Any(action => action.Name == method) == true);

    private static IEnumerable<JsonObject> VisibleHostHooks(JsonNode? skill, PluginPackage? caller) =>
        skill.GetArray("events").OfType<JsonObject>().Where(hook => caller is null ||
            hook.GetString("permission") is not { Length: > 0 } permission || caller.Has(permission));

    private static void RequireHostHook(PluginPackage caller, string skill, string url, AgentWorkspace? workspace = null)
    {
        if (!AvailableHostSkill(skill, workspace) || !CanUseHostSkill(caller, skill) ||
            !VisibleHostHooks(HostSkills.Value[skill], caller)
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
            var binding = new JsonObject { ["name"] = symbol, ["service"] = HostServiceUrl(symbol), ["methods"] = new JsonArray(skill.GetObject("methods")
                .Where(method => AvailableHostMethod(name, method.Key, workspace) && CanUseMethod(caller, name, method.Key))
                .Select(pair => (JsonNode?)JsonValue.Create(pair.Key)).ToArray()) };
            if (skill.GetArray("events").Count > 0)
            {
                binding["hooks"] = new JsonObject(VisibleHostHooks(skill, caller).Select(hook =>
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
                ["streams"] = new JsonArray(binding.Methods.Where(m => m.Value.GetString("kind") == "stream")
                    .Select(m => (JsonNode?)JsonValue.Create(m.Key)).ToArray()),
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
            var symbol = host.GetString("name");
            var summary = new JsonObject { ["name"] = symbol, ["url"] = SkillUrl.Write(NativeSkillUrl(symbol)),
                ["description"] = host.GetString("description"), ["documentation"] = SkillUrlValue.Write(HostSkillAsset + name, "asset"),
                ["service"] = SkillUrlValue.Write(HostServiceUrl(symbol), "action") };
            yield return new(summary, () =>
            {
                var info = SkillReflection.Inspect(summary, host.GetObject("methods")
                        .Where(pair => AvailableHostMethod(name, pair.Key, workspace) && CanUseMethod(caller, name, pair.Key))
                        .Select(pair => pair.Value!.AsObject()),
                    VisibleHostHooks(host, caller));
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
                ["name"] = binding.Name,
                ["url"] = SkillUrl.Write(PluginSkillExports.Url(target, binding.Name)),
                ["service"] = SkillUrlValue.Write(binding.ServiceUrl, "action"),
                ["documentation"] = SkillUrlValue.Write(binding.Documentation, "asset")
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
        var isName = SkillNaming.Skill(url);
        if (!isName && !url.StartsWith("minirp://skills/", StringComparison.Ordinal))
            throw new ArgumentException("Choose a Skill name or URL from list().");
        var views = SkillViews(invocation).Where(item =>
            (isName ? item.Summary.GetString("name") : item.Summary.GetObject("url").GetString("href")) == url).Take(2).ToArray();
        if (views.Length > 1) throw new ArgumentException("Several Skills have this name. Use a Skill URL from api.Skills.list().");
        return views.FirstOrDefault()?.Inspect() ?? throw new UnauthorizedAccessException("Skill unavailable.");
    }

    internal static string NativeSkillUrl(string id) => HostSkillUrl + id;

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
            .Where(pair => caller is null || AvailableHostMethod(name, pair.Key, workspace) && CanUseMethod(caller, name, pair.Key))
            .Select(pair => pair.Value!.AsObject())
            .Concat(VisibleHostHooks(host, caller)));
        return new("application/vnd.sqlite3", bytes.Length, token => ReadBytes(bytes, token), Name: name + ".library");
    }
}
