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
        new("communications", "Send messages to your delegating agent.", new(EnsembleConversation.SendMessageTool()),
            (_, args, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (args.GetString("to") != initiator) throw new UnauthorizedAccessException("Choose your delegating agent.");
                return Task.FromResult<JsonNode?>(Engine.DeliverAgentMessage(sender, initiator, EnsembleConversation.Text(args), deliver));
            }, Required: true, Instructions: $"Your delegating agent's address is {initiator}.");

    // Room adapters retain the identity, membership and pacing checks for their endpoints.
    // The model sees one required communications skill, including its session-local controls.
    private static IEnumerable<AgentSkill> BindCommunications(IEnumerable<AgentSkill> skills)
    {
        var routes = new Dictionary<string, AgentSkill>(StringComparer.Ordinal);
        var definitions = new JsonArray();
        var guidance = new List<string>();
        foreach (var skill in skills)
        {
            if (skill.Name is not ("communications" or "ensemble-chats") || skill.PluginToolSource is not null)
            {
                yield return skill;
                continue;
            }
            var remaining = new JsonArray();
            foreach (var definition in skill.tools)
            {
                var name = definition.GetObject("function").GetString("name");
                if (skill.Name == "communications" || name is "send_message" or "chat_send")
                {
                    routes.Add(name, skill);
                    definitions.AddNode(definition!.DeepClone());
                }
                else remaining.AddNode(definition!.DeepClone());
            }
            if (skill.Name == "communications") guidance.Add(skill.instructions);
            else yield return new(skill.Name, skill.description, remaining, skill.execute, skill.required, skill.instructions);
        }
        if (routes.Count > 0)
            yield return new("communications", "Send messages and manage notifications and ongoing tool calls.", definitions,
                (name, args, token) => routes[name].execute(name, args, token), Required: true,
                Instructions: string.Join("\n", guidance.Where(value => value.Length > 0)))
            {
                ObserveArguments = (name, args) => routes[name].ObserveArguments?.Invoke(name, args)
            };
    }
    public string Name { get; } = Name;
    internal static readonly AgentSkill SubagentTask = new("subagent-task", "Complete the delegated task.", new(),
        (_, _, _) => throw new InvalidOperationException(), Required: true);
    internal string? ActionUrl { get; init; }
    internal IReadOnlySet<string>? RpcMethods { get; init; }
    internal Func<string, FlowSession.Binding>? Flow { get; init; }
    internal JsonObject? HookUrls { get; init; }
    internal string? Documentation { get; init; }
    internal bool UsesSessionState { get; init; }
    internal Func<JsonObject, CancellationToken, Task<JsonObject?>>? FileLibrary { get; init; }
    internal Action<string, JsonObject>? ObserveArguments { get; init; }
    internal Func<string, string, string, bool, ToolPresentation?>? PresentTool { get; init; }
    internal Func<string, JsonObject?>? PluginToolSource { get; init; }
    private readonly string displayName = DisplayName;
    private readonly string description = Description;
    private readonly string instructions = Instructions;
    private readonly bool referenceOnly = Name == "library" &&
        !Tools.Any(method => method.GetObject("function").GetString("name") == "transaction");
    private readonly JsonArray tools = Methods(Name, Tools);

    private static JsonArray Methods(string name, JsonArray methods)
    {
        var copy = (JsonArray)methods.DeepClone();
        if (name == "library" && !copy.Any(method => method.GetObject("function").GetString("name") == "transaction"))
            copy.AddNode(ReferenceTransaction());
        return copy;
    }
    private readonly bool required = Required;
    private readonly Func<string, JsonObject, CancellationToken, Task<JsonNode?>> execute = Execute;
    private readonly Action? onActivate = OnActivate;
    private readonly Action<string, JsonObject>? onEvent = OnEvent;

    public string GetDisplayName(string locale) => string.IsNullOrWhiteSpace(displayName)
        ? AgentLanguage.SkillName(Name, locale) : displayName;

    internal sealed class Turn
    {
        internal const string Activate = "activate_skill";
        private const string Management = "skill-management";
        private readonly Dictionary<string, AgentSkill> catalog;
        private readonly Dictionary<(string Skill, string Name), (AgentSkill Owner, JsonObject Definition)> toolsBySkill = new();
        private readonly ConcurrentDictionary<string, byte> active = new(StringComparer.Ordinal);
        private readonly HashSet<string> offeredSkills;
        private readonly string locale;

        public Turn(IEnumerable<AgentSkill> skills, IEnumerable<string>? previouslyActive = null,
            string locale = AgentLanguage.Default, bool allowActivation = true)
        {
            this.locale = locale;
            catalog = BindCommunications(BindLibrary(skills)).ToDictionary(skill => skill.Name, StringComparer.Ordinal);
            if (catalog.ContainsKey(Management) || catalog.ContainsKey(CodeMode.Skill) || catalog.Keys.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Skills must have a name distinct from the runtime management skill.");
            if (!catalog.ContainsKey("library")) catalog.Add("library", DocumentationOnly());
            catalog.Add(CodeMode.Skill, CodeMode.CreateSkill());

            var retained = previouslyActive?.Select(AvailableSkillId).ToHashSet(StringComparer.Ordinal);
            foreach (var skill in catalog.Values)
                if (skill.required || retained?.Contains(skill.Name) == true) active.TryAdd(skill.Name, 0);
            offeredSkills = ActiveNames.ToHashSet(StringComparer.Ordinal);
            CanActivateSkills = allowActivation;
            IEnumerable<AgentSkill> all = catalog.Values;
            if (CanActivateSkills)
            {
                all = all.Prepend(new AgentSkill(Management, "Load a session skill.", new JsonArray(
                    MiniRP.Core.Tools.Define(Activate, "Load one or more Skills and read their instructions. Pass the exact IDs from the system prompt. Use their functions in exec on the next request.",
                        new() { ["names"] = MiniRP.Core.Tools.StringArray() }, "names")), ActivateSkill, Required: true)
                    { UsesSessionState = true });
            }
            foreach (var skill in all)
            {
                foreach (var definition in skill.tools)
                {
                    var name = ToolName(definition);
                    if (definition is not JsonObject function || function.GetString("type") != "function" ||
                        string.IsNullOrWhiteSpace(name) || name == Activate && skill.Name != Management ||
                        !toolsBySkill.TryAdd((skill.Name, name), (skill, function)))
                        throw new ArgumentException("Invalid, duplicate or reserved tool in skill: " + skill.Name);
                }
            }
        }

        public IEnumerable<string> ActiveNames => catalog.Keys.Where(active.ContainsKey);
        public bool IsActive(string skill) => active.ContainsKey(skill);
        private (string Skill, string Name) Key(string name, string? skill)
        {
            if (skill is not null) return (skill, name);
            var matches = toolsBySkill.Keys.Where(key => key.Name == name).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : ("", name);
        }

        private bool CanUse(string skill) => skill == Management ? CanActivateSkills : offeredSkills.Contains(skill);
        public bool UsesSessionState(string tool, string? skill = null) => toolsBySkill.GetValueOrDefault(Key(tool, skill)).Owner?.UsesSessionState == true;
        public bool Offers(string tool, string? skill = null)
        {
            var key = Key(tool, skill);
            return CanUse(key.Skill) && toolsBySkill.ContainsKey(key);
        }
        public string? OwnerOf(string tool, string? skill = null) => toolsBySkill.GetValueOrDefault(Key(tool, skill)).Owner?.Name;

        public JsonObject InstructionSections() => new(catalog.Values.Select(skill =>
            new KeyValuePair<string, JsonNode?>(skill.Name, JsonValue.Create(SkillDescription(skill) +
                (active.ContainsKey(skill.Name) ? " [active]" : " [available]")))));

        public string Prompt => "\n" + CodeMode.Instructions + "\nAvailable skills (use activate_skill with exact IDs in names):\n" +
            string.Join("\n", catalog.Values.Select(skill => $"- {skill.Name}: {SkillDescription(skill)}"));

        private string SkillDescription(AgentSkill skill)
        {
            var title = skill.GetDisplayName(locale);
            var summary = title == skill.Name ? skill.description : title + " — " + skill.description;
            if (skill.Name == CodeMode.Skill) return summary;
            return summary + " Docs " + skill.ReferenceUrl +
                (skill.important.Length == 0 ? "" : "\n" + skill.important);
        }

        private IEnumerable<string> CodeSkillIds => catalog.Keys.Where(id => id != CodeMode.Skill && offeredSkills.Contains(id));

        public JsonArray Definitions() => new(toolsBySkill.Values.Where(tool => tool.Owner.Name != CodeMode.Skill && offeredSkills.Contains(tool.Owner.Name))
            .Select(tool => tool.Definition.DeepClone()).ToArray());

        internal bool CanActivateSkills { get; }
        internal bool IsRpcMethod(string? skill, string method) =>
            skill is not null && catalog.TryGetValue(skill, out var owner) && owner.RpcMethods?.Contains(method) == true;

        internal bool OffersCodeTool(string name, string skill) =>
            skill is not (Management or CodeMode.Skill) && Offers(name, skill);

        internal JsonArray ModelDefinitions()
        {
            var codeTools = new JsonObject();
            foreach (var id in CodeSkillIds)
                codeTools[id] = new JsonArray(catalog[id].tools.Select(tool => (JsonNode?)JsonValue.Create(ToolName(tool))).ToArray());
            var definitions = new JsonArray();
            if (CanActivateSkills) definitions.AddNode(toolsBySkill[(Management, Activate)].Definition.DeepClone());
            definitions.AddNode(CodeMode.Definition(codeTools, CanActivateSkills));
            return definitions;
        }

        internal FlowSession.Binding ResolveFlow(string url)
        {
            foreach (var id in CodeSkillIds)
            {
                var skill = catalog[id];
                if (skill.Flow is not null && skill.HookUrls?.Any(pair => JsonValues.GetText(pair.Value) == url) == true)
                    return skill.Flow(url);
            }
            throw new UnauthorizedAccessException("Activate an authorized Skill for this Hook.");
        }

        internal JsonObject CodeSkills()
        {
            var result = new JsonObject { [CodeMode.Skill] = DescribeSkill(catalog[CodeMode.Skill]) };
            foreach (var id in CodeSkillIds)
            {
                var skill = catalog[id];
                var stub = DescribeSkill(skill);
                stub["methods"] = new JsonArray(skill.tools.Select(tool => (JsonNode)new JsonObject { ["name"] = ToolName(tool) }).ToArray());
                if (skill.HookUrls is { Count: > 0 }) stub["hooks"] = skill.HookUrls.DeepClone();
                result[id] = stub;
            }
            return result;
        }

        private JsonObject DescribeSkill(AgentSkill skill)
        {
            var info = new JsonObject
            {
                ["name"] = skill.Name, ["display_name"] = skill.GetDisplayName(locale), ["description"] = skill.description
            };
            if (skill.Name is Management or CodeMode.Skill)
            {
                info["instructions"] = skill.instructions;
                info["tools"] = new JsonArray(skill.tools.Select(CodeMode.DescribeTool).ToArray());
                return info;
            }
            info["documentation"] = skill.ReferenceUrl;
            if (skill.important.Length > 0) info["important"] = skill.important;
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

        public async Task<JsonNode?> Invoke(string name, JsonObject args, CancellationToken ct, string? skill = null)
        {
            ct.ThrowIfCancellationRequested();
            var key = Key(name, skill);
            if (!toolsBySkill.TryGetValue(key, out var tool))
                throw new ToolFailure("This tool is unavailable for the requested skill.", "tool_unavailable", "availability",
                    "Use inspect_skill to verify the active skill and tool name.");
            if (!CanUse(key.Skill))
                throw new ToolFailure("This skill is inactive.", "skill_inactive", "availability",
                    $"Call activate_skill with '{key.Skill}' before using its tools in a new exec call.");
            ToolArguments.Validate(args, tool.Definition.GetObject("function").GetObject("parameters"));
            var owner = tool.Owner;
            if (owner.Name == "library" && name == "transaction")
            {
                var url = args.GetString("url");
                var documented = catalog.Values.FirstOrDefault(candidate =>
                    candidate.Name != CodeMode.Skill && CanUse(candidate.Name) && candidate.ReferenceUrl == url);
                if (documented is not null)
                {
                    ct.ThrowIfCancellationRequested();
                    return await LibraryDb.Batch(documented.Reference(), args, null, ct);
                }
                if (catalog.TryGetValue("containerFS", out var files) && CanUse(files.Name) &&
                    files.FileLibrary is { } transaction && await transaction(args, ct) is { } resultFromFile)
                    return resultFromFile;
                if (owner.referenceOnly || url.StartsWith(ReferencePrefix, StringComparison.Ordinal))
                    throw new UnauthorizedAccessException("Activate this Skill before reading its documentation.");
            }
            owner.onEvent?.Invoke("tool.started", new() { ["name"] = "tool.started", ["tool"] = name, ["arguments"] = args.DeepClone() });
            var result = await owner.execute(name, args, ct);
            owner.onEvent?.Invoke("tool.finished", new() { ["name"] = "tool.finished", ["tool"] = name, ["result"] = JsonValues.Clone(result) });
            return result;
        }

        private string AvailableSkillId(string id)
        {
            if (catalog.ContainsKey(id)) return id;
            return id switch
            {
                "web-research" or "research" or "direct-research" => catalog.ContainsKey("search-full") ? "search-full" : "search",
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
                if (!catalog.TryGetValue(AvailableSkillId(id), out var skill))
                    throw new ToolFailure($"Skill '{id}' is unavailable in this session.", "skill_unavailable", "availability",
                        "Use the exact IDs from the available skills.", new() { ["available_skills"] =
                            new JsonArray(catalog.Keys.Select(name => (JsonNode?)JsonValue.Create(name)).ToArray()) });
                if (!selected.Contains(skill)) selected.Add(skill);
            }
            var activated = new JsonArray();
            foreach (var skill in selected)
            {
                if (active.TryAdd(skill.Name, 0)) skill.onActivate?.Invoke();
                activated.AddNode(DescribeSkill(skill));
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
