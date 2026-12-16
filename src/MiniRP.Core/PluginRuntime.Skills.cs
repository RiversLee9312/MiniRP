using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal Func<MemoryDb, string, FlowSession.Binding>? OpenSubagentRunUpdates { get; set; }

    public IEnumerable<AgentSkill> Skills(string agent, JsonObject environment, bool builtInOnly = false, AgentAssets? assets = null,
        Action<JsonObject>? showCard = null, Provider? provider = null, Action<JsonObject>? attach = null,
        Func<SessionModelInfo?>? sessionInfo = null, string? locale = null, bool manageAssets = false,
        MediaDescriptions? descriptions = null, AgentAssetWatches? watches = null, AgentWorkspace? workspace = null,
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
                var guide = package.BuiltIn ? BaseGuides.Value[skillName] : null;
                var assetSkill = guide?.Context == "assets";
                var researchSkill = guide?.Context == "research";
                if (assetSkill && assets is null) continue;
                var research = researchSkill ? assets?.Research : null;
                if (researchSkill && research is null) continue;
                var basicSearch = researchSkill && agent is "env" or "preset" or "plugin";
                var key = basicSearch ? "search" : package.BuiltIn ? skillName : PluginSkillExports.Url(package, skillName);
                var functions = new JsonArray();
                foreach (var (method, spec) in binding.Methods)
                {
                    if (basicSearch && !guide!.Methods[method].GetBoolean("basic")) continue;
                    if (assetSkill && (provider is null || attach is null)) continue;
                    var returnsAsset = binding.ReturnsAsset(method);
                    if (returnsAsset && assets is null) continue;
                    var function = guide is null ? binding.DescribeAction(package, method) : guide.Methods[method].DeepClone().AsObject();
                    function["name"] = method;
                    if (guide is not null && returnsAsset)
                        function["description"] = function.GetString("description") + " Returns an Asset URL or list. Activate assets to inspect it.";
                    functions.AddNode(new JsonObject { ["type"] = "function", ["function"] = function });
                }
                var origin = new JsonObject { ["kind"] = "plugin", ["package"] = package.PackageName,
                    ["signer"] = package.Signer, ["skill"] = basicSearch ? key : skillName };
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
                        Important: Text("important"), DisplayName: Text("title", PluginSkillExports.Symbol(skillName)))
                    {
                        Visible = Visible,
                        Symbol = PluginSkillExports.Symbol(skillName),
                        PublicUrl = PluginSkillExports.Url(package, skillName),
                        ActionUrl = binding.ServiceUrl,
                        ResourceOwner = package.StorageKey,
                        StateLibrary = entries.Count == 0 ? null : StateReference(package, environment, entries, locale, RequireAccess),
                        ShowCard = cards.Count == 0 ? null : Display,
                        CardIds = cards.Count == 0 ? null : cards,
                        Flow = url => AgentFlow(package, environment.GetString("preset"), agent,
                            binding.ServiceUrl, url, assets),
                        HookReferences = binding.DescribeHooks(package).ToArray(),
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
                var projection = new AgentProjection(key, functions, assetSkill ? PresentAsset : null, research);
                var instructions = basicSearch
                    ? "Use const web = await api.Skills.open('search') then await web.search({query}) or await web.openUrl({url}). Activate assets to read full Markdown through its Asset URL. Cached material may be stale."
                    : guide.Instructions;
                if (assetSkill && manageAssets) instructions += "\n" + AgentAssetStorage.OwnedAssetInstructions;
                if (draft is not null) instructions += "\n" + PluginProjectAssets.Instructions;
                FlowSession.Binding RunFlow(string url)
                {
                    if (url != SubagentRunSkill.Contract.Url("runUpdates")) throw new UnauthorizedAccessException("Flow unavailable.");
                    RequireAccess();
                    var binding = OpenSubagentRunUpdates!(agentDatabase!, environment.GetString("preset"));
                    return binding with { Authorize = asset => { RequireAccess(); binding.Authorize(asset); } };
                }
                var runHook = skillName == "subagents" && agent == "preset" && agentDatabase is not null && OpenSubagentRunUpdates is not null;
                var hookReferences = guide.HookReferences;
                if (runHook)
                {
                    var contract = SubagentCoordinator.DescribeRunHook();
                    var reference = guide.HookReferences.Single(hook => hook.GetString("name") == contract.GetString("name"));
                    contract["usage"] = reference["usage"]?.DeepClone();
                    contract["signature"] = reference["signature"]?.DeepClone();
                    hookReferences = [contract];
                }
                yield return new AgentSkill(key, basicSearch ? "Find and read online sources." : Text("description"), functions,
                    (name, args, ct) => CallService(package, binding.Service, name, args, SessionContext(), null,
                        agent, ct, workspace, assets, projection),
                    Required: researchSkill, Instructions: instructions,
                    OnActivate: () => Enqueue(package, package.Bind(PluginActions.Handler(declaration.GetObject("hooks"), "skill.activated")), new() { ["name"] = "skill.activated", ["skill"] = key }, SessionContext()),
                    OnEvent: (name, payload) => Enqueue(package, package.Bind(PluginActions.Handler(declaration.GetObject("hooks"), name)),
                        name is "tool.started" or "tool.finished" || package.Has("harness.read") ? payload : new() { ["name"] = name }, SessionContext()),
                    DisplayName: researchSkill ? "" : Text("title"))
                {
                    Visible = Visible,
                    PublicUrl = PluginSkillExports.Url(package, key),
                    ActionUrl = binding.ServiceUrl,
                    HookReferences = hookReferences,
                    Flow = runHook ? RunFlow : null,
                    HookUrls = runHook ? new() { ["runUpdates"] = SubagentRunSkill.Contract.Url("runUpdates") } : null,
                    PreviewDefinition = draft is null ? null : guide.Methods["preview"],
                    OpenCatalog = draft is null ? null : () => CatalogReference(package, environment),
                    Preview = draft is null ? null : (args, ct) => PreviewDraft(package, SessionContext(), args, provider, attach, assets, ct),
                    Behavior = method => binding.Methods[method].GetString("hostAction") == HostRoute.DevelopmentPluginPublish
                        ? new SkillBehavior(Result: SkillResult.Verification) : default,
                    FileAssets = assetSkill ? assets : null, OwnFiles = assetSkill && manageAssets,
                    FileWatches = assetSkill ? watches : null,
                    ManagedFiles = draft is null ? null : (method, args, ct) => draft.Execute(method, args, ct, watches is null ? null : watches.Remove),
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
