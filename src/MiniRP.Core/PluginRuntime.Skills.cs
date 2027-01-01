using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal SubagentCoordinator? SubagentRuns { get; set; }

    public IEnumerable<AgentSkill> Skills(string agent, JsonObject environment, bool builtInOnly = false, AgentAssets? assets = null,
        Action<JsonObject>? showCard = null, Provider? provider = null, Action<JsonObject>? attach = null,
        Func<SessionModelInfo?>? sessionInfo = null, string? locale = null, bool manageAssets = false,
        MediaDescriptions? descriptions = null, AgentWorkspace? workspace = null,
        MemoryDb? agentDatabase = null)
    {
        locale ??= environment.GetString("locale");
        JsonObject SessionContext()
        {
            var context = WithSessionInfo(environment, sessionInfo?.Invoke());
            if (agentDatabase is null) return context;
            var own = (JsonObject)context.DeepClone();
            own["_agent_database"] = agentDatabase.Path;
            return own;
        }
        foreach (var package in catalog.Current)
        {
            if (builtInOnly && !package.BuiltIn || !Available(package, environment.GetString("preset"))) continue;
            foreach (var binding in PluginSkillExports.Bindings(package))
            {
                if (!PluginRpc.AllowsAgent(binding.Access, agent, package, HarnessExecution.AgentGroup)) continue;
                var declaration = binding.Skill;
                var skillName = binding.Name;
                var guide = package.BuiltIn ? BaseGuides.Value[skillName] : null;
                var assetSkill = guide?.Context == "assets";
                var researchSkill = guide?.Context == "search";
                if (assetSkill && assets is null) continue;
                var research = researchSkill ? assets?.Research : null;
                if (researchSkill && research is null) continue;
                var key = package.BuiltIn ? skillName : PluginSkillExports.Url(package, skillName);
                var functions = new JsonArray();
                var pluginStreams = new List<SkillStreamAction>();
                foreach (var (method, spec) in binding.Methods)
                {
                    if (!PluginSkillExports.Available(spec, "codemode")) continue;
                    if (assetSkill && (provider is null || attach is null)) continue;
                    var returnsAsset = binding.ReturnsAsset(method);
                    if (returnsAsset && assets is null) continue;
                    var function = guide is null ? binding.DescribeAction(package, method) : guide.Methods[method].DeepClone().AsObject();
                    function["name"] = method;
                    if (guide is not null && returnsAsset)
                        function["description"] = function.GetString("description") + " Returns an Asset URL or list. Use Assets to inspect authorized results.";
                    var definition = new JsonObject { ["type"] = "function", ["function"] = function };
                    if (function.GetString("kind") == "stream")
                        pluginStreams.Add(new(method, definition, (args, token) =>
                            StreamSkill(package, skillName, method, args, SessionContext(), null, agent, workspace, assets, token)));
                    else functions.AddNode(definition);
                }
                var origin = new JsonObject { ["kind"] = "plugin", ["package"] = package.PackageName,
                    ["signer"] = package.Signer, ["skill"] = skillName };
                var labels = declaration.GetObject("display");
                ToolPresentation? Presentation(string method, string phase, string text, bool plain) =>
                    labels[method] is JsonObject label && label["presentation"] is JsonObject
                        ? PresentTool(package, environment.GetString("preset"), origin.GetString("skill"), label, method, phase, text, plain, locale)
                        : null;
                string Text(string field, string fallback = "") =>
                    binding.Text(package, field, locale, fallback);
                bool Visible() => IsCurrent(package) && Available(package, environment.GetString("preset"))
                    && PluginRpc.AllowsAgent(binding.Access, agent, package, HarnessExecution.AgentGroup);
                void RequireAccess()
                {
                    RequireScope(package, environment.GetString("preset"));
                    if (!PluginRpc.AllowsAgent(binding.Access, agent, package, HarnessExecution.AgentGroup))
                        throw new UnauthorizedAccessException("Skill unavailable.");
                }
                if (guide is null)
                {
                    var entries = declaration.GetArray("stateEntries");
                    var cards = showCard is null ? new JsonArray() : declaration.GetArray("cards");
                    CardReceipt Display(string id)
                    {
                        RequireAccess();
                        if (!cards.Any(card => JsonValues.GetText(card) == id))
                            throw new UnauthorizedAccessException("This Skill cannot show the requested card.");
                        var card = WhileCurrent(package, environment.GetString("preset"), () => Card(package, id, environment, locale));
                        card["plugin_card"] = new JsonObject { ["package"] = package.PackageName, ["signer"] = package.Signer,
                            ["id"] = id, ["environment"] = environment.DeepClone() };
                        showCard!(card);
                        return new(true, id);
                    }
                    Task<JsonNode?> InvokeMethod(string method, JsonObject args, CancellationToken ct) =>
                        CallSkill(package, skillName, method, args, SessionContext(), null, agent, ct, workspace, assets);
                    AssetContent OpenReference(string url, Func<string, bool> activeSkill)
                    {
                        RequireAccess();
                        var context = (JsonObject)environment.DeepClone();
                        context["_library_role"] = agent;
                        return OpenAgentAsset(url, package.PackageName, package.Signer, context, activeSkill: activeSkill);
                    }
                    var hooks = binding.DescribeHooks(package, "codemode").ToArray();
                    yield return new AgentSkill(key, Text("description"), functions, InvokeMethod,
                        Important: Text("important"), DisplayName: Text("title", skillName))
                    {
                        Visible = Visible,
                        Symbol = skillName,
                        PublicUrl = key,
                        ResourceOwner = package.StorageKey,
                        StateLibrary = entries.Count == 0 ? null : StateReference(package, environment, entries, locale, RequireAccess),
                        ShowCard = cards.Count == 0 ? null : Display,
                        CardIds = cards.Count == 0 ? null : cards,
                        Flow = url => AgentFlow(package, environment.GetString("preset"), agent, skillName, url, assets),
                        HookReferences = hooks,
                        Streams = pluginStreams.ToArray(),
                        HookUrls = new SkillReflection.Members([], hooks).HookBindings(),
                        Documentation = declaration.GetString("documentation"),
                        DocumentationMemberOwner = binding.Name,
                        OpenDocumentation = activeSkill => OpenReference(binding.Documentation, activeSkill),
                        GuideLibrary = binding.GuideLibrary,
                        OpenPluginGuide = binding.GuideLibrary is { } library
                            ? activeSkill => OpenReference(library, activeSkill) : null,
                        Behavior = static _ => SkillBehavior.Data,
                        PluginToolSource = _ => origin,
                        PresentTool = labels.Count > 0 ? Presentation : null
                    };
                    continue;
                }
                var development = guide.Context == "development" ? assets : null;
                var draft = development?.Project;
                var canDevelop = development is not null && (draft is not null ||
                    agent == "preset" && development.EnsureDevelopment is not null);
                async Task<JsonObject> PresentAsset(AssetContent asset, string url, CancellationToken token)
                {
                    if (descriptions is not null && await descriptions.DescribeAsset(asset, url, token) is { } description)
                        return PublicResult(description);
                    var reading = await assets!.Present(asset, provider!, url, port, token);
                    if (reading.Attachment is not null) attach!(reading.Attachment);
                    return PublicResult(reading.Result);
                }
                var projection = new AgentProjection(key, functions, assetSkill ? PresentAsset : null, research);
                var instructions = guide.Instructions;
                if (assetSkill && manageAssets) instructions += "\n" + AgentAssetStorage.OwnedAssetInstructions;
                if (canDevelop) instructions += "\n" + PluginProjectAssets.Instructions;
                yield return new AgentSkill(key, Text("description"), functions,
                    (name, args, ct) =>
                        CallSkill(package, skillName, name, args, SessionContext(), null,
                        agent, ct, workspace, assets, projection),
                    Required: researchSkill || assetSkill, Instructions: instructions, Important: Text("important"),
                    DisplayName: researchSkill ? "" : Text("title"))
                {
                    Visible = Visible,
                    PublicUrl = PluginSkillExports.Url(package, key),
                    HookReferences = guide.HookReferences,
                    PreviewDefinition = canDevelop ? guide.Methods["preview"] : null,
                    OpenCatalog = canDevelop ? () => CatalogReference(package, environment) : null,
                    Preview = canDevelop ? (args, ct) =>
                    {
                        var previewEnvironment = SessionContext();
                        if (previewEnvironment["_agent_execution"] is null &&
                            HarnessExecution.Current is { Kind: "agent" } previewExecution)
                            previewEnvironment["_agent_execution"] = previewExecution.Describe();
                        return PreviewDraft(package, previewEnvironment, args, provider, attach, assets, ct);
                    } : null,
                    Behavior = method =>
                        binding.Methods[method].GetString("hostAction") == HostRoute.DevelopmentPluginPublish
                        ? new SkillBehavior(Result: SkillResult.Verification) : default,
                    FileAssets = assetSkill ? assets : null, OwnFiles = assetSkill && manageAssets,
                    ManagedFiles = canDevelop
                        ? (method, args, ct) => development!.EnsureDevelopmentProject().Execute(method, args, ct)
                        : null,
                    OwnsManagedArguments = canDevelop ? args => development?.Project?.OwnsManaged(args) == true : null,
                    PluginToolSource = _ => origin,
                    PresentTool = labels.Count > 0 ? Presentation : null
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
