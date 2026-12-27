using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal const string HostSkillAsset = "minirp://assets/minirp.api/";
    internal const string HostSkillUrl = "minirp://skills/minirp.api/";
    internal static string HostServiceUrl(string symbol) =>
        "minirp://actions/minirp.app/" + PluginSkillExports.EventId(System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(symbol));
    private static readonly Lazy<JsonObject> HostSkills = new(() =>
        BindHostContracts(JsonValues.ParseObject(Resource("MiniRP.HostSkills.json"))));
    private static readonly Lazy<JsonObject> AgentClientSkills = new(() =>
        JsonValues.ParseObject(Resource("MiniRP.AgentClientSkills.json")));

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
                native.Actions.Length != 0 && methods.Count != native.Actions.Length || !host.GetBoolean("nativeContract"))
                throw new InvalidDataException($"Mismatched host Skill contract for {native.Id}.");
            var hooks = native.DescribeHooks();
            if (hooks.Length > 0) host["events"] = new JsonArray(hooks);
            foreach (var definition in native.Describe())
            {
                var function = definition.GetObject("function");
                var name = function.GetString("name");
                if (methods[name] is not JsonObject method)
                    throw new InvalidDataException($"Missing SDK binding for {native.Id}.{name}.");
                if (method.GetString("kind", "promise") != function.GetString("kind", "promise") ||
                    method.GetString("flow") != function.GetString("flow") ||
                    method.GetString("resultFlow") != function.GetString("resultFlow"))
                    throw new InvalidDataException($"Mismatched return shape for {native.Id}.{name}.");
                foreach (var field in new[] { "parameters", "returns" })
                    if (!JsonNode.DeepEquals(SdkShape(method[field]), SdkShape(function[field])))
                        throw new InvalidDataException($"Mismatched {field} SDK shape for {native.Id}.{name}.");
                method["description"] = function.GetString("description");
                method["parameters"] = function["parameters"]!.DeepClone();
                method["returns"] = function["returns"]!.DeepClone();
            }
        }
        if (bySymbol.Values.Any(skill => skill.GetBoolean("nativeContract") && !NativeSkillDirectory.Entries.Any(native => native.Id == skill.GetString("name"))))
            throw new InvalidDataException("Unknown native SDK Skill binding.");
        return catalog;
    }

    private static JsonNode? SdkShape(JsonNode? schema)
    {
        if (schema is not JsonObject and not JsonArray) return schema?.DeepClone();
        if (schema is JsonArray list) return new JsonArray(list.Select(SdkShape).ToArray());
        var result = new JsonObject();
        foreach (var (name, value) in schema!.AsObject())
        {
            if (name == "required" && value is JsonArray required)
                result[name] = new JsonArray(required.Select(item => JsonValues.GetText(item)).Order(StringComparer.Ordinal)
                    .Select(item => (JsonNode?)JsonValue.Create(item)).ToArray());
            // TypeScript number represents integer and floating point inputs.
            else if (name == "type" && JsonValues.GetText(value) == "integer") result[name] = "number";
            else result[name] = SdkShape(value);
        }
        return result;
    }

    private static readonly Lazy<HashSet<string>> Lifecycle = new(() =>
        HostSkills.Value.GetObject("hooks").GetArray("events")
            .SelectMany(item => new[] { item.GetString("event"), item.GetString("url") }).ToHashSet(StringComparer.Ordinal));

    internal static bool ExportsLifecycle(string key) => Lifecycle.Value.Contains(key);

    internal static IEnumerable<JsonObject> LibraryReflectionMethods(bool embedding) =>
        HostSkills.Value.GetObject(AgentLibrary.Name).GetObject("methods")
            .Where(item => item.Key is "read" or "transform" or "watch" || embedding && item.Key == "embed")
            .Select(item => item.Value!.AsObject());

    private static JsonObject? HostDeclaration(string symbol) => HostSkills.Value.Select(pair => pair.Value!.AsObject())
        .SingleOrDefault(skill => skill.GetString("name") == symbol);

    internal static IEnumerable<JsonObject> AgentHostMethods(string symbol, params string[] members)
    {
        var host = HostDeclaration(symbol)?.GetObject("methods") ?? new();
        var overrides = AgentClientSkills.Value.GetObject(symbol).GetObject("methods");
        var names = members.Length == 0 ? host.Select(pair => pair.Key) : members;
        foreach (var name in names)
        {
            var method = (JsonObject?)(overrides[name] ?? host[name]) ??
                throw new InvalidDataException($"Missing client contract: {symbol}.{name}.");
            var result = method.DeepClone().AsObject();
            if (host[name]?["source"] is { } source) result["source"] = source.DeepClone();
            yield return result;
        }
    }

    internal static JsonObject AgentHostTypes(string symbol)
    {
        var types = HostDeclaration(symbol)?.GetObject("types").DeepClone().AsObject() ?? new();
        foreach (var (name, value) in AgentClientSkills.Value.GetObject(symbol).GetObject("types"))
            types[name] = value?.DeepClone();
        return types;
    }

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
        skill != "workspace" || method == "shell" ||
        method == "startShell" && workspace?.CanStartShell == true;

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

    internal static string HostSkillSymbol(string key) => HostSkills.Value.GetObject(key).GetString("name");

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
            var members = ProjectHostMembers(name, skill!, caller, workspace);
            var binding = new JsonObject { ["name"] = symbol, ["service"] = HostServiceUrl(symbol), ["methods"] = members.MethodNames() };
            if (members.Hooks.Length != 0) binding["hooks"] = members.HookBindings();
            var registered = members.Actions.Where(method => method.GetString("source") == "registered").Select(method => method["name"]?.DeepClone()).ToArray();
            if (registered.Length != 0) binding["registered"] = new JsonArray(registered);
            var resultFlows = new JsonObject();
            foreach (var method in members.Actions)
            {
                if (method.GetString("resultFlow") is { Length: > 0 } flow)
                    resultFlows[method.GetString("name")] = flow;
            }
            if (resultFlows.Count != 0) binding["resultFlows"] = resultFlows;
            var taskResults = TaskResults(members);
            if (taskResults.Count != 0) binding["taskResults"] = taskResults;
            bindings[name] = binding;
        }
        return bindings;
    }

    private static SkillReflection.Members ProjectHostMembers(string name, JsonNode declaration, PluginPackage? caller, AgentWorkspace? workspace) =>
        new(declaration.GetObject("methods")
            .Where(method => caller is null || AvailableHostMethod(name, method.Key, workspace) && CanUseMethod(caller, name, method.Key))
            .Select(pair => pair.Value!.AsObject()), VisibleHostHooks(declaration, caller));

    private static JsonObject TaskResults(SkillReflection.Members members) => new(members.Actions
        .Where(action => action.GetString("kind") != "stream" &&
            action["returns"] is JsonObject result && SkillTaskContract.HasReferences(result))
        .Select(action => new KeyValuePair<string, JsonNode?>(action.GetString("name"), action["returns"]!.DeepClone())));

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
        {
            var members = binding.Members(target);
            result[binding.ServiceUrl] = new JsonObject
            {
                ["read"] = read, ["emit"] = target == caller, ["name"] = binding.Name,
                ["methods"] = members.MethodNames(),
                ["streams"] = new JsonArray(members.Actions.Where(method => method.GetString("kind") == "stream")
                    .Select(method => method["name"]?.DeepClone()).ToArray()),
                ["hooks"] = members.HookBindings(),
                ["taskResults"] = TaskResults(members)
            };
        }
        return result;
    }

    private sealed record SkillView(JsonObject Summary, Func<JsonObject> Inspect);

    private static JsonObject HostSkillSummary(string name, JsonNode declaration)
    {
        var symbol = declaration.GetString("name");
        return new() { ["name"] = symbol, ["url"] = SkillUrl.Write(NativeSkillUrl(symbol)),
            ["description"] = declaration.GetString("description"), ["documentation"] = SkillUrlValue.Write(HostSkillAsset + name, "asset"),
            ["service"] = SkillUrlValue.Write(HostServiceUrl(symbol), "action") };
    }

    internal static JsonObject InspectHostSkill(PluginPackage caller, string name, string? source = null, AgentWorkspace? workspace = null)
    {
        RequireHostReference(caller, HostSkillAsset + name, source, workspace);
        var declaration = HostSkills.Value.GetObject(name);
        return ProjectHostMembers(name, declaration, caller, workspace).Inspect(HostSkillSummary(name, declaration), declaration.GetObject("types"));
    }

    private IEnumerable<SkillView> SkillViews(Invocation invocation)
    {
        var caller = invocation.Package;
        var environment = invocation.Environment;
        var workspace = ActiveWorkspace(invocation);
        foreach (var (name, host) in HostCatalog(caller, invocation.SkillSource, workspace))
        {
            var summary = HostSkillSummary(name, host!);
            yield return new(summary, () => InspectHostSkill(caller, name, invocation.SkillSource, ActiveWorkspace(invocation)));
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
                var info = binding.Members(target).Inspect(summary);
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
        var members = ProjectHostMembers(name, host, caller, workspace);
        var guide = new JsonObject { ["name"] = host.GetString("name"),
            ["description"] = host.GetString("description"), ["permissions"] = host.GetArray("permissions").DeepClone(),
            ["types"] = members.ReferencedTypes(host.GetObject("types")) };
        var bytes = SkillDocumentation.ReferenceV3(guide, members);
        return new("application/vnd.sqlite3", bytes.Length, token => ReadBytes(bytes, token), Name: name + ".library");
    }
}
