using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Only pre-migration clients wrote edits under a pending run. Never use a turn
// record as the destination for a new edit. Keep the original after migration.
internal static class LegacyTurnEdits
{
    internal static JsonObject? Read(AgentSession session, JsonObject current)
    {
        if (InteractiveRun.Read(session) is not { } run ||
            session.Db.Get(InteractiveRun.Pending + "/stage/" + run.Id) is not { } json) return null;
        JsonObject? record;
        try
        {
            record = StrictJson.Parse(json) as JsonObject;
        }
        catch (JsonException) { record = null; }
        if (record?["initial"] is JsonObject before && record["staged"] is JsonObject after)
            return Rebase(current, before, after);

        // A broken edit must not make every subsequent attempt to open the
        // editor fail. Keep the raw payload, pending run and inbox intact.
        Archive(session.Db, run.Id, json);
        return null;
    }

    internal static void PreserveOriginal(AgentSession session)
    {
        if (InteractiveRun.Read(session) is not { } run) return;
        var key = InteractiveRun.Pending + "/stage/" + run.Id;
        if (session.Db.Get(key) is { } source) Archive(session.Db, run.Id, source);
    }

    private static void Archive(MemoryDb db, string id, string source)
    {
        var archive = AgentRun.Prefix + "legacy-stages/" + id;
        if (db.Get(archive) is { } prior && prior != source) archive += "/" + WorkspaceIds.New();
        db.WriteInternal((archive, source), (InteractiveRun.Pending + "/stage/" + id, null));
    }

    internal static JsonObject Rebase(JsonObject current, JsonObject initial, JsonObject staged)
    {
        var result = (JsonObject)current.DeepClone();
        Apply(result, initial, staged);
        static void Apply(JsonObject target, JsonObject before, JsonObject after)
        {
            // A paused edit can outlive unrelated changes to the same document.
            // Apply changed object members only. Arrays and scalars are single values.
            foreach (var key in before.Select(item => item.Key).Union(after.Select(item => item.Key)))
            {
                var existed = before.TryGetPropertyValue(key, out var previous);
                if (!after.TryGetPropertyValue(key, out var next))
                    target.Remove(key);
                else if (existed && JsonNode.DeepEquals(previous, next))
                    continue;
                else if (previous is JsonObject initialObject && next is JsonObject editedObject && target[key] is JsonObject live)
                    Apply(live, initialObject, editedObject);
                else
                    target[key] = JsonValues.Clone(next);
            }
        }
        return result;
    }
}
