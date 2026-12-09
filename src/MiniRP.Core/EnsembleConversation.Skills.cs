using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class EnsembleConversation
{
    public AgentSkill CharacterSkill(string member, string currentChat, Action<string, JsonObject> posted,
        Func<string, string, string, JsonObject> send, Action<JsonObject, string>? publish = null,
        bool opening = false, bool environment = false, Action<JsonObject>? presenceChanged = null) =>
        new("ensemble-chats", "Read your chats and send messages as your character.", new JsonArray([
            ListChatsTool(), ChatHistory.Tool(), SendMessageTool(),
            ..(!environment || world.EnvironmentChatIdentity.Length > 0 ? [ChatSendTool()] : Array.Empty<JsonNode>()),
            ..(environment ? Array.Empty<JsonNode>() : new JsonNode[] {
                ParticipationTool(), JoinTool(), LeaveTool() })]),
            (tool, args, token) =>
            {
                lock (SyncRoot)
                {
                    token.ThrowIfCancellationRequested();
                    if (!environment && !CanPost(member)) throw new InvalidOperationException("This character is unavailable.");
                    if (tool == "send_message")
                        return Task.FromResult<JsonNode?>(send(member, args.GetString("to"), Text(args)));
                    if (tool == "chat_participation") return Task.FromResult<JsonNode?>(Participation(member));
                    if (tool is "chat_join" or "chat_leave")
                        return Task.FromResult<JsonNode?>(ChangePresence(member, args.GetString("chat"), tool == "chat_join", args.GetString("note"), presenceChanged!));
                    var available = ActiveChats.Where(chat => !environment || chat.GetString("group") != PrivateGroup);
                    if (tool == "my_chats")
                        return Task.FromResult<JsonNode?>(new JsonArray(available.Where(chat => environment || chat.GetObject("members").ContainsKey(member))
                            .Select(chat => (JsonNode?)new JsonObject { ["id"] = chat.GetString("id"),
                                ["name"] = chat.GetString("name"), ["current"] = chat.GetString("id") == currentChat,
                                ["group"] = chat.GetString("group"), ["group_name"] = Group(chat).GetString("name"),
                                ["singleThreaded"] = IsSingleThreaded(chat), ["joined"] = environment || IsPresent(chat, member) }).ToArray()));
                    var chat = args.GetString("chat");
                    if (environment ? IsPrivateChat(chat) : !IsMember(chat, member))
                        throw new UnauthorizedAccessException("This character is not a member of the chat.");
                    if (tool == "chat_history")
                    {
                        var target = Chat(chat);
                        var joinedAfter = environment ? 0 : target.GetObject("members").GetInt32(member);
                        var messages = target.GetArray("messages").OfType<JsonObject>()
                            .Where(message => joinedAfter == 0 || message.GetInt32("sequence") > joinedAfter);
                        return Task.FromResult<JsonNode?>(ChatHistory.Read(chat, messages, args, token));
                    }
                    var text = AgentMessageAttachments.PublicText(args);
                    if (environment) return Task.FromResult<JsonNode?>(PostEnvironment(chat, text, posted));
                    if (opening && Chat(chat).GetArray("messages").FirstOrDefault(message => message.GetBoolean("_room_opening") &&
                        message.GetString("participant") == member && message.GetString("content") == text) is { } previous)
                        return Task.FromResult<JsonNode?>(new JsonObject { ["sent"] = true, ["chat"] = chat, ["id"] = previous.GetString("id") });
                    var message = Post(chat, member, "assistant", text, publish: (item, content) =>
                    {
                        if (opening) item["_room_opening"] = true;
                        publish?.Invoke(item, content);
                    });
                    posted(chat, message);
                    return Task.FromResult<JsonNode?>(new JsonObject { ["sent"] = true, ["chat"] = chat, ["id"] = message.GetString("id") });
                }
            }, Required: true);

    private JsonObject PostEnvironment(string chat, string text, Action<string, JsonObject> posted)
    {
        var identity = world.RequireEnvironmentChatIdentity();
        _ = Find(Chats, WorkspaceIds.Require(chat), "public chat");
        var message = Post(chat, "", "system", text, speaker: identity);
        posted(chat, message);
        return new() { ["sent"] = true, ["chat"] = chat, ["id"] = message.GetString("id") };
    }

    internal static JsonObject ListChatsTool() => Tools.Define("my_chats", "List the chats you belong to.");

    internal static JsonObject ChatSendTool() =>
        Tools.Define("chat_send", "Post as yourself to an authorized chat. Include Asset URLs in attachments to share them with recipients.", new()
            { ["chat"] = Tools.String(), ["text"] = Tools.String(), ["attachments"] = Tools.StringArray() }, "chat", "text");

    internal static JsonObject SendMessageTool() =>
        Tools.Define("send_message", "Send a private message to an authorized agent address. Include Asset URLs in attachments to grant read access. The receipt confirms inbox acceptance.", new()
            { ["to"] = Tools.String(), ["text"] = Tools.String(), ["attachments"] = Tools.StringArray() }, "to", "text");

    public AgentSkill WorldSkill(Action<string, JsonObject> posted, Action<string?> chatsChanged,
        Func<string, bool, string, JsonObject>? requestLifecycle = null) =>
        new("ensemble-management", "Manage the cast, chats, and memberships.", new JsonArray([
            Tools.Define("inspect_chats", "List chat IDs, character IDs, and current membership."),
            Tools.Define("create_ensemble_chat", "Create a chat in a group with one or more eligible character IDs. Pass the group ID from inspect_chats.", new()
                { ["name"] = Tools.String(), ["members"] = Tools.StringArray(), ["group"] = Tools.String() }, "name", "members"),
            Tools.Define("set_chat_members", "Replace the membership of a chat. Use exact character IDs.", new()
                { ["chat"] = Tools.String(), ["members"] = Tools.StringArray() }, "chat", "members"),
            Tools.Define("delete_ensemble_chat", "Remove a public chat from the active room and preserve its history in the archive.", new()
                { ["chat"] = Tools.String() }, "chat"),
            Tools.Define("disable_chat_agent", "Asynchronously ask a character to handle or set aside pending replies and confirm stopping.", new()
                { ["participant"] = Tools.String() }, "participant"),
            Tools.Define("enable_chat_agent", "Asynchronously ask a stopped character to confirm enabling. Optionally append a message from EnvAgent to its enabled notification.", new()
                { ["participant"] = Tools.String(), ["message"] = Tools.String() }, "participant")]),
            (tool, args, token) =>
            {
                lock (SyncRoot)
                {
                    token.ThrowIfCancellationRequested();
                    string? createdId = null;
                    string? removedId = null;
                    switch (tool)
                    {
                        case "inspect_chats":
                            var agents = new JsonArray(Agents.Append(Player).Select(JsonValues.Clone).ToArray());
                            foreach (var agent in agents.OfType<JsonObject>())
                            {
                                var state = CharacterState(agent.GetString("id"));
                                agent["enabled"] = state is "enabled" or "stopping";
                                agent["lifecycle"] = state;
                            }
                            return Task.FromResult<JsonNode?>(new JsonObject { ["agents"] = agents, ["groups"] = Groups.DeepClone(), ["chats"] = new JsonArray(ActiveChats.Select(chat =>
                                (JsonNode?)new JsonObject { ["id"] = chat.GetString("id"), ["name"] = chat.GetString("name"),
                                    ["group"] = chat.GetString("group"), ["player_joined"] = IsPresent(chat, PlayerId),
                                    ["present_members"] = new JsonArray(PresentMembers(chat).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
                                    ["members"] = new JsonArray(Members(chat.GetString("id")).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) }).ToArray()) });
                        case "create_ensemble_chat":
                            createdId = WorkspaceIds.New();
                            var publicGroups = Groups.Where(group => group.GetString("id") != PrivateGroup).ToArray();
                            var group = args.GetString("group", publicGroups.Length == 1 ? publicGroups[0].GetString("id") : "");
                            if (group == PrivateGroup) throw new ArgumentException("Private chats are assigned to their members by the preset.");
                            _ = Find(Groups, group, "group");
                            var created = new JsonObject { ["id"] = createdId, ["name"] = PresetDesign.Name(args.GetString("name")),
                                ["members"] = args.GetArray("members").DeepClone(), ["group"] = group };
                            InitializeChat(created);
                            SetMembers(created, args.GetArray("members"));
                            Chats.AddNode(created);
                            break;
                        case "set_chat_members":
                            var target = Chat(args.GetString("chat"));
                            if (target.GetString("group") == PrivateGroup) throw new ArgumentException("The private chat's members are fixed.");
                            SetMembers(target, args.GetArray("members"));
                            break;
                        case "delete_ensemble_chat":
                            removedId = WorkspaceIds.Require(args.GetString("chat"));
                            var archived = ArchivedChats;
                            if (archived.Any(chat => chat.GetString("id") == removedId))
                                return Task.FromResult<JsonNode?>(new JsonObject { ["archived"] = true, ["id"] = removedId });
                            var removed = Chat(removedId);
                            if (removed.GetString("group") == PrivateGroup) throw new ArgumentException("The preset manages its private chat group.");
                            RemovePresence(removed, removed.GetObject("members").Select(entry => entry.Key));
                            Chats.Remove(removed);
                            if (archived.Parent is null) data["archived_chats"] = archived;
                            archived.AddNode(removed);
                            break;
                        case "disable_chat_agent":
                        case "enable_chat_agent":
                            var member = args.GetString("participant");
                            if (member == PlayerId) throw new ArgumentException("The player's controller is selected by the player.");
                            _ = Agent(member);
                            var enabled = tool == "enable_chat_agent";
                            var message = enabled ? args.GetString("message").Trim() : "";
                            if (message.Length > 16000) throw new ArgumentException("Use an enable message of up to 16,000 characters.");
                            return Task.FromResult<JsonNode?>(requestLifecycle?.Invoke(member, enabled, message) ??
                                throw new InvalidOperationException("The character's room worker is unavailable."));
                    }
                    world.Save();
                    chatsChanged(removedId);
                    if (removedId is not null)
                        return Task.FromResult<JsonNode?>(new JsonObject { ["archived"] = true, ["id"] = removedId });
                    return Task.FromResult<JsonNode?>(new JsonObject { ["updated"] = true, ["id"] = createdId });
                }
            }, Required: true);
}
