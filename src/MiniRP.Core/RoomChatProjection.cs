using System.Text;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Digests;

namespace MiniRP.Core;

internal enum ChatAudience { Single, Environment, Character, Player, Management }

// A history feed observes only the authorized portion of its underlying chat.
// Query and pagination arguments select records from the same authorized source.
internal sealed record RoomChatScope(ChatAudience Audience, string Member, string Chat)
{
    internal string Id => ContentHash.Hex(Encoding.UTF8.GetBytes(Describe().ToJsonString()));

    internal JsonObject Describe() => new() { ["audience"] = Audience.ToString(), ["member"] = Member, ["chat"] = Chat };

    internal static RoomChatScope Read(JsonObject value)
    {
        if (value.Count != 3 || !Enum.TryParse<ChatAudience>(value.GetString("audience"), out var audience) ||
            !Enum.IsDefined(audience) || value.GetString("audience") != audience.ToString() ||
            value["member"] is not JsonValue memberValue || !memberValue.TryGetValue<string>(out var member) ||
            value["chat"] is not JsonValue chatValue || !chatValue.TryGetValue<string>(out var chat) ||
            (audience is ChatAudience.Character or ChatAudience.Player ? member.Length == 0 : member.Length != 0) ||
            chat.Length != 0 && (!WorkspaceIds.IsValid(chat) || audience == ChatAudience.Management))
            throw new InvalidDataException("Invalid chat observation scope.");
        return new(audience, member, chat);
    }
}

internal sealed record RoomChatSnapshot(string Digest, string[] Grants);

// The live Library and committed-room observation use the same read projection.
// No runtime-derived camera selection or private transcript is part of a feed's
// identity. The history scope is pinned to a concrete chat before it is opened.
internal sealed class RoomChatProjection(JsonObject room, string roomId, ChatAudience audience, string member = "", string current = "")
{
    private JsonObject Data => room.GetObject("ensemble");
    private JsonArray Groups => Data.GetArray("groups");
    private JsonArray Agents => Data.GetArray("agents");
    private JsonObject Player => Data.GetObject("player");
    private string PlayerId => Player.GetString("id");
    private IEnumerable<JsonNode?> ActiveChats => Data.GetArray("chats").Where(chat =>
        chat.GetString("group") != EnsembleConversation.PrivateGroup || Groups.Any(group => group.GetString("id") == EnsembleConversation.PrivateGroup));

    private bool IsEnsemble => room.GetString("mode", room["ensemble"] is JsonObject ? "ensemble" : "character") == "ensemble";

    internal bool Available => audience == ChatAudience.Single ? !IsEnsemble :
        IsEnsemble && room["ensemble"] is JsonObject && (audience switch
        {
            ChatAudience.Character => Agents.Any(agent => agent.GetString("id") == member) && CharacterState(member) is "enabled" or "stopping",
            ChatAudience.Player => member.Length > 0 && PlayerId == member,
            _ => true
        });

    private string CharacterState(string id) => id == PlayerId ? "enabled" : Data.GetObject("character_lifecycle").GetObject(id)
        .GetString("state", Data.GetObject("disabled_characters").GetBoolean(id) ? "disabled" : "enabled");

    private JsonObject Group(JsonNode? chat) => Groups.OfType<JsonObject>().FirstOrDefault(group => group.GetString("id") == chat.GetString("group")) ?? new();
    private bool SingleThreaded(JsonNode? chat) => Group(chat).GetBoolean("singleThreaded");
    private bool Present(JsonNode? chat, string id) => !SingleThreaded(chat) ||
        chat.GetObject("members").ContainsKey(id) && Data.GetObject("presence").GetObject(chat.GetString("group")).GetString(id) == chat.GetString("id");
    private static bool Private(JsonNode? chat) => chat.GetString("group") == EnsembleConversation.PrivateGroup;
    private static IEnumerable<string> Members(JsonNode? chat) => chat.GetObject("members").Select(pair => pair.Key);
    private IEnumerable<string> PresentMembers(JsonNode? chat) => Members(chat).Where(id => Present(chat, id));
    private string AgentName(string id) => (id == PlayerId ? Player : Agents.Single(agent => agent.GetString("id") == id)).GetString("name");

    private IEnumerable<JsonNode?> VisibleChats() => ActiveChats.Where(chat => audience switch
    {
        ChatAudience.Character => chat.GetObject("members").ContainsKey(member),
        ChatAudience.Player => !Private(chat) && chat.GetObject("members").ContainsKey(PlayerId),
        ChatAudience.Environment => !Private(chat),
        ChatAudience.Management => true,
        _ => false
    });

    private JsonObject CharacterChat(JsonNode? chat, bool participation)
    {
        var item = new JsonObject { ["id"] = chat.GetString("id"), ["name"] = chat.GetString("name"),
            ["group"] = chat.GetString("group"), ["group_name"] = Group(chat).GetString("name"),
            ["singleThreaded"] = SingleThreaded(chat), ["joined"] = audience == ChatAudience.Environment || Present(chat, member) };
        if (!participation) item["current"] = chat.GetString("id") == current;
        return item;
    }

