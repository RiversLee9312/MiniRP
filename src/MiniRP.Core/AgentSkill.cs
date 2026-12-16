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
    Action? OnActivate = null,
    Action<string, JsonObject>? OnEvent = null,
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

    internal static AgentSkill MailSkill(string description, string instructions, Func<AgentMail, CancellationToken, MailReceipt> send)
    {
        var action = EnsembleChatsSkill.MethodSendMessage.BindSync(send);
        return new("Communications", description, new(action.Definition), (_, args, token) => action.Execute(args, token),
            Required: true, Instructions: instructions) { Behavior = _ => action.Behavior };
    }

    public string Name { get; } = Name;
    internal static readonly AgentSkill SubagentTask = new("subagent-task", "Complete the delegated task.", new(),
        (_, _, _) => throw new InvalidOperationException(), Required: true);
    internal string? Symbol { get; init; }
    internal Func<bool>? Visible { get; init; }
    internal string? PublicUrl { get; init; }
    internal string SkillUrl => PublicUrl ?? $"minirp://skills/minirp.base/{Uri.EscapeDataString(Name)}";
    internal string? ActionUrl { get; init; }
    internal Func<string, FlowSession.Binding>? Flow { get; init; }
    internal JsonObject? HookUrls { get; init; }
    internal string? Documentation { get; init; }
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
    private readonly Action? onActivate = OnActivate;
    private readonly Action<string, JsonObject>? onEvent = OnEvent;

    public string GetDisplayName(string locale) => string.IsNullOrWhiteSpace(displayName)
        ? AgentLanguage.SkillName(Name, locale) : displayName;

    internal static string Binding(string name, string owner) => name + "#" + ReferenceId(owner);
    internal string BindingId => ResourceOwner is null ? Name : Binding(Name, ResourceOwner);

    internal sealed partial class Turn
    {
        internal const string Activate = "activateSkill";
        private const string Management = "skill-management";
        private readonly Dictionary<string, AgentSkill> catalog;
        private readonly Dictionary<(string Skill, string Name), (AgentSkill Owner, JsonObject Definition, SkillBehavior Policy)> toolsBySkill = new();
        private readonly ConcurrentDictionary<string, byte> active = new(StringComparer.Ordinal);
        private readonly HashSet<string> offeredSkills;
        private readonly string locale;

        public Turn(IEnumerable<AgentSkill> skills, IEnumerable<string>? previouslyActive = null,
            string locale = AgentLanguage.Default, bool allowActivation = true)
        {
            this.locale = locale;
            catalog = BuildCatalog(skills);
            if (catalog.ContainsKey(Management) || catalog.ContainsKey(CodeMode.Skill) || catalog.Keys.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Skills must have a name distinct from the runtime management skill.");
            if (!catalog.ContainsKey("library")) catalog.Add("library", DocumentationOnly());
            catalog.Add(CodeMode.Skill, CodeMode.CreateSkill());

            var retained = previouslyActive?.Select(AvailableSkillId).ToHashSet(StringComparer.Ordinal);
            foreach (var skill in catalog.Values)
                if (skill.required || retained?.Contains(skill.Name) == true) active.TryAdd(skill.Name, 0);
            BindOpenUI();
            offeredSkills = ActiveNames.ToHashSet(StringComparer.Ordinal);
            CanActivateSkills = allowActivation;
            IEnumerable<AgentSkill> all = catalog.Values;
            if (CanActivateSkills)
            {
                all = all.Prepend(new AgentSkill(Management,
                    """
                    Discover and activate Skills.
                    - In exec, use await api.Skills.list() for available Skills.
                    - Call activateSkill with {names:[url]} and use the Skill on the next request.
                    - Use api.Skills.inspect(url) for available Actions and Hooks, and api.Skills.open(url) to call them. Detailed guides are in the documentation Library.
                    """, new JsonArray(
                    MiniRP.Core.Tools.Define(Activate, "Enable Skills by URL from api.Skills.list(). Returns summaries and documentation URLs. Use in exec on the next request.",
                        new() { ["names"] = MiniRP.Core.Tools.StringArray() }, "names")), ActivateSkill, Required: true,
                    Instructions: "Use the name from list(). Activation returns description and documentation. Open the documentation AssetURL with await api.Library.openDB(url), read documentation/root or methods by name, and close in finally.")
                    { Behavior = static _ => new(SessionState: true, SkipPacing: true) });
            }
            foreach (var skill in all)
            {
                foreach (var definition in skill.tools)
                {
                    var name = ToolName(definition);
                    if (definition is not JsonObject function || function.GetString("type") != "function" ||
                        string.IsNullOrWhiteSpace(name) || name == Activate && skill.Name != Management ||
                        !toolsBySkill.TryAdd((skill.Name, name), (skill, function, skill.Behavior(name))))
                        throw new ArgumentException("Invalid, duplicate or reserved tool in skill: " + skill.Name);
                }
            }
        }

        internal IEnumerable<string> SavedActivations => ActiveNames.Select(id => catalog[id].BindingId);
        public IEnumerable<string> ActiveNames => catalog.Keys.Where(active.ContainsKey);
        public bool IsActive(string skill) => active.ContainsKey(skill);
        private (string Skill, string Name) Key(string name, string? skill)
        {
            if (skill is not null) return (skill, name);
            var matches = toolsBySkill.Keys.Where(key => key.Name == name).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : ("", name);
        }

        private bool CanUse(string skill) => skill == Management ? CanActivateSkills :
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
        private IEnumerable<AgentSkill> PromptSkills => CanActivateSkills
            ? VisibleSkills.Prepend(toolsBySkill[(Management, Activate)].Owner)
            : VisibleSkills.Where(skill => CanUse(skill.Name));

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
            return summary + " Docs " + skill.ReferenceUrl +
                (skill.important.Length == 0 ? "" : "\n" + skill.important);
        }

        private IEnumerable<AgentSkill> VisibleSkills => catalog.Values.Where(skill => skill.Visible?.Invoke() != false);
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
            var skill = PromptSkills.FirstOrDefault(item => item.SkillUrl == url || item.Name == url);
            if (skill is null || !CanUse(skill.Name))
                throw new UnauthorizedAccessException("Activate the skill before inspecting it.");
            var info = DescribeSkill(skill);
            info["active"] = true;
            if (skill.Name is Management or CodeMode.Skill) return SkillReflection.Inspect(info, [], []);
            return SkillReflection.Inspect(info, skill.tools.Select(CodeMode.DescribeTool), skill.RegisteredHooks);
        }

        public JsonArray Definitions() => new(toolsBySkill.Values.Where(tool => tool.Owner.Name != CodeMode.Skill && offeredSkills.Contains(tool.Owner.Name))
            .Select(tool => tool.Definition.DeepClone()).ToArray());

        internal bool CanActivateSkills { get; }
        internal bool OffersCodeTool(string name, string skill) =>
            skill is not (Management or CodeMode.Skill) && Offers(name, skill);

        internal bool AllowsLibrary => catalog.TryGetValue("library", out var skill) && CanUse(skill.Name);

        internal Task<JsonArray> EmbedText(string text, CancellationToken ct) =>
            catalog.TryGetValue("library", out var skill) && CanUse(skill.Name) && skill.Embed is { } embed
                ? embed(text, ct) : throw new UnauthorizedAccessException("Embedding is unavailable.");

        internal PluginRuntime.AssetContent? LibraryReference(string url)
        {
            var skill = PromptSkills.FirstOrDefault(candidate =>
                CanUse(candidate.Name) && candidate.ReferenceUrl == url);
            if (skill is not null)
                return skill.Reference(member => VisibleSkills.Any(owner => CanUse(owner.Name) &&
                    owner.ResourceOwner == skill.ResourceOwner && owner.DocumentationMemberOwner == member &&
                    owner.ReferenceUrl == url));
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
            Mount is { } files && files.FileLibraryResource is { } open
                ? open(url, ct) : Task.FromResult<AgentLibraryBridge.Resource?>(null);

        internal JsonArray ModelDefinitions()
        {
            var codeTools = new JsonObject();
            foreach (var id in CodeSkillIds)
                codeTools[id] = new JsonArray(catalog[id].tools.Select(tool => (JsonNode?)JsonValue.Create(ToolName(tool))).ToArray());
            var definitions = new JsonArray();
            if (CanActivateSkills) definitions.AddNode(toolsBySkill[(Management, Activate)].Definition.DeepClone());
            definitions.AddNode(CodeMode.Definition(codeTools, CanActivateSkills));
            definitions.AddNode(CodeMode.ResetDefinition());
            return definitions;
        }

        internal FlowSession.Binding ResolveFlow(string url)
        {
            foreach (var id in CodeSkillIds)
            {
                var skill = catalog[id];
                if (!CanUse(id)) continue;
                if (skill.Flow is not null && skill.HookUrls?.Any(pair => JsonValues.GetText(pair.Value) == url) == true)
                    return skill.Flow(url);
            }
            throw new UnauthorizedAccessException("Activate an authorized Skill for this Hook.");
        }

        internal JsonObject CodeSkills()
        {
            var result = new JsonObject { [CodeMode.Skill] = DescribeSkill(catalog[CodeMode.Skill]) };
            if (CanActivateSkills) result[Management] = SkillReference(toolsBySkill[(Management, Activate)].Owner);
            foreach (var id in CodeSkillIds)
            {
                var skill = catalog[id];
                var stub = DescribeSkill(skill);
                if (skill.ResourceOwner is not null) stub["binding"] = skill.BindingId;
                stub["methods"] = new JsonArray(skill.tools.Select(tool => (JsonNode)new JsonObject { ["name"] = ToolName(tool) }).ToArray());
                if (skill.HookUrls is { Count: > 0 }) stub["hooks"] = skill.HookUrls.DeepClone();
                result[id] = stub;
            }
            return result;
        }

        private JsonObject Summary(AgentSkill skill) => new()
        {
            ["name"] = skill.Name, ["url"] = skill.SkillUrl, ["displayName"] = skill.GetDisplayName(locale), ["description"] = skill.description
        };

        private JsonObject SkillReference(AgentSkill skill)
        {
            var info = Summary(skill);
            info["documentation"] = skill.ReferenceUrl;
            if (skill.important.Length > 0) info["important"] = skill.important;
            return info;
        }

        private JsonObject DescribeSkill(AgentSkill skill)
        {
            var info = SkillReference(skill);
            if (skill.Name is Management or CodeMode.Skill)
            {
                info["tools"] = new JsonArray(skill.tools.Select(CodeMode.DescribeTool).ToArray());
                return info;
            }
            if (skill.Symbol is not null) info["symbol"] = skill.Symbol;
            info["callable"] = skill.ActionUrl is not null || skill.tools.Count > 0;
            if (skill.OpenStateLibrary is not null) info["stateLibrary"] = skill.ResourceUrl("state");
            if (skill.OpenCatalog is not null) info["catalog"] = skill.ResourceUrl("catalog");
            if (skill.CardIds is not null) info["cards"] = skill.CardIds.DeepClone();
            if (skill.ActionUrl is not null) info["service"] = skill.ActionUrl;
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

        internal Task<JsonObject?> RipgrepFile(JsonObject args, bool replace, CancellationToken ct) =>
            Mount is { } files && files.FileRipgrep is { } operation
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
                    $"Call activateSkill with '{key.Skill}' before using its tools in a new exec call.");
            ToolArguments.Validate(args, tool.Definition.GetObject("function").GetObject("parameters"));
            var owner = tool.Owner;
            owner.onEvent?.Invoke("tool.started", new() { ["name"] = "tool.started", ["tool"] = name, ["arguments"] = args.DeepClone() });
            var result = await owner.execute(name, args, ct);
            owner.onEvent?.Invoke("tool.finished", new() { ["name"] = "tool.finished", ["tool"] = name, ["result"] = JsonValues.Clone(result) });
            return result;
        }

        private string AvailableSkillId(string id)
        {
            // Neither a URL nor a legacy slug proves which signer owned a plugin Skill.
            // Restore only exact bindings. The aliases below migrate host-owned Skills.
            if (catalog.TryGetValue(id, out var direct)) return direct.BindingId == id ? id : "";
            if (id.Contains('#')) return catalog.Values.FirstOrDefault(skill => skill.BindingId == id)?.Name ?? "";
            return id switch
            {
                "web-research" or "research" or "direct-research" => catalog.ContainsKey("search-full") ? "search-full" : catalog.ContainsKey("Search") ? "Search" : "search",
                "search" when catalog.ContainsKey("Search") => "Search",
                "plugin-docs" or "preset-docs" or "base-plugin-docs" or "base-preset-docs" when catalog.ContainsKey("library") => "library",
                _ => BuiltInSkillIds.Current(id)
            };
        }

        private Task<JsonNode?> ActivateSkill(string _, JsonObject args, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var names = args.GetArray("names");
            if (names.Count == 0) throw new ArgumentException("Supply one or more skill IDs in names.");
            var selected = new List<AgentSkill>();
            foreach (var name in names)
            {
                var id = JsonValues.GetText(name);
                var skill = catalog.GetValueOrDefault(id) ?? VisibleSkills.FirstOrDefault(item => item.SkillUrl == id);
                if (skill is null || skill.Visible?.Invoke() == false)
                    throw new ToolFailure($"Skill '{id}' is unavailable in this session.", "skill_unavailable", "availability",
                        "Use the exact IDs from the available skills.", new() { ["available_skills"] =
                            new JsonArray(VisibleSkills.Select(item => (JsonNode?)JsonValue.Create(item.Name)).ToArray()) });
                if (!selected.Contains(skill)) selected.Add(skill);
            }
            var activated = new JsonArray();
            foreach (var skill in selected)
            {
                if (active.TryAdd(skill.Name, 0)) skill.onActivate?.Invoke();
                activated.AddNode(SkillReference(skill));
            }
            return Task.FromResult<JsonNode?>(new JsonObject { ["skills"] = activated });
        }

        public void Broadcast(string name, JsonObject data)
        {
            foreach (var skill in ActiveNames.Select(key => catalog[key]))
                skill.onEvent?.Invoke(name, (JsonObject)data.DeepClone());
        }

        private static string ToolName(JsonNode? tool) => tool.GetObject("function").GetString("name");
    }
}
