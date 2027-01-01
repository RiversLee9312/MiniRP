using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class EnsembleConversation
{
    public AgentSkill CharacterSkill(string member, string currentChat, Action<string, JsonObject> posted,
        Func<string, string, string, JsonObject> send, Action<JsonObject, string>? publish = null,
        bool opening = false, bool environment = false, Action<JsonObject>? presenceChanged = null,
        Func<AskQuestionInput, CancellationToken, Task<SkillTask<QuestionController>>>? askQuestion = null)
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

        var audience = environment ? ChatAudience.Environment : ChatAudience.Character;
        JsonNode? Read(ChatProjection tool, JsonObject args, CancellationToken token) => Run<JsonNode?>(token, () =>
            new RoomChatProjection(world.RoomInfo, world.ChatId, audience, member, currentChat).Read(tool, args, token));

        PostReceipt Send(RoomPost input, CancellationToken token) => Run(token, () =>
        {
            var chat = WorkspaceIds.Require(input.Chat);
            RequireChat(chat);
            var text = AgentMessageAttachments.PublicText(input.Text);
            if (environment)
            {
                var identity = world.RequireEnvironmentChatIdentity();
                _ = Find(Chats, chat, "public chat");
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
        if (environment && askQuestion is not null && world.EnvironmentChatIdentity.Length > 0)
            actions.Add(EnsembleChatsSkill.MethodAskQuestion.Bind(askQuestion));
        if (!environment)
        {
            actions.Add(EnsembleChatsSkill.MethodChatJoin.BindSync((input, token) => Move(input, true, token)));
            actions.Add(EnsembleChatsSkill.MethodChatLeave.BindSync((input, token) => Move(input, false, token)));
        }
        return EnsembleChatsSkill.Contract.Bind(environment ? "env" : "chat", true, [..actions], new(),
            (kind, scope, token) => ChatDataLibrary.Open(kind, scope, false, SyncRoot, Read, token, includeParticipation: !environment,
                historyStart: environment ? null : id => Chat(id).GetObject("members").GetInt32(member), roomPath: world.ChatRoot, audience: audience,
                member: environment ? "" : member, workspace: world),
            dataLibraryDirectory: token => Run(token, () => ChatDataLibrary.Describe(false, world.ChatRoot,
                currentChat.Length > 0 && (environment ? !IsPrivateChat(currentChat) : IsMember(currentChat, member)))));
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
        Func<string, bool, string, CancellationToken, LifecycleRequestReceipt>? requestLifecycle = null,
        Func<LifecycleRequest, CancellationToken, Task<LifecycleRequestReceipt>>? waitLifecycle = null,
        Func<LifecycleRequest, CancellationToken, CancelReceipt>? cancelLifecycle = null)
    {
        LifecycleRequestReceipt Request(string member, bool enabled, string message, CancellationToken token)
        {
            lock (SyncRoot)
            {
                token.ThrowIfCancellationRequested();
                if (member == PlayerId) throw new ArgumentException("The player's controller is selected by the player.");
                _ = Agent(member);
                if (message.Length > 16000) throw new ArgumentException("Use an enable message of up to 16,000 characters.");
                return requestLifecycle?.Invoke(member, enabled, message, token) ??
                    throw new InvalidOperationException("The character's room worker is unavailable.");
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
                        return new RoomChatProjection(world.RoomInfo, world.ChatId, ChatAudience.Management).Read(tool, args, token);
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
            EnsembleManagementSkill.MethodEnableChatAgent.BindSync((input, token) => Request(input.Participant, true, input.Message?.Trim() ?? "", token)),
            EnsembleManagementSkill.MethodWaitLifecycle.Bind((input, token) => waitLifecycle?.Invoke(input, token) ??
                throw new InvalidOperationException("The room worker is unavailable.")),
            EnsembleManagementSkill.MethodCancelLifecycle.BindSync((input, token) => cancelLifecycle?.Invoke(input, token) ??
                throw new InvalidOperationException("The room worker is unavailable."))
        ], new(), (kind, scope, token) => ChatDataLibrary.Open(kind, scope, true, SyncRoot, Data, token,
            validateMutation: ValidateManagementChange, roomPath: world.ChatRoot, audience: ChatAudience.Management,
            workspace: world, chatsChanged: chatsChanged),
            streams: [EnsembleManagementSkill.MethodWatchLifecycle.Bind(ReadLifecycle)], lifecycleFlow: WatchLifecycle,
            dataLibraryDirectory: _ => ChatDataLibrary.Describe(true, world.ChatRoot));
    }
}
