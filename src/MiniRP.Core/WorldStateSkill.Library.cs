using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorldStateSkill
{
    private Task<AgentLibraryBridge.Resource?> DataLibrary(string kind, JsonObject scope, CancellationToken ct)
    {
        if (kind == "facts" && !titleOnly) return Task.FromResult<AgentLibraryBridge.Resource?>(FactsLibrary(scope, ct));
        if (kind != "world") return Task.FromResult<AgentLibraryBridge.Resource?>(null);
        if (scope.Count != 0) throw new ArgumentException("World Library is limited to the current room.");
        var preset = world.PresetId; var room = world.ChatId;
        void Authorize(bool write)
        {
            if (world.PresetId != preset || world.ChatId != room) throw new InvalidOperationException("The room changed.");
        }
        JsonObject Snapshot()
        {
            lock (world.RoomGate)
            {
                Authorize(false);
                var value = titleOnly ? new JsonObject { ["title"] = world.RoomInfo.GetString("name") } : Inspect(world.State);
                if (!titleOnly && !world.AgenticSearch) value["chat_search_guidance"] = world.State.GetString("chat_search_guidance");
                value["replace_manual"] = false;
                return value;
            }
        }
        var original = Snapshot();
        async Task<JsonObject> Apply(JsonObject value, bool dryRun, CancellationToken token)
        {
            var allowed = (JsonObject)value.DeepClone();
            foreach (var field in new[] { "phase", "sim_date", "title", "replace_manual", "chat_search_guidance" })
                if (original.ContainsKey(field)) allowed[field] = JsonValues.Clone(original[field]);
            if (!JsonNode.DeepEquals(original, allowed)) throw new UnauthorizedAccessException("Only world phase, date, title, and search guidance may be changed.");
            var titleChanged = value.GetString("title") != original.GetString("title");
            var phaseChanged = value.GetString("phase") != original.GetString("phase");
            var dateChanged = value.GetString("sim_date") != original.GetString("sim_date");
            var guidanceChanged = value.GetString("chat_search_guidance") != original.GetString("chat_search_guidance");
            if (titleOnly && (phaseChanged || dateChanged || guidanceChanged))
                throw new UnauthorizedAccessException("Only the room title may be changed during title generation.");
            if (titleChanged && (phaseChanged || dateChanged || guidanceChanged))
                throw new InvalidOperationException("Save a room title separately from world state changes.");
            Task<JsonNode?>? titleTask = null;
            lock (world.RoomGate)
            {
                token.ThrowIfCancellationRequested(); Authorize(true);
                if (!JsonNode.DeepEquals(original, Snapshot())) throw new InvalidOperationException("The world changed. Open a fresh Library.");
                if (phaseChanged || dateChanged || guidanceChanged)
                {
                    var state = (JsonObject)world.State.DeepClone();
                    if (phaseChanged) state["phase"] = Required(value, "phase");
                    if (dateChanged) SetDate(state, new JsonObject { ["date"] = value.GetString("sim_date") });
                    if (guidanceChanged)
                    {
                        if (world.AgenticSearch) throw new UnauthorizedAccessException("Search guidance is unavailable.");
                        state["chat_search_guidance"] = value.GetString("chat_search_guidance");
                    }
                    if (!dryRun) world.Commit(state);
                }
                if (titleChanged)
                {
                    if (updateTitle is null) throw new UnauthorizedAccessException("Room title is unavailable.");
                    var title = Required(value, "title");
                    if (ConversationTitle.Normalize(title).Length == 0) throw new ArgumentException("The title is empty.");
                    if (!dryRun) titleTask = updateTitle(title, value.GetBoolean("replace_manual"), token);
                }
            }
            if (titleTask is not null) _ = await titleTask;
            return dryRun ? original : original = Snapshot();
        }
        return Task.FromResult<AgentLibraryBridge.Resource?>(AgentLibraryBridge.Document("world", original, Apply, Authorize) with
        {
            LockPath = RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.World),
            ObservationPath = RoomLibrary.Observation(world.ChatRoot, RoomLibraryView.World), PublishesChanges = true,
            RoomObservation = new(room, RoomLibraryView.World)
        });
    }
}
