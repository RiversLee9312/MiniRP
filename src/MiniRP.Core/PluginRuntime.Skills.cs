using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    public IEnumerable<AgentSkill> Skills(string agent, JsonObject environment, bool builtInOnly = false, AgentAssets? assets = null,
        Action<JsonObject>? showCard = null, Provider? provider = null, Action<JsonObject>? attach = null,
        Func<SessionModelInfo?>? sessionInfo = null, string? locale = null, bool manageAssets = false,
        MediaDescriptions? descriptions = null, AgentAssetWatches? watches = null, AgentWorkspace? workspace = null)
    {
        locale ??= environment.GetString("locale");
        JsonObject SessionContext() => WithSessionInfo(environment, sessionInfo?.Invoke());
        foreach (var package in catalog.Current)
        {
            if (builtInOnly && !package.BuiltIn || !Available(package, environment.GetString("preset"))) continue;
            foreach (var declaration in package.LocalizedManifest(locale).GetArray("skills"))
            {
                if (!PluginRpc.AllowsAgent(declaration.GetObject("access"), agent)) continue;
                var skillName = declaration.GetString("name");
                var assetSkill = package.BuiltIn && package.Id == "base" && skillName == AgentAssetStorage.SkillId;
                var researchSkill = package.BuiltIn && package.Id == "base" && skillName == "search-full";
                if (assetSkill && assets is null) continue;
                var research = researchSkill ? assets?.Research : null;
                if (researchSkill && research is null) continue;
                var basicSearch = researchSkill && agent is "env" or "preset" or "plugin";
                var key = basicSearch ? "search" : package.BuiltIn ? skillName : package.Id + "-" + skillName;
                if (!package.BuiltIn && agent == "preset" && key == "preset-docs")
                    key = $"plugin/{package.Id}/{skillName}";
                if (!package.BuiltIn)
                {
                    var serviceUrl = declaration.GetString("service");
                    var service = PluginRpc.Parse(serviceUrl).Service;
                    var contract = package.Manifest.GetObject("actions").GetObject("services").GetObject(service);
                    var methods = contract.GetObject("methods");
                    var functions = new JsonArray();
                    var labels = declaration.GetObject("display");
                    foreach (var (method, spec) in methods)
                    {
                        if (assets is null && declaration.GetArray("assetResults").Any(item => JsonValues.GetText(item) == method)) continue;
                        var function = spec!.DeepClone().AsObject();
                        function["name"] = method;
                        functions.AddNode(new JsonObject { ["type"] = "function", ["function"] = function });
                    }
                    var stateMethod = QualifiedTool(package, skillName + "-state");
                    var cardMethod = QualifiedTool(package, skillName + "-card");
                    AddStateTools(package, declaration, functions, stateMethod, showCard is null ? null : cardMethod, locale);
                    async Task<JsonNode?> InvokeMethod(string method, JsonObject args, CancellationToken ct)
                    {
                        RequireScope(package, environment.GetString("preset"));
                        if (method == stateMethod && declaration.GetArray("stateEntries").Count > 0)
                        {
                            if (!declaration.GetArray("stateEntries").Any(entry => JsonValues.GetText(entry) == args.GetString("key")))
                                throw new UnauthorizedAccessException("This skill cannot access that state entry.");
                            var state = State(package, environment, args);
                            state["db_key"] = ProjectionKey(package, state, environment);
                            return state;
                        }
                        if (method == cardMethod && declaration.GetArray("cards").Count > 0)
                        {
                            var id = args.GetString("id");
                            if (showCard is null || !declaration.GetArray("cards").Any(card => JsonValues.GetText(card) == id))
                                throw new UnauthorizedAccessException("This skill cannot show that card in the current session.");
                            var card = WhileCurrent(package, environment.GetString("preset"), () => Card(package, id, environment, locale));
                            card["plugin_card"] = new JsonObject { ["package"] = package.PackageName, ["signer"] = package.Signer,
                                ["id"] = id, ["environment"] = environment.DeepClone() };
                            showCard(card);
                            return new JsonObject { ["shown"] = true, ["id"] = id };
                        }
                        return await CallService(package, service, method, args, SessionContext(), null, agent, ct, workspace, assets);
                    }
                    yield return new AgentSkill(key, declaration.GetString("description"), functions, InvokeMethod,
                        Important: declaration.GetString("important"), DisplayName: declaration.GetString("title", key))
                    {
                        ActionUrl = serviceUrl,
                        RpcMethods = methods.Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal),
                        Flow = url => AgentFlow(package, environment.GetString("preset"), agent,
                            serviceUrl, url, assets),
                        HookUrls = PluginSkillExports.HookUrls(package.PackageName, contract),
                        Documentation = declaration.GetString("documentation"),
                        OpenDocumentation = () => OpenAgentAsset(declaration.GetString("documentation"),
                            package.PackageName, package.Signer, SessionContext()),
                        PluginToolSource = _ => new JsonObject { ["kind"] = "plugin", ["package"] = package.PackageName,
                            ["signer"] = package.Signer, ["skill"] = skillName },
                        PresentTool = (method, phase, text, plain) => labels[method] is JsonObject label
                            ? PresentTool(package, environment.GetString("preset"), skillName, label, method, phase, text, plain, locale) : null
                    };
                    continue;
                }
                var draft = package.BuiltIn && skillName == BuiltInSkillIds.PluginDev ? assets?.Project : null;
                var handlers = new Dictionary<string, string>(StringComparer.Ordinal);
                var presentations = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
                var assetTools = new HashSet<string>(StringComparer.Ordinal);
                if (draft is not null) yield return draft.ContainerSkill(watches);
                var tools = draft is not null ? PluginProjectAssets.Definitions()
                    : assetSkill && manageAssets ? AgentAssetStorage.Definitions() : new JsonArray();
                if (assetSkill && watches is not null)
                    foreach (var tool in AgentAssetWatches.Definitions()) tools.AddNode(tool);
                var localTools = tools.Select(definition => definition.GetObject("function").GetString("name")).ToHashSet(StringComparer.Ordinal);
                var editHandler = assetSkill ? package.Bind("minirp://actions/minirp.base/hooks/edit-asset") : "";
                var guide = BaseGuides.Value[skillName];
                foreach (var (methodName, binding) in package.Manifest.GetObject("actions").GetObject("services")
                    .GetObject(skillName).GetObject("methods"))
                {
                    if (basicSearch && methodName is not ("search" or "open_url")) continue;
                    var methodInfo = guide.Methods[methodName];
                    var returnsAsset = declaration.GetArray("assetResults").Any(id => JsonValues.GetText(id) == methodName);
                    if (returnsAsset && assets is null) continue;
                    var handler = package.Bind(binding.GetString("handler"));
                    if (assetSkill && handler != editHandler && (provider is null || attach is null)) continue;
                    // Provider tool names have a 64-character limit.
                    var qualified = QualifiedTool(package, methodName);
                    if (qualified.Length > 64) throw new InvalidDataException("Plugin tool name is too long.");
                    handlers.Add(qualified, handler);
                    if (declaration.GetObject("display")[methodName] is JsonObject toolDeclaration && toolDeclaration["presentation"] is JsonObject)
                        presentations.Add(qualified, toolDeclaration);
                    if (returnsAsset) assetTools.Add(qualified);
                    tools.AddNode(new JsonObject { ["type"] = "function", ["function"] = new JsonObject
                    {
                        ["name"] = qualified,
                        ["signature"] = methodInfo.GetString("signature"),
                        ["description"] = methodInfo.GetString("description") + (returnsAsset ? " Returns an Asset URL or list. Activate assets to inspect it." : ""),
                        ["parameters"] = methodInfo.GetObject("parameters").DeepClone()
                    } });
                }
                async Task<JsonObject> PresentAsset(AssetContent asset, string url, CancellationToken token)
                {
                    if (descriptions is not null && await descriptions.DescribeAsset(asset, url, token) is { } description)
                        return description;
                    var reading = await assets!.Present(asset, provider!, url, port, token);
                    if (reading.Attachment is not null) attach!(reading.Attachment);
                    return reading.Result;
                }
                var instructions = basicSearch
                    ? "Use search to find sources and open_url to read pages. Activate assets to read full Markdown through its Asset URL. Cached material may be stale."
                    : guide.Instructions;
                if (assetSkill && manageAssets) instructions += "\n" + AgentAssetStorage.OwnedAssetInstructions;
                if (draft is not null) instructions += "\n" + PluginProjectAssets.Instructions;
                var origin = new JsonObject { ["kind"] = "plugin", ["package"] = package.PackageName,
                    ["signer"] = package.Signer, ["skill"] = key == "search" && researchSkill ? key : skillName };
                yield return new AgentSkill(key, basicSearch ? "Find and read online sources." : declaration.GetString("description"), tools,
                    async (name, args, ct) =>
                    {
                        if (localTools.Contains(name))
                        {
                            if (assetSkill && AgentAssetWatches.IsTool(name)) return watches!.Set(name, args);
                            return draft is null ? await assets!.Manage(name, args, ct) :
                                await draft.Execute(name, args, ct, watches is null ? null : watches.Remove);
                        }
                        var handler = handlers[name];
                        var assetEdit = assetSkill && handler == editHandler;
                        var assetView = assetSkill && !assetEdit;
                        var supplied = assets?.SuppliedUrls(args);
                        AssetContent? OpenSupplied(string url, JsonObject options)
                        {
                            var content = supplied?.Contains(url) == true ? assets!.Open(url, options) :
                                assetView ? assets?.Development?.OpenPublicAsset(url, options) : null;
                            if (content is null || !assetView || !name.StartsWith("view_", StringComparison.Ordinal) ||
                                name == "view_url_metadata" || !args.ContainsKey("mime")) return content;
                            // A type override affects only the already authorized handle for this call.
                            return content with { MimeType = MessageAttachments.Mime(args) };
                        }
                        var invocation = new Invocation(package, handler, new()
                        { ["name"] = "skill.tool", ["skill"] = key, ["tool"] = name, ["arguments"] = args.DeepClone() }, SessionContext(),
                            SkillTool: true,
                            OpenSuppliedAsset: OpenSupplied,
                            PresentAsset: assetView ? PresentAsset : null,
                            EditSuppliedAsset: assetEdit ? assets!.Edit : null,
                            Research: research, Workspace: workspace, Output: package.UsesActions ? assets?.Output : null);
                        var result = await InvokeSkillTool(invocation, provider, attach, assets, ct);
                        if (assetTools.Contains(name)) (assets ?? throw new InvalidOperationException("This agent has no asset reader.")).Grant(package, result, supplied);
                        return result;
                    },
                    Required: researchSkill, Instructions: instructions,
                    OnActivate: () => Enqueue(package, package.Bind(PluginActions.Handler(declaration.GetObject("hooks"), "skill.activated")), new() { ["name"] = "skill.activated", ["skill"] = key }, SessionContext()),
                    OnEvent: (name, payload) => Enqueue(package, package.Bind(PluginActions.Handler(declaration.GetObject("hooks"), name)),
                        name is "tool.started" or "tool.finished" || package.Has("harness.read") ? payload : new() { ["name"] = name }, SessionContext()),
                    DisplayName: researchSkill ? "" : declaration.GetString("title", package.BuiltIn ? "" : key))
                {
                    ActionUrl = declaration.GetString("service"),
                    PluginToolSource = name => localTools.Contains(name) ? null : origin,
                    PresentTool = presentations.Count == 0 ? null : (name, phase, text, plain) =>
                        presentations.TryGetValue(name, out var tool) ? PresentTool(package, environment.GetString("preset"),
                            origin.GetString("skill"), tool, name, phase, text, plain, locale) : null
                };
            }
        }
    }

    private const string SessionInfoKey = "_session_info";

    internal static JsonObject WithSessionInfo(JsonObject environment, SessionModelInfo? info)
    {
        if (info is null) return environment;
        var context = (JsonObject)environment.DeepClone();
        context[SessionInfoKey] = info.Describe();
        return context;
    }
}
