using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private sealed partial class RoomCopilot
    {
        private const int StatusLength = 1200;

        private AgentSkill ChatSkill()
        {
            var responding = responseState.IsActive;
            T Run<T>(CancellationToken token, Func<T> operation, bool acting = true)
            {
                lock (world.RoomGate)
                {
                    token.ThrowIfCancellationRequested();
                    if (closed || !world.CopilotEnabled || Question is not null || readiness.WaitingForCharacters)
                        throw new UnauthorizedAccessException("Copilot is waiting for the player or the room's characters.");
                    if (acting && responseState.IsActive && !responseState.Started)
                        throw new InvalidOperationException("Process the latest message from the player before replying or taking an in-story action.");
                    return operation();
                }
            }

            JsonNode? Read(ChatProjection operation, JsonObject args, CancellationToken token) => Run(token, () =>
            {
                var chat = args.GetString("chat", ensemble is null ? Room : Scene);
                JsonNode result = operation switch
                {
                    ChatProjection.Chats or ChatProjection.Participation => ensemble?.PlayerChats() ??
                        new JsonArray(new JsonObject { ["id"] = Room, ["name"] = world.RoomInfo.GetString("name"), ["current"] = true }),
                    ChatProjection.History when ensemble is null => ReadSingleChatHistory(world, Room, args, token),
                    ChatProjection.History when CanRead(chat) => ChatHistory.Read(chat, ensemble!.Chat(chat).GetArray("messages").OfType<JsonObject>(), args, token),
                    _ => throw new UnauthorizedAccessException("Choose a chat where the player can participate.")
                };
                return result;
            }, acting: false);

            var actions = new List<SkillAction>
            {
                EnsembleChatsSkill.MethodSendMessage.BindSync((input, token) => Run(token, () => SendMessage(input))),
                RoomDecisionsSkill.MethodAskQuestion.BindSync((input, token) => Run(token, () => Ask(input), acting: false),
                    terminal: true, guidance: "Pause the room for a consequential decision. Acknowledge the choice with a private update, then call resumeRoom." + RoomPacing.QuestionGuidance),
                PlayerChatsSkill.MethodUpdateCopilotStatus.BindSync((input, token) => Run(token, () =>
                    UpdateStatus(input.Text, input.ResponseId ?? "", input.Style ?? "temporary"))),
                PlayerChatsSkill.MethodResumeRoom.BindSync((input, token) => Run(token, () => ResumeRoom(input.ResponseId)))
            };
            if (ensemble is null)
                actions.Add(EnsembleChatsSkill.MethodChatSend.BindSync((input, token) => Run(token, () =>
                    SendPost(input.Chat, input.Text, null, null)), terminal: !responding));
            else
            {
                actions.Add(PlayerChatsSkill.MethodChatSend.BindSync((input, token) => Run(token, () =>
                    SendPost(input.Chat ?? "", input.Text, input.Audience, input.To)), terminal: !responding));
                actions.Add(EnsembleChatsSkill.MethodChatJoin.BindSync((input, token) => Run(token, () =>
                    MoveReceipt.From(Move(input.Chat, true, input.Note ?? "")))));
                actions.Add(EnsembleChatsSkill.MethodChatLeave.BindSync((input, token) => Run(token, () =>
                    MoveReceipt.From(Move(input.Chat, false, input.Note ?? "")))));
                actions.Add(PlayerChatsSkill.MethodShowChat.BindSync((input, token) => Run(token, () =>
                    CanRead(input.Chat) ? Show(input.Chat) : throw new UnauthorizedAccessException("Choose a chat where the player can participate."))));
            }
            return EnsembleChatsSkill.Contract.Bind("copilot", true, [..actions], new(),
                (kind, scope, token) => ChatDataLibrary.Open(kind, scope, false, world.RoomGate, Read, token,
                    historyStart: ensemble is null ? null : id => CanRead(id) ? 0 :
                        throw new UnauthorizedAccessException("Chat access changed."), defaultChat: () => ensemble is null ? Room : Scene), TrackPostAudience);
        }

        private void TrackPostAudience(string name, JsonObject args)
        {
            if (ensemble is null || name != "chatSend" ||
                (args.GetString("audience") != "private" && !args.ContainsKey("to"))) return;
            lock (world.RoomGate)
                if (!closed && world.CopilotEnabled && responseState.Started && responseState.KeepPrivateAudience()) world.Save();
        }

        private PostReceipt SendPost(string chat, string text, string? audience, string? to)
        {
            if (ensemble is not null)
            {
                if ((audience == "private" || to is not null) && responseState.KeepPrivateAudience()) world.Save();
                switch (audience)
                {
                    case "private":
                        var recipient = to ?? "";
                        if (recipient.Length == 0) throw ToolArguments.Invalid("to", "one character ID for private delivery");
                        var direct = ensemble.PrivateRoute(recipient);
                        if (direct is null || !ensemble.IsEnabled(recipient))
                            throw new ToolFailure("No private route is available for this character. Nothing was sent.",
                                "private_route_unavailable", "execution", "Tell the player privately and leave the shared chat unchanged.");
                        var sent = Post(direct, AgentMessageAttachments.PublicText(text), privateAudience: true);
                        return sent.Sent ? sent with { To = recipient } : sent;
                    case "scene" when to is null:
                        if (responseState.RequiresPrivateAudience)
                            throw new ToolFailure("This response requires private delivery. Nothing was sent.",
                                "private_audience_required", "execution", "Use the private route or tell the player privately that it is unavailable.");
                        if (chat.Length == 0) throw ToolArguments.Invalid("chat", "a shared chat ID");
                        break;
                    default:
                        throw ToolArguments.Invalid("audience", "scene without to, or private with one recipient in to");
                }
            }
            if (!CanRead(chat)) throw new UnauthorizedAccessException("Choose a chat where the player can participate.");
            return Post(chat, AgentMessageAttachments.PublicText(text));
        }

        private StatusReceipt UpdateStatus(string text, string responseId, string style, string? historyText = null)
        {
            text = text.ReplaceLineEndings("\n").Trim();
            if (style is not ("temporary" or "detailed")) throw new ArgumentException("Choose temporary or detailed.");
            if (text.Length > StatusLength)
                throw new ArgumentException("Keep the Copilot update to 1,200 characters.");
            if (responseState.IsActive && (text.Length == 0 || responseId != responseState.ActiveId))
                throw new ArgumentException("Acknowledge the current player input with a nonempty status and its responseId.");
            if (!responseState.IsActive && responseId.Length > 0)
                throw new InvalidOperationException("That player request has ended.");
            var firstUpdate = responseState.IsActive && !responseState.Acknowledged;
            if (firstUpdate || state.GetString("status") != text || state.GetString("status_style") != style)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var reveal = world.Pacing.RevealDuration(text);
                var status = history.RecordStatus(historyText ?? text, style);
                state["status_style"] = style;
                state["status"] = text;
                state["status_id"] = status;
                state["status_reveal_ms"] = reveal;
                state["status_started_ms"] = now;
                state["status_read_until_ms"] = style == "detailed" && text.Length > 0 ? now + reveal + 750 : 0;
                responseState.Acknowledge();
                world.Save();
                world.Pacing.Changed();
                EmitState();
            }
            return new(true);
        }

        private ResumeReceipt ResumeRoom(string responseId)
        {
            if (!responseState.Owns(responseId))
                throw new InvalidOperationException("Use the current player input's responseId.");
            if (!responseState.Acknowledged)
                throw new InvalidOperationException("Reply to the player with updateCopilotStatus before resuming the Room.");
            FinishResponse();
            return new(true, readiness.WaitingForCharacters);
        }

        private void FinishResponse(bool notifyCharacters = true)
        {
            var (id, handoff) = responseState.Finish();
            if (notifyCharacters && handoff) readiness.RequestCharacterReadiness(id);
            world.Save();
            world.Pacing.Changed();
            ended = true;
            EmitState();
        }

        private DecisionReceipt Ask(RoomDecision input)
        {
            if (responseState.IsActive)
                throw new InvalidOperationException("Finish the current response and call resumeRoom before asking another question.");
            if (world.Pacing.Question is not null)
                throw new InvalidOperationException("There is already a question waiting for the player.");
            var question = world.Pacing.CreateQuestion(input, Scene);
            state["question"] = question;
            world.Save();
            world.Pacing.Changed();
            ended = true;
            EmitState();
            return new(true, question.GetString("id"), "When the player answers, reply privately before taking any in-story action.");
        }

        private JsonObject Move(string chat, bool join, string note)
        {
            var result = ensemble!.ChangePresence(PlayerId, chat, join, note, engine.PublishPresence);
            if (result.GetBoolean("changed"))
            {
                responseState.MarkRoomEffect();
                if (!join && Scene == chat) Show("");
                else if (!join || Scene == chat)
                {
                    history.RecordView(Scene, "copilot_location");
                    world.Save();
                }
            }
            // Joining an already occupied location can still move the camera.
            if (join && CanRead(chat)) Show(chat);
            return result;
        }

        private MailReceipt SendMessage(AgentMail input)
        {
            var result = MailReceipt.From(engine.SendRoomAgentMessage(PlayerId, input.To, EnsembleConversation.RequireText(input.Text)));
            if (responseState.IsActive)
            {
                responseState.MarkRoomEffect();
                world.Save();
            }
            return result;
        }

        private CameraReceipt Show(string chat)
        {
            var changed = Scene != chat;
            if (changed)
            {
                state["scene"] = chat;
                history.RecordView(chat, "copilot_scene");
                world.Save();
            }
            // Rejoin the live camera from a manually selected conversation, including
            // a debug chat. A minimized room overview stays on its overview.
            var resume = !following && chat.Length > 0 && engine.activeEnsembleChat.Length > 0;
            if (resume || changed && following)
            {
                following = true;
                engine.EmitEnsembleChat(ensemble!, chat, "", camera: true, refocus: resume);
            }
            if (changed) EmitState();
            return new(true, chat);
        }

        private PostReceipt Post(string chat, string text, bool privateAudience = false)
        {
            if (responseState.IsActive)
            {
                if (!responseState.Acknowledged)
                    throw new InvalidOperationException("Update the player before taking an in-story action.");
                if (responseState.ActionPosted)
                {
                    FinishResponse();
                    return new(false, Resumed: true, NextAction: "Wait for the scene to respond.");
                }
            }
            if (ensemble is null)
            {
                var block = JsonValues.NewId();
                engine.RecordInput("chat", text, "user", new(), true, blockId: block);
                engine.QueueRoomAgent("chat", "room-" + block, new() { ["role"] = "user", ["content"] = text });
            }
            else
            {
                var message = ensemble.Post(chat, PlayerId, "user", text, copilot: true, privateAudience: privateAudience);
                engine.PostEnsembleMessage(chat, message);
                if (!privateAudience && chat != Scene) Show(chat);
            }
            ended = !responseState.IsActive;
            var result = new PostReceipt(true, chat);
            if (responseState.IsActive)
            {
                responseState.MarkActionPosted();
                world.Save();
                result = result with { NextAction = "Call resumeRoom now, then wait for the scene to respond." };
            }
            return result;
        }
    }
}
