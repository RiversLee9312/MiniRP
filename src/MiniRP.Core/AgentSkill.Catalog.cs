using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSkill
{
    internal bool IsLibrary { get; init; }
    private const string LibraryBulletin = """

        - api.Storage.getLibrary(kind) returns an AssetURL, not a database. Use const db=await api.Library.openDB(url) and close with await db.close() in finally.
        - Use await db.get(store,key) for one record. For related writes use db.transaction(stores,"readwrite"), write through tx.objectStore(store) and await tx.done. No transaction callback.
        - Respect read-only views. Search large Libraries with api.Ripgrep.search({asset:url,pattern}) before reading records.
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
            if (skill.IsLibrary)
                Project("library").Include(skill);
            else if (skill.PluginToolSource is null && skill.Name is "communications" or "Communications")
                Project("Communications").Include(skill);
            else if (skill.PluginToolSource is null && skill.Name is "ensemble-chats" or "EnsembleChats")
                Project(skill.Name).Include(skill);
            else
            {
                catalog.Add(skill.Name, skill);
                continue;
            }
            foreach (var definition in skill.tools)
            {
                var name = definition.GetObject("function").GetString("name");
                var target = skill.Behavior(name).Communication || skill.Name is "communications" or "Communications"
                    ? "Communications" : skill.Name;
                Project(target).Add(skill, name, definition!.AsObject());
            }
        }
        foreach (var (key, group) in projections) catalog.Add(key, group.Build());
        return catalog;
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
            if (id == "library") description += LibraryBulletin;
            return new(id, description, methods, (name, args, ct) => owners[name].execute(name, args, ct),
                Required: communications || sources.Any(s => s.required), Instructions: instructions)
            {
                IsLibrary = id == "library",
                WatchKey = sources.Select(s => s.WatchKey).SingleOrDefault(method => method is not null),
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
