using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSkill(
    string Name,
    string Description,
    JsonArray Tools,
    Func<string, JsonObject, CancellationToken, Task<JsonNode?>> Execute,
    bool Required = false,
    string Instructions = "",
    string DisplayName = "",
    string Important = "")
{
    internal static AgentSkill ParentCommunication(string sender, string initiator, Func<string, string, JsonObject, bool> deliver) =>
        MailSkill("Send messages to your delegating agent.", $"Your delegating agent's address is {initiator}.",
            (mail, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (mail.To != initiator) throw new UnauthorizedAccessException("Choose your delegating agent.");
                return MailReceipt.From(Engine.DeliverAgentMessage(sender, initiator, EnsembleConversation.RequireText(mail.Text), deliver));
            });

    internal static AgentSkill MailSkill(string description, string instructions, Func<AgentMail, CancellationToken, MailReceipt> send,
        string important = "")
    {
        var action = EnsembleChatsSkill.MethodSendMessage.BindSync(send);
        return new("Communications", description, new(action.Definition), (_, args, token) => action.Execute(args, token),
            Required: true, Instructions: instructions, Important: important) { Behavior = _ => action.Behavior };
    }

    public string Name { get; } = Name;
    internal string? Symbol { get; init; }
    internal Func<bool>? Visible { get; init; }
    internal string? PublicUrl { get; init; }
    internal string SkillUrl => PublicUrl ?? $"minirp://skills/minirp.base/{Uri.EscapeDataString(Name)}";
    internal Func<string, FlowSession.Binding>? Flow { get; init; }
    internal SkillStreamAction[] Streams { get; init; } = [];
    internal Func<string, FlowSession.Binding>? SubagentFlow { get; init; }
    internal Func<string, FlowSession.Binding>? LifecycleFlow { get; init; }
    internal JsonObject? HookUrls { get; init; }
    internal string? Documentation { get; init; }
    internal string? GuideLibrary { get; init; }
    internal Func<Func<string, bool>, PluginRuntime.AssetContent>? OpenPluginGuide { get; init; }
    internal Func<string, SkillBehavior> Behavior { get; init; } = static _ => default;
    internal Func<string, CancellationToken, Task<AgentLibraryBridge.Resource?>>? FileLibraryResource { get; init; }
    internal Func<string, CancellationToken, Task<JsonArray>>? Embed { get; init; }
    internal Func<JsonObject, bool, CancellationToken, Task<JsonObject?>>? FileRipgrep { get; init; }
    internal Action<string, JsonObject>? ObserveArguments { get; init; }
    internal Func<string, string, string, bool, ToolPresentation?>? PresentTool { get; init; }
    internal Func<string, JsonObject?>? PluginToolSource { get; init; }
    private readonly string displayName = DisplayName;
    private readonly string description = Description;
    private readonly string instructions = Instructions;
    private readonly JsonArray tools = (JsonArray)Tools.DeepClone();
    private readonly bool required = Required;
    private readonly Func<string, JsonObject, CancellationToken, Task<JsonNode?>> execute = Execute;

    public string GetDisplayName(string locale) => string.IsNullOrWhiteSpace(displayName)
        ? AgentLanguage.SkillName(Name, locale) : displayName;

    internal static string Binding(string name, string owner) => name + "#" + ReferenceId(owner);
    internal string BindingId => ResourceOwner is null ? Name : Binding(Name, ResourceOwner);

    internal sealed partial class Turn
    {
        internal const string Activate = "activateSkill";
        private const string Management = "Skills";
        private readonly Dictionary<string, AgentSkill> catalog;
        private readonly Dictionary<(string Skill, string Name), (AgentSkill Owner, JsonObject Definition, SkillBehavior Policy)> toolsBySkill = new();
        private readonly ConcurrentDictionary<string, byte> active = new(StringComparer.Ordinal);
        private readonly HashSet<string> offeredSkills;
        private readonly string locale;
        private readonly Action<SkillURL>? skillActivated;
        private readonly AgentSkill managementSkill;
        private int openUiExplicitlyActivated;
        private bool OpenUiExplicitlyActivated => Volatile.Read(ref openUiExplicitlyActivated) != 0;
        internal bool StreamsOpenUI { get; }
        internal bool AllowsBackgroundExec { get; }

        public Turn(IEnumerable<AgentSkill> skills, IEnumerable<string>? previouslyActive = null,
            string locale = AgentLanguage.Default, bool allowActivation = true, string openUiInstructions = "",
            Action<SkillURL>? skillActivated = null, bool allowBackgroundExec = true)
        {
            this.locale = locale;
            this.skillActivated = skillActivated;
            catalog = BuildCatalog(skills);
            if (catalog.ContainsKey(Management) || catalog.ContainsKey(CodeMode.Skill) || catalog.Keys.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Skills must have a name distinct from the runtime management skill.");
            catalog.Add(CodeMode.Skill, CodeMode.CreateSkill());
            foreach (var local in CoreClientSkills(allowActivation)) catalog.TryAdd(local.Name, local);

            var saved = previouslyActive?.ToHashSet(StringComparer.Ordinal);
            openUiExplicitlyActivated = saved?.Contains(OpenUiActivation) == true || saved?.Contains("interactive-ui") == true ? 1 : 0;
            var retained = saved?.Select(AvailableSkillId).ToHashSet(StringComparer.Ordinal);
            foreach (var skill in catalog.Values)
                if (skill.required || retained?.Contains(skill.Name) == true) active.TryAdd(skill.Name, 0);
            var supportsStreaming = openUiInstructions.Length is > 0 and <= 60000;
            BindOpenUI(supportsStreaming ? openUiInstructions : "");
            StreamsOpenUI = supportsStreaming && OpenUiExplicitlyActivated;
            offeredSkills = ActiveNames.ToHashSet(StringComparer.Ordinal);
            CanActivateSkills = allowActivation;
            AllowsBackgroundExec = allowBackgroundExec;
            managementSkill = new AgentSkill(Management,
                    """
                    Discover and activate Skills.
                    - In exec, use await api.Skills.list() for available Skills.
                    - Whenever a Skill capability, argument, result or Hook is unclear, use the Skills reflection API. Read the current contract with api.Skills.inspect(url) and call available Actions with api.Skills.open(url). Detailed guides are in the documentation Library.
                    """ + (CanActivateSkills ? "\n- Call activateSkill with {names:[url]} and use the Skill on the next request." : ""), CanActivateSkills ? new JsonArray(
                    MiniRP.Core.Tools.Define(Activate, "Enable Skills by URL from api.Skills.list(). Returns summaries and documentation URLs. Use in exec on the next request.",
                        new() { ["names"] = new JsonObject { ["type"] = "array", ["items"] = MiniRP.Core.SkillUrl.Schema() } },
                        "names")) : new(), ActivateSkill, Required: true,
                    Instructions: "Use a Skill URL from list(). Activation returns its description and documentation. Read the guide in exec with await using guide = await api.Library.read(documentation).")
                    { Behavior = static _ => new(SessionState: true, SkipPacing: true),
                        LocalMethods = PluginRuntime.AgentHostMethods(Management, "list", "listActive", "inspect", "open").ToArray() };
            IEnumerable<AgentSkill> all = catalog.Values.Prepend(managementSkill);
            foreach (var skill in all)
            {
                foreach (var definition in skill.tools)
                {
                    var name = ToolName(definition);
                    if (definition is not JsonObject function || function.GetString("type") != "function" ||
                        string.IsNullOrWhiteSpace(name) || name == "activate" || name == Activate && skill.Name != Management ||
                        !toolsBySkill.TryAdd((skill.Name, name), (skill, function, skill.Behavior(name))))
                        throw new ArgumentException("Invalid, duplicate or reserved tool in skill: " + skill.Name);
                }
            }
        }

        private const string OpenUiActivation = "OpenUI#explicit";
        internal IEnumerable<string> SavedActivations => ActiveNames.Select(id => catalog[id].BindingId)
            .Concat(OpenUiExplicitlyActivated ? [OpenUiActivation] : []);
        public IEnumerable<string> ActiveNames => catalog.Keys.Where(active.ContainsKey);
        public bool IsActive(string skill) => active.ContainsKey(skill);
        private (string Skill, string Name) Key(string name, string? skill)
        {
            if (skill is not null) return (skill, name);
            var matches = toolsBySkill.Keys.Where(key => key.Name == name).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : ("", name);
        }

        private bool CanUse(string skill) => skill == Management ||
            offeredSkills.Contains(skill) && catalog[skill].Visible?.Invoke() != false;
        internal SkillBehavior Behavior(string tool, string? skill = null) =>
            toolsBySkill.GetValueOrDefault(Key(tool, skill)).Policy;
        public bool Offers(string tool, string? skill = null)
        {
            var key = Key(tool, skill);
            return CanUse(key.Skill) && toolsBySkill.ContainsKey(key);
        }
        public string? OwnerOf(string tool, string? skill = null) => toolsBySkill.GetValueOrDefault(Key(tool, skill)).Owner?.Name;

        // The management tool belongs to this request, never to saved business activations.
        private IEnumerable<AgentSkill> PromptSkills => (CanActivateSkills
            ? VisibleSkills : VisibleSkills.Where(skill => CanUse(skill.Name))).Prepend(managementSkill);

        public JsonObject InstructionSections() => new(PromptSkills.Select(skill =>
            new KeyValuePair<string, JsonNode?>(skill.Name, JsonValue.Create(SkillDescription(skill) +
                (CanUse(skill.Name) ? " [active]" : " [available]")))));

        public string Prompt => "\n" + CodeMode.PromptMarker + "\n" +
            string.Join("\n", InstructionSections().Select(pair => $"- {pair.Key}: {JsonValues.GetText(pair.Value)}"));

        private string SkillDescription(AgentSkill skill)
        {
            var title = skill.GetDisplayName(locale);
            var summary = title == skill.Name ? skill.description : title + " — " + skill.description;
            if (!CanUse(skill.Name)) return summary;
            return summary + " Docs " + JsonValues.Serialize(SkillUrlValue.Write(skill.ReferenceUrl, "asset")) +
                (skill.important.Length == 0 ? "" : "\n" + skill.important);
        }

        private IEnumerable<AgentSkill> VisibleSkills => catalog.Values.Where(skill => skill.Visible?.Invoke() != false);
        private IEnumerable<JsonObject> ClientMethods(AgentSkill skill) => skill.ClientMethods.Where(method =>
            CanActivateSkills || skill.Name != AgentLibrary.Name || method.GetString("name") == "read");

        internal void RequireClientMember(string name, string member)
        {
            var skill = name == Management ? managementSkill : catalog.GetValueOrDefault(name);
            if (skill is null || !CanUse(name) || !ClientMethods(skill).Any(method => method.GetString("name") == member))
                throw new UnauthorizedAccessException($"The {name}.{member} capability is unavailable in this execution.");
        }

        private sealed record ProjectedSkill(JsonObject[] Remote, JsonObject[] Local, SkillReflection.Members Members);

        private ProjectedSkill ProjectMembers(AgentSkill skill)
        {
            var remote = skill.Name is Management or CodeMode.Skill ? [] : skill.tools.Select(CodeMode.DescribeTool)
                .Concat(skill.Streams.Select(action => CodeMode.DescribeTool(action.Definition))).ToArray();
            var local = ClientMethods(skill).ToArray();
            return new(remote, local, new(remote.Concat(local), skill.RegisteredHooks));
        }
        private IEnumerable<string> CodeSkillIds => VisibleSkills.Where(skill => skill.Name != CodeMode.Skill && offeredSkills.Contains(skill.Name))
            .Select(skill => skill.Name);

        internal JsonArray ListSkills(bool onlyActive)
        {
            var skills = PromptSkills.Where(skill => CanUse(skill.Name) || (!onlyActive && CanActivateSkills));
            return new(skills.Select(skill =>
            {
                var active = CanUse(skill.Name);
                var summary = active ? DescribeSkill(skill) : Summary(skill);
                summary.Remove("tools");
                summary["active"] = active;
                return summary;
            }).ToArray());
        }

        internal JsonObject InspectSkill(string url)
        {
            if (url.Length == 0) throw new ArgumentException("Choose a Skill URL from list().");
            if (PluginUrls.Route(url, "assets").Length != 0)
                throw new ArgumentException("Expected a Skill URL from api.Skills.list(), not a documentation Asset URL.");
            var skill = FindSkill(PromptSkills, url);
            if (skill is null || !CanUse(skill.Name))
                throw new UnauthorizedAccessException("Activate the skill before inspecting it.");
            var info = DescribeSkill(skill);
            info["active"] = true;
            var projected = ProjectMembers(skill);
            return projected.Members.Inspect(info);
        }

        public JsonArray Definitions() => new(toolsBySkill.Values.Where(tool => tool.Owner.Name != CodeMode.Skill && offeredSkills.Contains(tool.Owner.Name))
            .Select(tool => tool.Definition.DeepClone()).ToArray());

        internal bool CanActivateSkills { get; }
        internal bool OffersCodeTool(string name, string skill) =>
            skill is not (Management or CodeMode.Skill) && Offers(name, skill);

        internal bool AllowsLibrary => CanUse(AgentLibrary.Name);

        internal async Task<JsonArray> EmbedText(Func<CancellationToken, Task<string>> read, CancellationToken ct)
        {
            if (!catalog.TryGetValue(AgentLibrary.Name, out var skill) || !CanUse(skill.Name) || skill.Embed is not { } embed)
                throw new UnauthorizedAccessException("Embedding is unavailable.");
            return await embed(await read(ct), ct);
        }

        internal PluginRuntime.AssetContent? LibraryReference(string url)
        {
            var skill = PromptSkills.FirstOrDefault(candidate =>
                CanUse(candidate.Name) && candidate.ReferenceUrl == url);
            if (skill is not null)
                return skill.Reference(ProjectMembers(skill).Members, member => VisibleSkills.Any(owner => CanUse(owner.Name) &&
                    owner.ResourceOwner == skill.ResourceOwner && owner.DocumentationMemberOwner == member &&
                    owner.ReferenceUrl == url));
            foreach (var candidate in PromptSkills)
            {
                if (!CanUse(candidate.Name)) continue;
                if (candidate.GuideLibrary == url && candidate.OpenPluginGuide is { } openGuide)
                    return openGuide(member => VisibleSkills.Any(owner => CanUse(owner.Name) &&
                        owner.ResourceOwner == candidate.ResourceOwner && owner.DocumentationMemberOwner == member &&
                        owner.GuideLibrary == url));
                if (candidate.OpenGuide(url) is { } guide) return guide;
            }
            foreach (var id in CodeSkillIds)
            {
                var owner = catalog[id];
                if (owner.OpenStateLibrary is { } state && url == owner.ResourceUrl("state")) return state();
                if (owner.OpenCatalog is { } open && url == owner.ResourceUrl("catalog")) return open();
            }
            if (url.StartsWith(ReferencePrefix, StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Activate this Skill before reading its documentation.");
            return null;
        }

        internal Task<AgentLibraryBridge.Resource?> LibraryFile(string url, CancellationToken ct) =>
            FileLibraryMount is { } files && files.FileLibraryResource is { } open
                ? open(url, ct) : Task.FromResult<AgentLibraryBridge.Resource?>(null);

        internal JsonArray ModelDefinitions()
        {
            var codeTools = new JsonObject();
            foreach (var id in CodeSkillIds)
                codeTools[id] = new JsonArray(catalog[id].tools.Select(tool => (JsonNode?)JsonValue.Create(ToolName(tool))).ToArray());
            var definitions = new JsonArray();
            if (CanActivateSkills) definitions.AddNode(toolsBySkill[(Management, Activate)].Definition.DeepClone());
            definitions.AddNode(CodeMode.Definition(codeTools, CanActivateSkills, AllowsBackgroundExec));
            definitions.AddNode(CodeMode.ResetDefinition());
            return definitions;
        }

        internal FlowSession.Binding ResolveFlow(string url)
        {
            if (url.StartsWith("minirp://assets/", StringComparison.Ordinal))
            {
                RequireClientMember(AgentAssetStorage.SkillId, "watch");
                return Files(AgentAssetStorage.SkillId).FileAssets?.WatchFlow(url) ??
                    throw new UnauthorizedAccessException("The Asset Flow is unavailable.");
            }
            foreach (var id in CodeSkillIds)
            {
                var skill = catalog[id];
                if (!CanUse(id)) continue;
                if (skill.Flow is not null && skill.HookUrls?.Any(pair => JsonValues.GetText(pair.Value) == url) == true)
                    return skill.Flow(url);
            }
            throw new UnauthorizedAccessException("Activate an authorized Skill for this Hook.");
        }

        private AgentSkill RegisteredStream(string name, string member)
        {
            var skill = Files(name);
            if (!skill.Streams.Any(stream => stream.Name == member && stream.Definition.GetObject("function").GetString("source") == "registered"))
                throw new UnauthorizedAccessException($"The {name}.{member} Flow is unavailable.");
            return skill;
        }

        internal FlowSession.Binding ResolveLibraryFlow(string url)
        {
            RequireClientMember(AgentLibrary.Name, "watch");
            return Files(AgentAssetStorage.SkillId).FileAssets?.WatchFlow(url, library: true) ??
                throw new UnauthorizedAccessException("This Library Flow is unavailable.");
        }

        internal FlowSession.Binding ResolveSubagentFlow(string run) => RegisteredStream("Subagents", "watchRun").SubagentFlow?.Invoke(run) ??
            throw new UnauthorizedAccessException("This subagent run is unavailable.");

        internal FlowSession.Binding ResolveLifecycleFlow(string request) => RegisteredStream("EnsembleManagement", "watchLifecycle").LifecycleFlow?.Invoke(request) ??
            throw new UnauthorizedAccessException("This lifecycle request is unavailable.");

        internal JsonObject CodeSkills()
        {
            var result = new JsonObject();
            foreach (var skill in CodeSkillIds.Select(id => catalog[id]).Prepend(managementSkill).Prepend(catalog[CodeMode.Skill]))
            {
                var stub = DescribeSkill(skill);
                var projected = ProjectMembers(skill);
                if (projected.Local.Length != 0) stub["clientMethods"] = new JsonArray(projected.Local.Select(method => (JsonNode?)JsonValue.Create(method.GetString("name"))).ToArray());
                if (skill.ResourceOwner is not null) stub["binding"] = skill.BindingId;
                stub["methods"] = new JsonArray(projected.Remote.Select(method => (JsonNode)NativeSkillContract.OmitAbsent(new()
                {
                    ["name"] = method["name"]?.DeepClone(), ["kind"] = method["kind"]?.DeepClone(),
                    ["flow"] = method["flow"]?.DeepClone(), ["source"] = method["source"]?.DeepClone(),
                    ["resultFlow"] = method["resultFlow"]?.DeepClone(), ["returns"] = method["returns"]?.DeepClone()
                })).ToArray());
                if (projected.Members.Hooks.Length != 0) stub["hooks"] = projected.Members.HookBindings();
                result[skill.Name] = stub;
            }
            return result;
        }

        private JsonObject Summary(AgentSkill skill) => new()
        {
            ["name"] = skill.Symbol ?? skill.Name, ["url"] = MiniRP.Core.SkillUrl.Write(skill.SkillUrl),
            ["displayName"] = skill.GetDisplayName(locale), ["description"] = skill.description
        };

        private static AgentSkill? FindSkill(IEnumerable<AgentSkill> visible, string id)
        {
            var candidates = visible as AgentSkill[] ?? visible.ToArray();
            if (candidates.FirstOrDefault(skill => skill.SkillUrl == id) is { } exact) return exact;
            var matches = candidates.Where(skill => skill.Name == id || skill.Symbol == id).Take(2).ToArray();
            if (matches.Length > 1) throw new ArgumentException("Several Skills have this name. Use a Skill URL from api.Skills.list().");
            return matches.FirstOrDefault();
        }

        private JsonObject SkillReference(AgentSkill skill)
        {
            var info = Summary(skill);
            info["documentation"] = SkillUrlValue.Write(skill.ReferenceUrl, "asset");
            if (skill.important.Length > 0) info["important"] = skill.important;
            return info;
        }

        private JsonObject DescribeSkill(AgentSkill skill)
        {
            var info = SkillReference(skill);
            if (skill.Name is Management or CodeMode.Skill)
            {
                if (skill.Name == Management) info["callable"] = true;
                info["tools"] = new JsonArray(skill.tools.Select(CodeMode.DescribeTool).ToArray());
                return info;
            }
            if (skill.Symbol is not null) info["symbol"] = skill.Symbol;
            var members = ProjectMembers(skill).Members;
            info["callable"] = members.Actions.Length != 0 || members.Hooks.Length != 0;
            if (skill.OpenStateLibrary is not null) info["stateLibrary"] = SkillUrlValue.Write(skill.ResourceUrl("state"), "asset");
            if (skill.OpenCatalog is not null) info["catalog"] = SkillUrlValue.Write(skill.ResourceUrl("catalog"), "asset");
            if (skill.CardIds is not null) info["cards"] = skill.CardIds.DeepClone();
            return info;
        }

        public ToolPresentation? Presentation(string name, string phase, string text, bool plain = false, string? skill = null) =>
            Offers(name, skill) ? toolsBySkill[Key(name, skill)].Owner.PresentTool?.Invoke(name, phase, text, plain) : null;

        public JsonObject? TraceSource(string name, string? skill = null)
        {
            var key = Key(name, skill);
            if (!CanUse(key.Skill) || !toolsBySkill.TryGetValue(key, out var tool)) return null;
            return tool.Owner.PluginToolSource?.Invoke(name) is { } plugin ? (JsonObject)plugin.DeepClone()
                : new() { ["kind"] = "native", ["skill"] = tool.Owner.Name };
        }

        internal void ObserveCodeArguments(string name, string skill, JsonObject args) =>
            toolsBySkill[Key(name, skill)].Owner.ObserveArguments?.Invoke(name, args);

        internal IAsyncEnumerable<JsonNode> InvokeStream(string skill, string name, JsonObject args, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var action = Files(skill).Streams.FirstOrDefault(item => item.Name == name) ??
                throw new UnauthorizedAccessException("This streaming Action is unavailable.");
            return action.Execute(args, token);
        }

        internal Task<JsonObject?> RipgrepFile(JsonObject args, bool replace, CancellationToken ct) =>
            RipgrepMount is { } files && files.FileRipgrep is { } operation
                ? operation(args, replace, ct) : Task.FromResult<JsonObject?>(null);

        public async Task<JsonNode?> Invoke(string name, JsonObject args, CancellationToken ct, string? skill = null)
        {
            ct.ThrowIfCancellationRequested();
            var key = Key(name, skill);
            if (!toolsBySkill.TryGetValue(key, out var tool))
                throw new ToolFailure("This tool is unavailable for the requested skill.", "tool_unavailable", "availability",
                    "Return await api.Skills.listActive() in exec. Check the exact Skill name and its documentation.");
            if (!CanUse(key.Skill))
                throw new ToolFailure("This skill is inactive.", "skill_inactive", "availability",
                    "Call activateSkill with the Skill's URL object from api.Skills.list() before using its tools in a new exec call.");
            ToolArguments.Validate(args, tool.Definition.GetObject("function").GetObject("parameters"));
            return await tool.Owner.execute(name, args, ct);
        }

        private string AvailableSkillId(string id)
        {
            // Neither a URL nor a legacy slug proves which signer owned a plugin Skill.
            // Restore only exact bindings. The aliases below migrate host-owned Skills.
            if (catalog.TryGetValue(id, out var direct)) return direct.BindingId == id ? id : "";
            if (id.Contains('#')) return catalog.Values.FirstOrDefault(skill => skill.BindingId == id)?.Name ?? "";
            var current = BuiltInSkillIds.Current(id);
            return current == "SearchFull" && !catalog.ContainsKey(current) && catalog.ContainsKey("Search") ? "Search" : current;
        }

        private Task<JsonNode?> ActivateSkill(string _, JsonObject args, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var names = args.GetArray("names");
            if (names.Count == 0) throw new ArgumentException("Supply one or more Skill URL objects in names.");
            var selected = new List<AgentSkill>();
            foreach (var name in names)
            {
                string id;
                try { id = MiniRP.Core.SkillUrl.Read(name); }
                catch (ArgumentException) { throw ToolArguments.Invalid("names", "Skill URL objects from api.Skills.list()"); }
                var skill = FindSkill(VisibleSkills, id);
                if (skill is null || skill.Visible?.Invoke() == false)
                    throw new ToolFailure($"Skill '{id}' is unavailable in this session.", "skill_unavailable", "availability",
                        "Use a Skill URL object from api.Skills.list().", new() { ["available_skills"] =
                            new JsonArray(VisibleSkills.Select(item => (JsonNode?)MiniRP.Core.SkillUrl.Write(item.SkillUrl)).ToArray()) });
                if (!selected.Contains(skill)) selected.Add(skill);
            }
            var activated = new JsonArray();
            foreach (var skill in selected)
            {
                var added = active.TryAdd(skill.Name, 0);
                var firstActivation = skill.Name == "OpenUI"
                    ? Interlocked.Exchange(ref openUiExplicitlyActivated, 1) == 0
                    : added;
                if (firstActivation) skillActivated?.Invoke(new(skill.SkillUrl));
                activated.AddNode(SkillReference(skill));
            }
            return Task.FromResult<JsonNode?>(new JsonObject { ["skills"] = activated });
        }

        private static string ToolName(JsonNode? tool) => tool.GetObject("function").GetString("name");
    }
}
