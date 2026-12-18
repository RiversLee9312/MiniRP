using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PresetResearch(Workspace workspace, MemoryDb db, Action? wakeFlows = null)
{
    internal const string StateKey = "_context/preset-research";
    private const string Observation = "_observation";

    private static LibraryChangeFeed Feed(JsonObject state)
    {
        var observation = state.GetObject(Observation);
        return LibraryChangeFeed.Read(observation.GetString("epoch"), observation["events"]);
    }

    internal LibraryChangeFeed ReadObservation()
    {
        var state = Read();
        if (state.ContainsKey(Observation)) return Feed(state);
        db.UpdateInternal(StateKey, saved =>
        {
            state = JsonValues.ParseObject(saved ?? "{}");
            if (state.ContainsKey(Observation)) return null;
            state[Observation] = new JsonObject { ["epoch"] = WorkspaceIds.New(), ["events"] = new JsonArray() };
            return JsonValues.Serialize(state);
        });
        return Feed(state);
    }

    internal bool CanObserve => db.Path != ":memory:";
    internal string ObservationPath => db.Path + ".preset-research";

    internal JsonObject Read()
    {
        var state = JsonValues.ParseObject(db.Get(StateKey) ?? "{}");
        if (!ResearchAssets.HasLegacyReferences(state)) return state;
        db.UpdateInternal(StateKey, saved =>
        {
            state = JsonValues.ParseObject(saved ?? "{}");
            if (!ResearchAssets.HasLegacyReferences(state)) return null;
            ResearchAssets.MigrateReferences(state);
            return JsonValues.Serialize(state);
        });
        return state;
    }

    internal void Update(Func<JsonObject, JsonObject> apply)
    {
        string? revision = null;
        db.UpdateInternal(StateKey, saved =>
        {
            var before = JsonValues.ParseObject(saved ?? "{}");
            var next = apply((JsonObject)before.DeepClone());
            if (new[] { "pages", "search_cache", ResearchAssets.Index }.All(key =>
                JsonNode.DeepEquals(before.GetObject(key), next.GetObject(key)))) return null;
            if (ResearchAssets.CacheChanged(before, next))
            {
                var feed = before.ContainsKey(Observation) ? Feed(before) : new LibraryChangeFeed(WorkspaceIds.New(), []);
                revision = WorkspaceIds.New();
                next[Observation] = new JsonObject { ["epoch"] = feed.Epoch, ["events"] = feed.Append(revision) };
            }
            else if (before[Observation] is { } previous) next[Observation] = previous.DeepClone();
            return JsonValues.Serialize(next);
        });
        if (revision is not null && CanObserve)
        {
            LibraryChanges.Publish(ObservationPath, revision);
            wakeFlows?.Invoke();
        }
    }

    internal void Set(string collection, string key, JsonNode value) => Update(state =>
    {
        if (state[collection] is not JsonObject entries)
            state[collection] = entries = new();
        entries[key] = value.DeepClone();
        return state;
    });

    internal ResearchAssets Assets() => new(workspace, new(), this);

    internal Task<JsonObject> Run(AgentSession session, PageSource source, Func<Task<JsonObject>> run) =>
        SearchAgent.InResearch(session, new SearchTurn("direct", "", workspace, session, Read(), this), source, run);
}
