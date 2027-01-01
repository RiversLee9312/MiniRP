using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSkill
{
    internal bool IsLibrary { get; init; }
    private const string LibraryBulletin = """

        - For room evidence, look up specific gaps in the authorized knowledge entries, history messages or attachments. Use api.Storage.listLibraries() for the available kind, scope and modes. Pass kind and scope to api.Storage.getLibraryAssetURL(kind, scope). Pass {} for an unparameterized Library.
        - Open with await using scope = await api.Library.read(url) or await using edit = await api.Library.modify(url). Inspect scope.schema() for definitions and access. Read a record with (await Selector.where(Selector.key().eq(key)).select(scope.tables[table]).result())[0]. finish() or scope exit commits successful changes. To discard an edit before scope exit, await edit.cancel().
        - Read a Skill Library with api.Library.read. Start at metadata/root. Look up actions and hooks by name and exportedTypes and importedTypes by their full package.Skill.Type identifiers. If a guide is linked, open guide.library and read guide.table by id. Search large Libraries with api.Ripgrep.search({asset:url,pattern}).
        - Flow notifications carry only locator IDs, sources and revisions or statuses. Read the complete authorized original value from api.Storage.getLibraryAssetURL("flows", {}) with api.Library.read: use Selector.where(Selector.key().eq(id)).select(scope.tables.values).result() or the notifications table. Do not expect payloads in Inbox notifications.
        """;

    // Each projected endpoint keeps its original implementation and policy. In
    // particular, the model cannot redirect a method by naming it like a room action.
    private static Dictionary<string, AgentSkill> BuildCatalog(IEnumerable<AgentSkill> skills)
    {
        var catalog = new Dictionary<string, AgentSkill>(StringComparer.Ordinal);
        var projections = new Dictionary<string, Projection>(StringComparer.Ordinal);
        Projection Project(string id)
        {
            if (!projections.TryGetValue(id, out var group)) projections.Add(id, group = new(id));
            return group;
        }
        foreach (var skill in skills)
        {
            skill.ValidateRegistration();
            if (skill.IsLibrary)
                Project(AgentLibrary.Name).Include(skill);
            else if (skill.PluginToolSource is null && skill.Name == "Communications")
                Project("Communications").Include(skill);
            else if (skill.PluginToolSource is null && skill.Name == "EnsembleChats")
                Project(skill.Name).Include(skill);
            else
            {
                catalog.Add(skill.Name, skill);
                continue;
            }
            foreach (var definition in skill.tools)
            {
                var name = definition.GetObject("function").GetString("name");
                var target = ProjectedOwnerName(skill.Name, skill.Behavior(name).Communication);
                Project(target).Add(skill, name, definition!.AsObject());
            }
        }
        foreach (var (key, group) in projections) catalog.Add(key, group.Build());
        return catalog;
    }

    internal static string ProjectedOwnerName(string skill, bool communication) =>
        skill is "Communications" or "EnsembleChats" && communication ? "Communications" : skill;

    private void ValidateRegistration()
    {
        var symbol = Symbol ?? Name;
        if (!SkillNaming.Skill(symbol) || Name != symbol &&
            (PublicUrl != Name || PluginUrls.Route(Name, "skills").Length == 0 ||
                !Name.EndsWith("/" + symbol, StringComparison.Ordinal)))
            throw new ArgumentException("A registered Skill requires a PascalCase name and a matching qualified identity.");

        var members = new HashSet<string>(StringComparer.Ordinal);
        var names = tools.Select(tool => tool.GetObject("function").GetString("name"))
            .Concat(Streams.Select(stream => stream.Name))
            .Concat(HookUrls?.Select(hook => hook.Key) ?? []);
        foreach (var name in names)
            if (!SkillNaming.Member(name) || !members.Add(name))
                throw new ArgumentException($"Skill '{symbol}' has an invalid or conflicting Action or Hook: '{name}'.");
        if (RegisteredHooks.Count() != (HookUrls?.Count ?? 0))
            throw new ArgumentException($"Skill '{symbol}' has a Hook without a registered state contract.");
    }

    private sealed class Projection(string id)
    {
        private readonly Dictionary<string, AgentSkill> owners = new(StringComparer.Ordinal);
        private readonly List<AgentSkill> sources = [];
        private readonly JsonArray methods = new();

        internal void Include(AgentSkill source) => sources.Add(source);
        internal void Add(AgentSkill owner, string method, JsonObject definition)
        {
            owners.Add(method, owner);
            methods.AddNode(definition.DeepClone());
        }

        internal AgentSkill Build()
        {
            var communications = id == "Communications";
            var description = communications ? "Send messages and manage notifications and ongoing tool calls."
                : string.Join(" ", sources.Select(s => s.description));
            var instructions = string.Join("\n", sources.Select(s => s.instructions).Where(text => text.Length != 0));
            var important = string.Join("\n", sources.Select(s => s.important).Where(text => text.Length != 0));
            if (id == AgentLibrary.Name) description += LibraryBulletin;
            var hooks = sources.SelectMany(source => source.RegisteredHooks).ToArray();
            var hookOwners = sources.SelectMany(source => source.RegisteredHooks.Select(hook => (Url: hook.GetString("url"), Source: source)))
                .ToDictionary(entry => entry.Url, entry => entry.Source, StringComparer.Ordinal);
            return new(id, description, methods, (name, args, ct) => owners[name].execute(name, args, ct),
                Required: communications || sources.Any(s => s.required), Instructions: instructions, Important: important)
            {
                IsLibrary = id == AgentLibrary.Name,
                PublicUrl = sources.Select(skill => skill.PublicUrl).FirstOrDefault(url => url is not null) ??
                    (id != AgentLibrary.Name ? PluginRuntime.NativeSkillUrl(id) : null),
                Streams = sources.SelectMany(source => source.Streams).ToArray(),
                HookReferences = hooks,
                HookUrls = new SkillReflection.Members([], hooks).HookBindings(),
                Flow = url => hookOwners.TryGetValue(url, out var owner) && owner.Visible?.Invoke() != false && owner.Flow is { } flow
                    ? flow(url) : throw new UnauthorizedAccessException("The Hook is unavailable."),
                DataLibrary = sources.Select(s => s.DataLibrary).SingleOrDefault(method => method is not null),
                DataLibraryDirectory = sources.Select(s => s.DataLibraryDirectory).SingleOrDefault(method => method is not null),
                Embed = sources.Select(s => s.Embed).SingleOrDefault(method => method is not null),
                Behavior = name => owners[name].Behavior(name),
                ObserveArguments = (name, args) => owners[name].ObserveArguments?.Invoke(name, args),
                PresentTool = (name, phase, text, plain) => owners[name].PresentTool?.Invoke(name, phase, text, plain),
                PluginToolSource = name => owners[name].PluginToolSource?.Invoke(name)
            };
        }
    }
}
