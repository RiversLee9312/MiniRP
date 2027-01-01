using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class ChatsLibrary
{
    private static JsonObject CreateSchema(JsonObject? state)
    {
        static JsonObject Object() => new() { ["type"] = "object" };
        static JsonObject ArrayOf(JsonObject item) => new() { ["type"] = "array", ["items"] = item };
        var groups = state?.GetArray("groups").OfType<JsonObject>()
            .Select(group => group.GetString("id")).Where(WorkspaceIdsFree).Distinct(StringComparer.Ordinal).ToArray();
        var playerId = state?.GetObject("player").GetString("id", "player") ?? "";
        var agents = state is null ? [] : state.GetArray("agents").OfType<JsonObject>()
            .Select(agent => agent.GetString("id")).Concat(playerId.Length > 0 ? [playerId] : [])
            .Where(WorkspaceIdsFree).Distinct(StringComparer.Ordinal).ToArray();
        var groupSchema = new JsonObject { ["type"] = "string" };
        if (groups is { Length: > 0 }) groupSchema["enum"] = new JsonArray(groups.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        var memberSchema = new JsonObject { ["type"] = "string" };
        if (agents is { Length: > 0 }) memberSchema["enum"] = new JsonArray(agents.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        var chatRow = state is null ? Object() : new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("name", "members"),
            ["properties"] = new JsonObject
            {
                ["id"] = new JsonObject { ["type"] = "string" },
                ["name"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 120 },
                ["group"] = groupSchema,
                ["members"] = new JsonObject
                {
                    ["type"] = "array", ["minItems"] = 1, ["uniqueItems"] = true, ["items"] = memberSchema
                }
            }
        };
        var chatsSchema = ArrayOf(chatRow);
        if (state is not null) chatsSchema["uniqueItems"] = true;
        return new()
        {
            ["type"] = "object",
            ["additionalProperties"] = false,
            ["required"] = new JsonArray("formatVersion", "directory", "state"),
            ["properties"] = new JsonObject
            {
                ["formatVersion"] = new JsonObject { ["type"] = "integer", ["const"] = FormatVersion },
                ["directory"] = new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray("agents", "groups", "chats"),
                    ["properties"] = new JsonObject
                    {
                        ["agents"] = ArrayOf(Object()),
                        ["groups"] = ArrayOf(Object()),
                        ["chats"] = chatsSchema
                    }
                },
                ["state"] = Object()
            }
        };

        static bool WorkspaceIdsFree(string value) => value.Length is > 0 and <= 200 && !value.Any(char.IsControl);
    }

    internal static LibraryPolicy PolicyFor(JsonObject state) => CreateManagementPolicy(state);

    private static LibraryPolicy CreateManagementPolicy(JsonObject? state)
    {
        var access = new LibraryAccessRule([EnvRole, HostRole], [EnvRole, HostRole]);
        var fields = new Dictionary<string, LibraryFieldPolicy>(StringComparer.Ordinal)
        {
            ["formatVersion"] = new([HostRole], [HostRole]),
            ["state"] = new([HostRole], [HostRole]),
            ["directory"] = new([EnvRole, HostRole], [EnvRole, HostRole])
        };
        var store = new LibraryStorePolicy(CreateSchema(state), access, fields);
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy> { [Store] = store });
    }

    private static LibraryPolicy CreateReadViewPolicy()
    {
        var schema = new JsonObject { ["type"] = "object" };
        var store = new LibraryStorePolicy(schema, new LibraryAccessRule([ViewRole], []));
        return new LibraryPolicy(new Dictionary<string, LibraryStorePolicy> { [Store] = store });
    }

    internal static bool ValidateLegacyEnsemble(JsonNode? value)
    {
        if (value is not JsonObject ensemble) throw new InvalidDataException("Invalid legacy ensemble state.");
        foreach (var collection in ChatCollections)
        {
            if (!ensemble.TryGetPropertyValue(collection, out var node) || node is null) continue;
            if (node is not JsonArray chats) throw new InvalidDataException("Invalid legacy ensemble chats.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in chats)
            {
                if (item is not JsonObject chat) throw new InvalidDataException("Invalid legacy ensemble chat.");
                if (!chat.TryGetPropertyValue("id", out var idNode) || idNode is not JsonValue idValue ||
                    !idValue.TryGetValue<string>(out var id) || !WorkspaceIds.IsValid(id) || !seen.Add(id))
                    throw new InvalidDataException("Invalid legacy ensemble chat identifier.");
                if (chat.TryGetPropertyValue("messages", out var messages) && messages is not null &&
                    (messages is not JsonArray messageRows || messageRows.Any(row => row is not null && row is not JsonObject)))
                    throw new InvalidDataException("Invalid legacy ensemble history.");
                if (chat.TryGetPropertyValue("blocks", out var blocks) && blocks is not null &&
                    (blocks is not JsonArray blockRows || blockRows.Any(row => row is not null && row is not JsonObject)))
                    throw new InvalidDataException("Invalid legacy ensemble history.");
                if (chat.TryGetPropertyValue("members", out var members) && members is not null &&
                    members is not (JsonObject or JsonArray))
                    throw new InvalidDataException("Invalid legacy ensemble members.");
            }
        }
        foreach (var field in new[] { "agents", "groups" })
            if (ensemble.TryGetPropertyValue(field, out var rows) && rows is not null &&
                (rows is not JsonArray array || array.Any(row => row is not null && row is not JsonObject)))
                throw new InvalidDataException("Invalid legacy ensemble state.");
        if (ensemble.TryGetPropertyValue("player", out var player) && player is not null && player is not JsonObject)
            throw new InvalidDataException("Invalid legacy ensemble player.");
        foreach (var field in new[] { "presence", "character_lifecycle", "character_lifecycle_receipts",
            "disabled_characters", "opening_traces", "room_traces" })
            if (ensemble.TryGetPropertyValue(field, out var map) && map is not null && map is not JsonObject)
                throw new InvalidDataException("Invalid legacy ensemble state.");
        foreach (var field in new[] { "opened_characters", "agent_mail" })
            if (ensemble.TryGetPropertyValue(field, out var array) && array is not null && array is not JsonArray)
                throw new InvalidDataException("Invalid legacy ensemble state.");
        return true;
    }

    private static void ValidateRoot(JsonObject root)
    {
        LibraryRecordSchema.Validate(root, RecordSchema, Store);
        if (root.GetInt32("formatVersion") != FormatVersion)
            throw new InvalidDataException("Unsupported chats Library format.");
        if (root["state"] is not JsonObject state)
            throw new InvalidDataException("Invalid chats Library state.");
        foreach (var collection in ChatCollections)
            if (state.TryGetPropertyValue(collection, out var node) && node is not null &&
                (node is not JsonArray array || array.Any(row => row is not null && row is not JsonObject)))
                throw new InvalidDataException("Invalid chats Library chats.");
    }
}
