using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class ChatsLibrary
{
    private JsonObject DeriveDirectory(JsonObject state)
    {
        var temp = new JsonObject
        {
            ["id"] = roomId,
            ["mode"] = "ensemble",
            ["ensemble"] = state.DeepClone()
        };
        return new RoomChatProjection(temp, roomId, ChatAudience.Management)
            .Read(ChatProjection.Directory, new(), default)!.AsObject();
    }

    private JsonObject SplitSingle(JsonObject ensemble, out JsonObject state, out JsonObject context,
        out Dictionary<string, JsonArray?> messages, out Dictionary<string, JsonArray?> blocks)
    {
        state = new JsonObject();
        context = new JsonObject();
        messages = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        blocks = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        foreach (var (key, value) in ensemble)
        {
            if (ChatCollections.Contains(key, StringComparer.Ordinal)) continue;
            if (ContextFields.Contains(key, StringComparer.Ordinal)) context[key] = value?.DeepClone();
            else state[key] = value?.DeepClone();
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var collection in ChatCollections)
        {
            if (!ensemble.TryGetPropertyValue(collection, out var node) || node is null) continue;
            if (node is not JsonArray chats) throw new InvalidDataException("Invalid ensemble chats.");
            var metadata = new JsonArray();
            foreach (var item in chats)
            {
                if (item is not JsonObject chat) throw new InvalidDataException("Invalid ensemble chat.");
                var id = chat.GetString("id");
                if (!WorkspaceIds.IsValid(id) || !seen.Add(id))
                    throw new InvalidDataException("Invalid ensemble chat identifier.");
                var copy = (JsonObject)chat.DeepClone();
                if (copy.Remove("messages", out var messageNode))
                {
                    if (messageNode is not null &&
                        (messageNode is not JsonArray messageRows || messageRows.Any(row => row is not null && row is not JsonObject)))
                        throw new InvalidDataException("Invalid ensemble chat messages.");
                    if (messageNode is JsonArray rows) messages[id] = (JsonArray)rows.DeepClone();
                }
                if (copy.Remove("blocks", out var blockNode))
                {
                    if (blockNode is not null &&
                        (blockNode is not JsonArray blockRows || blockRows.Any(row => row is not null && row is not JsonObject)))
                        throw new InvalidDataException("Invalid ensemble chat blocks.");
                    if (blockNode is JsonArray rows) blocks[id] = (JsonArray)rows.DeepClone();
                }
                metadata.AddNode(copy);
            }
            state[collection] = metadata;
        }
        return new JsonObject
        {
            ["formatVersion"] = FormatVersion,
            ["state"] = state,
            ["directory"] = DeriveDirectory(state)
        };
    }

    private static JsonObject RoomFromState(JsonObject state, JsonObject? context = null,
        Dictionary<string, JsonArray?>? messages = null, Dictionary<string, JsonArray?>? blocks = null,
        IReadOnlySet<string>? loadedChats = null)
    {
        var ensemble = (JsonObject)state.DeepClone();
        if (context is not null)
            foreach (var (key, value) in context)
                if (value is not null) ensemble[key] = value.DeepClone();
        foreach (var collection in ChatCollections)
        {
            if (ensemble[collection] is not JsonArray chats) continue;
            foreach (var chat in chats.OfType<JsonObject>())
            {
                var id = chat.GetString("id");
                if (loadedChats is not null && !loadedChats.Contains(id)) continue;
                if (messages is not null && messages.TryGetValue(id, out var messageRows) && messageRows is not null)
                    chat["messages"] = messageRows.DeepClone();
                if (blocks is not null && blocks.TryGetValue(id, out var blockRows) && blockRows is not null)
                    chat["blocks"] = blockRows.DeepClone();
            }
        }
        return ensemble;
    }

    private static (Dictionary<string, JsonArray?> Messages, Dictionary<string, JsonArray?> Blocks) HistoriesFromText(JsonObject ensemble)
    {
        var messages = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        var blocks = new Dictionary<string, JsonArray?>(StringComparer.Ordinal);
        foreach (var collection in ChatCollections)
            if (ensemble[collection] is JsonArray chats)
                foreach (var chat in chats.OfType<JsonObject>())
                {
                    var id = chat.GetString("id");
                    if (id.Length == 0) continue;
                    if (chat["messages"] is JsonArray m) messages[id] = m;
                    if (chat["blocks"] is JsonArray b) blocks[id] = b;
                }
        return (messages, blocks);
    }

    private static JsonObject[] StateAgents(JsonObject state) =>
        state.GetArray("agents").OfType<JsonObject>().ToArray();

    private static bool HasAgent(JsonObject[] agents, string id, string playerId) =>
        id == playerId || agents.Any(agent => agent.GetString("id") == id);

    private static void ValidateMembers(JsonArray members, JsonObject[] agents, string playerId)
    {
        if (members.Count == 0) throw new ArgumentException("A chat needs at least one character.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in members)
        {
            if (item is not JsonValue value || !value.TryGetValue<string>(out var id) || !seen.Add(id))
                throw new ArgumentException("Chat membership must be unique.");
            if (!HasAgent(agents, id, playerId)) throw new ArgumentException("Unknown character.");
        }
    }

    private static JsonObject CreateChatMetadata(JsonObject row, JsonObject state, JsonObject[] agents,
        string playerId, int sequence)
    {
        var groups = state.GetArray("groups").OfType<JsonObject>().ToArray();
        var publicGroups = groups.Where(group => group.GetString("id") != EnsembleConversation.PrivateGroup).ToArray();
        var group = row.GetString("group", publicGroups.Length == 1 ? publicGroups[0].GetString("id") : "");
        if (group == EnsembleConversation.PrivateGroup)
            throw new ArgumentException("Private chats are assigned to their members by the preset.");
        if (groups.Length > 0 && groups.All(item => item.GetString("id") != group))
            throw new ArgumentException("Unknown chat group.");
        var members = row.GetArray("members");
        ValidateMembers(members, agents, playerId);
        var meta = new JsonObject
        {
            ["id"] = WorkspaceIds.New(),
            ["name"] = PresetDesign.Name(row.GetString("name")),
            ["group"] = group
        };
        var map = new JsonObject();
        foreach (var item in members)
        {
            var id = JsonValues.GetText(item);
            map[id] = 0;
        }
        if (!map.ContainsKey(playerId)) map[playerId] = sequence;
        meta["members"] = map;
        return meta;
    }

    private static void SetMembers(JsonObject meta, JsonArray members, JsonObject state, int sequence)
    {
        var prior = meta.GetObject("members");
        var next = new JsonObject();
        foreach (var item in members)
        {
            var id = JsonValues.GetText(item);
            next[id] = prior.GetInt32(id, sequence);
        }
        var playerId = state.GetObject("player").GetString("id", "player");
        if (!next.ContainsKey(playerId)) next[playerId] = prior.GetInt32(playerId, sequence);
        foreach (var removed in prior.Select(pair => pair.Key).Except(next.Select(pair => pair.Key), StringComparer.Ordinal))
            RemovePresenceMember(meta.GetString("group"), removed, state);
        meta["members"] = next;
    }

    private static void RemovePresence(JsonObject chat, JsonObject state)
    {
        foreach (var participant in chat.GetObject("members").Select(pair => pair.Key))
            RemovePresenceMember(chat.GetString("group"), participant, state);
    }

    private static void RemovePresenceMember(string group, string participant, JsonObject state)
    {
        var locations = state.GetObject("presence").GetObject(group);
        if (locations.GetString(participant) == "") return;
        locations.Remove(participant);
    }

    private (List<string> Removed, bool Changed) NormalizeManagementCommit(LibraryDb db)
    {
        var root = db.Host(() => db.Get(Store, RootKey)?.DeepClone()) as JsonObject
            ?? throw new InvalidDataException("Missing chats root record.");
        ValidateRoot(root);
        var oldState = root.GetObject("state");
        var incoming = root.GetObject("directory");
        var expectedOld = DeriveDirectory(oldState);
        if (!JsonNode.DeepEquals(incoming.GetArray("agents"), expectedOld.GetArray("agents")) ||
            !JsonNode.DeepEquals(incoming.GetArray("groups"), expectedOld.GetArray("groups")))
            throw new UnauthorizedAccessException("Only chat membership may be edited.");
        var state = (JsonObject)oldState.DeepClone();
        var active = state.GetArray("chats");
        var archived = state["archived_chats"] as JsonArray ?? new JsonArray();
        if (archived.Parent is null) state["archived_chats"] = archived;
        var oldRowsById = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var row in expectedOld.GetArray("chats").OfType<JsonObject>())
            oldRowsById[row.GetString("id")] = row;
        var oldMetaById = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var row in active.OfType<JsonObject>())
            oldMetaById[row.GetString("id")] = row;
        if (incoming["chats"] is not JsonArray incomingRows)
            throw new ArgumentException("Expected a list of chats.");
        var agents = StateAgents(state);
        var playerId = state.GetObject("player").GetString("id", "player");
        var sequence = state.GetInt32("sequence");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<JsonObject>();
        var additions = new Queue<JsonObject>();
        var removed = new List<JsonObject>();
        foreach (var node in incomingRows)
        {
            if (node is not JsonObject row) throw new ArgumentException("Expected a list of chats.");
            var id = row.GetString("id");
            if (id.Length == 0)
            {
                if (row.Any(pair => pair.Key is not ("id" or "name" or "group" or "members")))
                    throw new ArgumentException("Invalid new chat fields.");
                var created = CreateChatMetadata(row, state, agents, playerId, sequence);
                additions.Enqueue(created);
                ordered.Add(created);
                continue;
            }
            if (!oldRowsById.TryGetValue(id, out var oldRow))
                throw new ArgumentException("Do not assign a new chat ID.");
            if (!seen.Add(id)) throw new ArgumentException("Chat IDs must be unique.");
            var check = (JsonObject)row.DeepClone();
            check["members"] = oldRow.GetArray("members").DeepClone();
            if (!JsonNode.DeepEquals(check, oldRow))
                throw new UnauthorizedAccessException("Only members may change on an existing chat.");
            var oldMeta = (JsonObject)oldMetaById[id].DeepClone();
            var oldMembers = oldRow.GetArray("members").Select(item => JsonValues.GetText(item)).ToArray();
            var nextMembers = row.GetArray("members").Select(item => JsonValues.GetText(item)).ToArray();
            if (!oldMembers.SequenceEqual(nextMembers, StringComparer.Ordinal))
            {
                if (oldMeta.GetString("group") == EnsembleConversation.PrivateGroup)
                    throw new ArgumentException("The preset manages its private chat group.");
                var members = row.GetArray("members");
                ValidateMembers(members, agents, playerId);
                SetMembers(oldMeta, members, state, sequence);
            }
            ordered.Add(oldMeta);
        }
        foreach (var (id, oldMeta) in oldMetaById)
        {
            if (seen.Contains(id)) continue;
            if (oldMeta.GetString("group") == EnsembleConversation.PrivateGroup)
                throw new ArgumentException("The preset manages its private chat group.");
            RemovePresence(oldMeta, state);
            removed.Add((JsonObject)oldMeta.DeepClone());
        }
        var newActive = new JsonArray(ordered.Select(chat => (JsonNode?)chat).ToArray());
        state["chats"] = newActive;
        foreach (var item in removed) archived.AddNode(item);
        var normalized = new JsonObject
        {
            ["formatVersion"] = FormatVersion,
            ["state"] = state,
            ["directory"] = DeriveDirectory(state)
        };
        ValidateRoot(normalized);
        db.Host(() => db.Put(Store, RootKey, normalized));
        var removedIds = oldMetaById.Keys.Where(id => !seen.Contains(id)).ToList();
        return (removedIds, !JsonNode.DeepEquals(oldState, state));
    }
}
