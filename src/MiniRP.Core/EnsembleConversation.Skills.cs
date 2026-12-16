using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class EnsembleConversation
{
    public AgentSkill CharacterSkill(string member, string currentChat, Action<string, JsonObject> posted,
        Func<string, string, string, JsonObject> send, Action<JsonObject, string>? publish = null,
        bool opening = false, bool environment = false, Action<JsonObject>? presenceChanged = null)
    {
        T Run<T>(CancellationToken token, Func<T> operation)
        {
            lock (SyncRoot)
            {
                token.ThrowIfCancellationRequested();
                if (!environment && !CanPost(member)) throw new InvalidOperationException("This character is unavailable.");
                return operation();
            }
        }

        void RequireChat(string chat)
        {
            if (environment ? IsPrivateChat(chat) : !IsMember(chat, member))
                throw new UnauthorizedAccessException("This character is not a member of the chat.");
        }

        JsonNode? Read(ChatProjection tool, JsonObject args, CancellationToken token) => Run<JsonNode?>(token, () =>
        {
            if (tool == ChatProjection.Participation) return Participation(member);
            var available = ActiveChats.Where(chat => !environment || chat.GetString("group") != PrivateGroup);
            if (tool == ChatProjection.Chats)
                return new JsonArray(available.Where(chat => environment || chat.GetObject("members").ContainsKey(member))
                    .Select(chat => (JsonNode?)new JsonObject { ["id"] = chat.GetString("id"),
                        ["name"] = chat.GetString("name"), ["current"] = chat.GetString("id") == currentChat,
                        ["group"] = chat.GetString("group"), ["group_name"] = Group(chat).GetString("name"),
                        ["singleThreaded"] = IsSingleThreaded(chat), ["joined"] = environment || IsPresent(chat, member) }).ToArray());
            var chat = args.GetString("chat");
            RequireChat(chat);
            if (tool == ChatProjection.History)
            {
                var target = Chat(chat);
                var joinedAfter = environment ? 0 : target.GetObject("members").GetInt32(member);
                var messages = target.GetArray("messages").OfType<JsonObject>()
                    .Where(message => joinedAfter == 0 || message.GetInt32("sequence") > joinedAfter);
                return ChatHistory.Read(chat, messages, args, token);
            }
            throw new ArgumentException("Unknown chat projection.");
        });

        PostReceipt Send(RoomPost input, CancellationToken token) => Run(token, () =>
        {
            var chat = input.Chat;
            RequireChat(chat);
            var text = AgentMessageAttachments.PublicText(input.Text);
            if (environment)
            {
                var identity = world.RequireEnvironmentChatIdentity();
                _ = Find(Chats, WorkspaceIds.Require(chat), "public chat");
                var announcement = Post(chat, "", "system", text, speaker: identity);
                posted(chat, announcement);
                return new PostReceipt(true, chat, announcement.GetString("id"));
            }
            if (opening && Chat(chat).GetArray("messages").FirstOrDefault(message => message.GetBoolean("_room_opening") &&
                message.GetString("participant") == member && message.GetString("content") == text) is { } previous)
                return new PostReceipt(true, chat, previous.GetString("id"));
            var message = Post(chat, member, "assistant", text, publish: (item, content) =>
            {
                if (opening) item["_room_opening"] = true;
                publish?.Invoke(item, content);
            });
            posted(chat, message);
            return new PostReceipt(true, chat, message.GetString("id"));
        });

        MoveReceipt Move(ChatMovement input, bool join, CancellationToken token) => Run(token, () =>
            MoveReceipt.From(ChangePresence(member, input.Chat, join, input.Note ?? "", presenceChanged!)));
        var actions = new List<SkillAction>
        {
            EnsembleChatsSkill.MethodSendMessage.BindSync((input, token) => Run(token, () =>
                MailReceipt.From(send(member, input.To, RequireText(input.Text)))))
        };
        if (!environment || world.EnvironmentChatIdentity.Length > 0) actions.Add(EnsembleChatsSkill.MethodChatSend.BindSync(Send));
        if (!environment)
        {
            actions.Add(EnsembleChatsSkill.MethodChatJoin.BindSync((input, token) => Move(input, true, token)));
            actions.Add(EnsembleChatsSkill.MethodChatLeave.BindSync((input, token) => Move(input, false, token)));
        }
        return EnsembleChatsSkill.Contract.Bind(environment ? "env" : "chat", true, [..actions], new(),
            (kind, scope, token) => ChatDataLibrary.Open(kind, scope, false, SyncRoot, Read, token, includeParticipation: !environment,
                historyStart: environment ? null : id => Chat(id).GetObject("members").GetInt32(member)));
    }


    private void ValidateManagementChange(ChatProjection operation, JsonObject args)
    {
        if (operation == ChatProjection.Create)
        {
            _ = PresetDesign.Name(args.GetString("name"));
            var publicGroups = Groups.Where(group => group.GetString("id") != PrivateGroup).ToArray();
            var group = args.GetString("group", publicGroups.Length == 1 ? publicGroups[0].GetString("id") : "");
            if (group == PrivateGroup) throw new ArgumentException("Private chats are assigned to their members by the preset.");
            _ = Find(Groups, group, "group");
        }
        else
        {
            var chat = Chat(WorkspaceIds.Require(args.GetString("chat")));
            if (chat.GetString("group") == PrivateGroup) throw new ArgumentException("The preset manages its private chat group.");
        }
        if (operation is ChatProjection.Create or ChatProjection.SetMembers)
        {
            var members = args.GetArray("members"); var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in members)
            {
                var id = JsonValues.GetText(value); _ = Agent(id);
                if (!seen.Add(id)) throw new ArgumentException("Chat membership must be unique.");
            }
            if (seen.Count == 0) throw new ArgumentException("A chat needs at least one character.");
        }
    }

    public AgentSkill WorldSkill(Action<string, JsonObject> posted, Action<string?> chatsChanged,
        Func<string, bool, string, JsonObject>? requestLifecycle = null)
    {
        LifecycleRequestReceipt Request(string member, bool enabled, string message, CancellationToken token)
        {
            lock (SyncRoot)
            {
                token.ThrowIfCancellationRequested();
                if (member == PlayerId) throw new ArgumentException("The player's controller is selected by the player.");
                _ = Agent(member);
                if (message.Length > 16000) throw new ArgumentException("Use an enable message of up to 16,000 characters.");
                var result = requestLifecycle?.Invoke(member, enabled, message) ??
                    throw new InvalidOperationException("The character's room worker is unavailable.");
                return new(member, result.GetBoolean("accepted"), result.GetString("lifecycle"), result.GetString("requested"));
            }
        }

        JsonNode? Data(ChatProjection tool, JsonObject args, CancellationToken token)
        {
            lock (SyncRoot)
            {
                token.ThrowIfCancellationRequested();
                string? createdId = null;
                string? removedId = null;
                switch (tool)
                {
                    case ChatProjection.Directory:
                        var agents = new JsonArray(Agents.Append(Player).Select(JsonValues.Clone).ToArray());
                        foreach (var agent in agents.OfType<JsonObject>())
                        {
                            var state = CharacterState(agent.GetString("id"));
                            agent["enabled"] = state is "enabled" or "stopping";
                            agent["lifecycle"] = state;
                        }
                        return new JsonObject { ["agents"] = agents, ["groups"] = Groups.DeepClone(), ["chats"] = new JsonArray(ActiveChats.Select(chat =>
                            (JsonNode?)new JsonObject { ["id"] = chat.GetString("id"), ["name"] = chat.GetString("name"),
                                ["group"] = chat.GetString("group"), ["player_joined"] = IsPresent(chat, PlayerId),
                                ["present_members"] = new JsonArray(PresentMembers(chat).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()),
                                ["members"] = new JsonArray(Members(chat.GetString("id")).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray()) }).ToArray()) };
                    case ChatProjection.Create:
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
                    case ChatProjection.SetMembers:
                        var target = Chat(args.GetString("chat"));
                        if (target.GetString("group") == PrivateGroup) throw new ArgumentException("The private chat's members are fixed.");
                        SetMembers(target, args.GetArray("members"));
                        break;
                    case ChatProjection.Remove:
                        removedId = WorkspaceIds.Require(args.GetString("chat"));
                        var archived = ArchivedChats;
                        if (archived.Any(chat => chat.GetString("id") == removedId))
                            return new JsonObject { ["archived"] = true, ["id"] = removedId };
                        var removed = Chat(removedId);
                        if (removed.GetString("group") == PrivateGroup) throw new ArgumentException("The preset manages its private chat group.");
                        RemovePresence(removed, removed.GetObject("members").Select(entry => entry.Key));
                        Chats.Remove(removed);
                        if (archived.Parent is null) data["archived_chats"] = archived;
                        archived.AddNode(removed);
                        break;
                    default: throw new ArgumentException("Unknown chat projection.");
                }
                world.Save();
                chatsChanged(removedId);
                if (removedId is not null)
                    return new JsonObject { ["archived"] = true, ["id"] = removedId };
                return new JsonObject { ["updated"] = true, ["id"] = createdId };
            }
        }

        return EnsembleManagementSkill.Contract.Bind("env", true, [
            EnsembleManagementSkill.MethodDisableChatAgent.BindSync((input, token) => Request(input.Participant, false, "", token)),
            EnsembleManagementSkill.MethodEnableChatAgent.BindSync((input, token) => Request(input.Participant, true, input.Message?.Trim() ?? "", token))
        ], new(), (kind, scope, token) => ChatDataLibrary.Open(kind, scope, true, SyncRoot, Data, token,
            validateMutation: ValidateManagementChange));
    }
}
