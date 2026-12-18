using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSkill
{
    internal bool IsLibrary { get; init; }
    private const string LibraryBulletin = """

        - Use api.Storage.listLibraries() to find authorized Libraries and query scopes. Pass the AssetURL from api.Storage.getLibrary(kind, scope) to api.Library.read(url) or api.Library.transform(url).
        - Prefer Explicit Resource Management: use await using scope = await api.Library.read(url) or await using edit = await api.Library.transform(url). Read individual records with await scope.get(store,key). Call await edit.finish() only after every intended edit succeeds. Leaving the scope releases resources and rolls back unfinished edits.
        - Use api.Library.read for documentation Libraries. Read documentation/root for the guide and methods by name. Search large Libraries with api.Ripgrep.search({asset:url,pattern}).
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
                var target = skill.Behavior(name).Communication || skill.Name == "Communications"
                    ? "Communications" : skill.Name;
                Project(target).Add(skill, name, definition!.AsObject());
            }
        }
        foreach (var (key, group) in projections) catalog.Add(key, group.Build());
        return catalog;
    }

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
            if (id == AgentLibrary.Name) description += LibraryBulletin;
            return new(id, description, methods, (name, args, ct) => owners[name].execute(name, args, ct),
                Required: communications || sources.Any(s => s.required), Instructions: instructions)
            {
                IsLibrary = id == AgentLibrary.Name,
                PublicUrl = sources.Select(skill => skill.PublicUrl).FirstOrDefault(url => url is not null) ??
                    (communications ? PluginRuntime.NativeSkillUrl(id) : null),
                DataLibrary = sources.Select(s => s.DataLibrary).SingleOrDefault(method => method is not null),
                Embed = sources.Select(s => s.Embed).SingleOrDefault(method => method is not null),
                Behavior = name => owners[name].Behavior(name),
                ObserveArguments = (name, args) => owners[name].ObserveArguments?.Invoke(name, args),
                PresentTool = (name, phase, text, plain) => owners[name].PresentTool?.Invoke(name, phase, text, plain),
                PluginToolSource = name => owners[name].PluginToolSource?.Invoke(name)
            };
        }
    }
}