    private JsonObject PlayerChat(JsonNode? chat) => new()
    {
        ["id"] = chat.GetString("id"), ["name"] = chat.GetString("name"), ["group"] = chat.GetString("group"),
        ["singleThreaded"] = SingleThreaded(chat), ["player_joined"] = Present(chat, PlayerId), ["private_participant"] = "",
        ["present_member_ids"] = new JsonArray(PresentMembers(chat).Where(id => id != PlayerId).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
        ["present_members"] = new JsonArray(PresentMembers(chat).Where(id => id != PlayerId).Select(id => (JsonNode?)JsonValue.Create(AgentName(id))).ToArray()),
        ["members"] = new JsonArray(Members(chat).Select(id => (JsonNode?)JsonValue.Create(AgentName(id))).ToArray())
    };

    private JsonObject ManagementDirectory()
    {
        var agents = new JsonArray(Agents.Append(Player).Select(JsonValues.Clone).ToArray());
        foreach (var agent in agents.OfType<JsonObject>())
        {
            var state = CharacterState(agent.GetString("id"));
            agent["enabled"] = state is "enabled" or "stopping";
            agent["lifecycle"] = state;
        }
        return new() { ["agents"] = agents, ["groups"] = Groups.DeepClone(), ["chats"] = new JsonArray(VisibleChats().Select(chat =>
            (JsonNode?)new JsonObject { ["id"] = chat.GetString("id"), ["name"] = chat.GetString("name"), ["group"] = chat.GetString("group"),
                ["player_joined"] = Present(chat, PlayerId),
                ["present_members"] = new JsonArray(PresentMembers(chat).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
                ["members"] = new JsonArray(Members(chat).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) }).ToArray()) };
    }

    private IEnumerable<JsonObject> History(string chat)
    {
        if (audience == ChatAudience.Single)
        {
            if (chat != roomId) throw new UnauthorizedAccessException("This agent is not a member of the chat.");
            return room.GetArray("messages").OfType<JsonObject>().Where(message => ToolTrace.Role(message.GetString("agent")) is "" or "chat");
        }
        var selected = VisibleChats().FirstOrDefault(row => row.GetString("id") == chat);
        if (selected is null || audience == ChatAudience.Management || audience == ChatAudience.Player && !Present(selected, member))
            throw new UnauthorizedAccessException("This agent cannot read the chat.");
        var floor = audience == ChatAudience.Character ? selected.GetObject("members").GetInt32(member) : 0;
        return selected.GetArray("messages").OfType<JsonObject>().Where(message => floor == 0 || message.GetInt32("sequence") > floor);
    }

    internal JsonNode Read(ChatProjection operation, JsonObject args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Available) throw new UnauthorizedAccessException("This chats Library is unavailable.");
        if (operation == ChatProjection.History)
        {
            var chat = args.GetString("chat", audience == ChatAudience.Single ? roomId : current);
            return ChatHistory.Read(chat, History(chat), args, token);
        }
        if (operation == ChatProjection.Directory && audience == ChatAudience.Management) return ManagementDirectory();
        if (operation is not (ChatProjection.Chats or ChatProjection.Participation) || audience == ChatAudience.Management)
            throw new ArgumentException("Unknown chat projection.");
        if (audience == ChatAudience.Single) return new JsonArray(new JsonObject { ["id"] = roomId, ["name"] = room.GetString("name"), ["current"] = true });
        return new JsonArray(VisibleChats().Select(chat => (JsonNode?)(audience == ChatAudience.Player ? PlayerChat(chat) :
            CharacterChat(chat, operation == ChatProjection.Participation))).ToArray());
    }

    internal RoomChatSnapshot? Capture(RoomChatScope scope)
    {
        if (!Available || audience == ChatAudience.Single && scope.Chat.Length != 0 && scope.Chat != roomId) return null;
        if (scope.Chat.Length != 0 && audience != ChatAudience.Single &&
            !VisibleChats().Any(chat => chat.GetString("id") == scope.Chat && (audience != ChatAudience.Player || Present(chat, member)))) return null;
        var directory = Read(audience == ChatAudience.Management ? ChatProjection.Directory : ChatProjection.Chats, new(), default);
        var digest = new Sha256Digest();
        void Add(JsonNode node) => digest.BlockUpdate(Encoding.UTF8.GetBytes(node.ToJsonString() + "\n"));
        Add(directory);
        if (audience is not (ChatAudience.Environment or ChatAudience.Management)) Add(Read(ChatProjection.Participation, new(), default));
        if (scope.Chat.Length > 0)
            foreach (var message in History(scope.Chat).Where(EnsembleConversation.IsMessage)) Add(ChatHistory.Entry(message));
        // A loss of an existing membership or a changed history floor retires
        // the whole grant. A later rejoin must establish a fresh watch.
        var grants = audience is ChatAudience.Single or ChatAudience.Management ? Array.Empty<string>() :
            VisibleChats().Select(chat => chat.GetString("id") + ":" + (audience == ChatAudience.Character ? chat.GetObject("members").GetInt32(member) : 0)).ToArray();
        return new(Convert.ToHexStringLower(ContentHash.Finish(digest)), grants);
    }
}
