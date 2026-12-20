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
        JsonObject SessionContext() => WithSessionInfo(environment, sessionInfo?.Invoke());
        foreach (var package in catalog.Current)
        {
            if (builtInOnly && !package.BuiltIn || !Available(package, environment.GetString("preset"))) continue;
            foreach (var binding in PluginSkillExports.Bindings(package))
            {
                if (!PluginRpc.AllowsAgent(binding.Access, agent, package, HarnessExecution.AgentGroup)) continue;
                var declaration = binding.Skill;
                var skillName = binding.Name;
                var guide = package.BuiltIn ? BaseGuides.Value[binding.Service] : null;
                var assetSkill = guide?.Context == "assets";
                var researchSkill = guide?.Context == "research";
                if (assetSkill && assets is null) continue;
                var research = researchSkill ? assets?.Research : null;
                if (researchSkill && research is null) continue;
                var basicSearch = researchSkill && agent is "env" or "preset" or "plugin";
                var key = package.BuiltIn ? skillName : PluginSkillExports.Url(package, skillName);
                var functions = new JsonArray();
                var pluginStreams = new List<SkillStreamAction>();
                foreach (var (method, spec) in binding.Methods)
                {
                    if (basicSearch && !guide!.Methods[method].GetBoolean("basic")) continue;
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
                            StreamService(package, binding.Service, method, args, SessionContext(), null, agent, workspace, assets, token)));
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
                        CallService(package, binding.Service, method, args, SessionContext(), null, agent, ct, workspace, assets);
                    yield return new AgentSkill(key, Text("description"), functions, InvokeMethod,
                        Important: Text("important"), DisplayName: Text("title", skillName))
                    {
                        Visible = Visible,
                        Symbol = skillName,
                        PublicUrl = PluginSkillExports.Url(package, skillName),
                        ActionUrl = binding.ServiceUrl,
                        ResourceOwner = package.StorageKey,
                        StateLibrary = entries.Count == 0 ? null : StateReference(package, environment, entries, locale, RequireAccess),
                        ShowCard = cards.Count == 0 ? null : Display,
                        CardIds = cards.Count == 0 ? null : cards,
                        Flow = url => AgentFlow(package, environment.GetString("preset"), agent,
                            binding.ServiceUrl, url, assets),
                        HookReferences = binding.DescribeHooks(package).ToArray(),
                        Streams = pluginStreams.ToArray(),
                        HookUrls = PluginSkillExports.HookUrls(package.PackageName, binding.Contract),
                        Documentation = declaration.GetString("documentation"),
                        DocumentationMemberOwner = binding.Name,
                        OpenDocumentation = activeSkill =>
                        {
                            RequireAccess();
                            var context = (JsonObject)environment.DeepClone();
                            context["_library_role"] = agent;
                            return OpenAgentAsset(declaration.GetString("documentation"),
                                package.PackageName, package.Signer, context, activeSkill: activeSkill);
                        },
                        Behavior = static _ => SkillBehavior.Data,
                        PluginToolSource = _ => origin,
                        PresentTool = labels.Count > 0 ? Presentation : null
                    };
                    continue;
                }
                var draft = guide.Context == "development" ? assets?.Project : null;
                async Task<JsonObject> PresentAsset(AssetContent asset, string url, CancellationToken token)
                {
                    if (descriptions is not null && await descriptions.DescribeAsset(asset, url, token) is { } description)
                        return PublicResult(description);
                    var reading = await assets!.Present(asset, provider!, url, port, token);
                    if (reading.Attachment is not null) attach!(reading.Attachment);
                    return PublicResult(reading.Result);
                }
                var runs = skillName == "Subagents" && agent == "preset" && agentDatabase is not null ? SubagentRuns : null;
                var runActions = new Dictionary<string, SkillAction>(StringComparer.Ordinal);
                SkillStreamAction[] runStreams = [];
                if (runs is not null)
                {
                    var cancel = SubagentRunSkill.MethodCancelRun.Bind((input, ct) => runs.CancelRun(agentDatabase!, environment.GetString("preset"), input, ct));
                    cancel.Definition.GetObject("function")["usage"] = JsonValues.Clone(guide.References[cancel.Name]["usage"]);
                    cancel.Definition.GetObject("function")["signature"] = JsonValues.Clone(guide.References[cancel.Name]["signature"]);
                    runActions.Add(cancel.Name, cancel);
                    functions.AddNode(cancel.Definition);
                    runStreams = [SubagentRunSkill.MethodWatchRun.Bind((input, ct) => runs.ReadRun(agentDatabase!, environment.GetString("preset"), input, ct))];
                    var watch = runStreams[0].Definition.GetObject("function");
                    watch["usage"] = JsonValues.Clone(guide.References["watchRun"]["usage"]);
                    watch["signature"] = JsonValues.Clone(guide.References["watchRun"]["signature"]);
                }
                var projection = new AgentProjection(key, functions, assetSkill ? PresentAsset : null, research);
                var instructions = basicSearch
                    ? "Use const web = await api.Skills.open('SearchFull') then await web.search({query}) or await web.openUrl({url}). Locate relevant Markdown excerpts first using api.Ripgrep.search({asset:page.assetUrl,pattern:relevantKeyword,limit:5,before:2,after:2}). Use Assets.openRead for complete or sequential content. Cached material may be stale."
                    : guide.Instructions;
                if (assetSkill && manageAssets) instructions += "\n" + AgentAssetStorage.OwnedAssetInstructions;
                if (draft is not null) instructions += "\n" + PluginProjectAssets.Instructions;
                yield return new AgentSkill(key, basicSearch ? "Find and read online sources." : Text("description"), functions,
                    (name, args, ct) => runActions.TryGetValue(name, out var control) ? control.Execute(args, ct) :
                        CallService(package, binding.Service, name, args, SessionContext(), null,
                        agent, ct, workspace, assets, projection),
                    Required: researchSkill || assetSkill, Instructions: instructions,
                    DisplayName: researchSkill ? "" : Text("title"))
                {
                    Visible = Visible,
                    PublicUrl = PluginSkillExports.Url(package, key),
                    ActionUrl = binding.ServiceUrl,
                    HookReferences = guide.HookReferences,
                    Streams = runStreams,
                    SubagentFlow = runs is null ? null : run =>
                    {
                        RequireAccess();
                        return runs.WatchRun(agentDatabase!, environment.GetString("preset"), run);
                    },
                    PreviewDefinition = draft is null ? null : guide.Methods["preview"],
                    OpenCatalog = draft is null ? null : () => CatalogReference(package, environment),
                    Preview = draft is null ? null : (args, ct) => PreviewDraft(package, SessionContext(), args, provider, attach, assets, ct),
                    Behavior = method => runActions.TryGetValue(method, out var control) ? control.Behavior :
                        binding.Methods[method].GetString("hostAction") == HostRoute.DevelopmentPluginPublish
                        ? new SkillBehavior(Result: SkillResult.Verification) : default,
                    FileAssets = assetSkill ? assets : null, OwnFiles = assetSkill && manageAssets,
                    ManagedFiles = draft is null ? null : (method, args, ct) => draft.Execute(method, args, ct),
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
