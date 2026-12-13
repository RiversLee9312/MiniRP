using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private sealed partial class RoomCopilot
    {
        private const int FullStatusLength = 1200;

        private AgentSkill ChatSkill()
        {
            var tools = new JsonArray(EnsembleConversation.ListChatsTool(), ChatHistory.Tool(),
                ensemble is null ? EnsembleConversation.ChatSendTool() : EnsemblePostTool(), EnsembleConversation.SendMessageTool(),
                RoomPacing.Tool("Pause the entire room for a consequential decision and offer distinct choices. Acknowledge their choice in compact, then call resume_room when done."),
                Tools.Define("update_copilot_status",
                    "Show a private status. Use compact frequently for concrete progress and scene changes (up to four lines and 280 characters). Compact replaces compact immediately. Updates wait for full text to finish appearing. Use compact for short answers too. Use full only for longer text (up to 1,200 characters) that briefly pauses the story for reading. Include the current response_id for every progress update and reply while handling player input. Pass empty compact text to clear the status.",
                    new() { ["text"] = Tools.String(), ["style"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("compact", "full") },
                        ["response_id"] = Tools.String() }, "text"),
                Tools.Define("resume_room", "Declare the current player request complete after one or more compact or full updates and an optional in-story post. No extra reply is required. The Room can then resume after the reading grace period. Copilot waits only for enabled characters to confirm readiness. Call this before waiting for another Agent or asking a new question.",
                    new() { ["response_id"] = Tools.String() }, "response_id"));
            if (ensemble is not null)
            {
                tools.AddNode(EnsembleConversation.ParticipationTool());
                tools.AddNode(EnsembleConversation.JoinTool());
                tools.AddNode(EnsembleConversation.LeaveTool());
                tools.AddNode(Tools.Define("show_chat", "Follow the current scene in a shared chat where the player is present. This changes the camera without changing membership.", new()
                    { ["chat"] = Tools.String() }, "chat"));
            }
            return new("ensemble-chats", "Play the player character in this room and ask for important decisions.", tools,
                (tool, args, token) =>
                {
                    lock (world.RoomGate)
                    {
                        token.ThrowIfCancellationRequested();
                        if (closed || !world.CopilotEnabled || Question is not null || readiness.WaitingForCharacters)
                            throw new UnauthorizedAccessException("Copilot is waiting for the player or the room's characters.");
                        if (responseState.IsActive && !responseState.Started && tool is ("chat_send" or "send_message" or "chat_join" or
                            "chat_leave" or "show_chat" or "update_copilot_status" or "resume_room"))
                            throw new InvalidOperationException("Process the latest message from the player before replying or taking an in-story action.");
                        var chat = args.GetString("chat", ensemble is null ? Room : Scene);
                        JsonNode result = tool switch
                        {
                            "my_chats" or "chat_participation" => ensemble?.PlayerChats() ??
                                new JsonArray(new JsonObject { ["id"] = Room, ["name"] = world.Chat.GetString("name"), ["current"] = true }),
                            "chat_history" when ensemble is null => ReadSingleChatHistory(world, Room, args, token),
                            "chat_history" when CanRead(chat) => ChatHistory.Read(chat, ensemble!.Chat(chat).GetArray("messages").OfType<JsonObject>(), args, token),
                            "chat_join" or "chat_leave" when ensemble is not null => Move(chat, tool == "chat_join", args.GetString("note")),
                            "show_chat" when ensemble is not null && CanRead(chat) => Show(chat),
                            "chat_send" => SendPost(chat, args),
                            "send_message" => SendMessage(args),
                            "ask_question" => Ask(args),
                            "update_copilot_status" => UpdateStatus(args.GetString("text"),
                                args.GetString("style", "compact"), args.GetString("response_id")),
                            "resume_room" => ResumeRoom(args.GetString("response_id")),
                            _ => throw new UnauthorizedAccessException("Choose a chat where the player can participate.")
                        };
                        return Task.FromResult<JsonNode?>(result);
                    }
                }, Required: true) { ObserveArguments = TrackPostAudience };
        }

        private void TrackPostAudience(string name, JsonObject args)
        {
            if (ensemble is null || name != "chat_send" ||
                (args.GetString("audience") != "private" && !args.ContainsKey("to"))) return;
            lock (world.RoomGate)
                if (!closed && world.CopilotEnabled && responseState.Started && responseState.KeepPrivateAudience()) world.Save();
        }

        private static JsonObject EnsemblePostTool()
        {
            var tool = Tools.Define("chat_send",
                "Speak as the player. Set audience to scene for everyone in the named chat, or private with one exact character ID in to. A private post requires a private route for that character. If no route exists, tell the player privately and keep the text out of the shared chat.",
                new() { ["chat"] = Tools.String(), ["text"] = Tools.String(), ["attachments"] = Tools.StringArray(),
                    ["audience"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("scene", "private") },
                    ["to"] = Tools.String("One character ID for private delivery only.") }, "text", "audience");
            tool.GetObject("function").GetObject("parameters")["additionalProperties"] = false;
            return tool;
        }

        private JsonObject SendPost(string chat, JsonObject args)
        {
            if (ensemble is not null)
            {
                var audience = args.GetString("audience");
                if ((audience == "private" || args.ContainsKey("to")) && responseState.KeepPrivateAudience()) world.Save();
                switch (audience)
                {
                    case "private":
                        var recipient = args.GetString("to");
                        if (recipient.Length == 0) throw ToolArguments.Invalid("to", "one character ID for private delivery");
                        var direct = ensemble.PrivateRoute(recipient);
                        if (direct is null || !ensemble.IsEnabled(recipient))
                            throw new ToolFailure("No private route is available for this character. Nothing was sent.",
                                "private_route_unavailable", "execution", "Tell the player privately and leave the shared chat unchanged.");
                        var sent = Post(direct, AgentMessageAttachments.PublicText(args), privateAudience: true);
                        if (sent.GetBoolean("sent")) sent["to"] = recipient;
                        return sent;
                    case "scene" when !args.ContainsKey("to"):
                        if (responseState.RequiresPrivateAudience)
                            throw new ToolFailure("This response requires private delivery. Nothing was sent.",
                                "private_audience_required", "execution", "Use the private route or tell the player privately that it is unavailable.");
                        if (args.GetString("chat").Length == 0) throw ToolArguments.Invalid("chat", "a shared chat ID");
                        break;
                    default:
                        throw ToolArguments.Invalid("audience", "scene without to, or private with one recipient in to");
                }
            }
            if (!CanRead(chat)) throw new UnauthorizedAccessException("Choose a chat where the player can participate.");
            return Post(chat, AgentMessageAttachments.PublicText(args));
        }

        private JsonObject UpdateStatus(string text, string style, string responseId, string? historyText = null)
        {
            text = text.ReplaceLineEndings("\n").Trim();
            if (style is not ("compact" or "full")) throw new ArgumentException("Choose compact or full.");
            var full = style == "full";
            if (full && text.Length is 0 or > FullStatusLength)
                throw new ArgumentException("Keep the full Copilot reply to 1–1,200 characters.");
            if (!full && (text.Length > 280 || text.Count(character => character == '\n') > 3))
                throw new ArgumentException("Keep the Copilot update to four lines and 280 characters.");
            if (responseState.IsActive && (text.Length == 0 || responseId != responseState.ActiveId))
                throw new ArgumentException("Acknowledge the current player input with a nonempty status and its response_id.");
            if (!responseState.IsActive && responseId.Length > 0)
                throw new InvalidOperationException("That player request has ended.");
            var firstUpdate = responseState.IsActive && !responseState.Acknowledged;
            if (firstUpdate || state.GetString("status") != text || state.GetString("status_style", "compact") != style)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var reveal = world.Pacing.RevealDuration(text);
                var status = history.RecordStatus(historyText ?? text, style);
                state["status"] = text;
                state["status_id"] = status;
                state["status_style"] = style;
                state["status_reveal_ms"] = reveal;
                state["status_started_ms"] = now;
                if (full) state["status_read_until_ms"] = now + reveal + 750;
                responseState.Acknowledge();
                world.Save();
                if (full) world.Pacing.Changed();
                EmitState();
            }
            return new() { ["updated"] = true };
        }

        private JsonObject ResumeRoom(string responseId)
        {
            if (!responseState.Owns(responseId))
                throw new InvalidOperationException("Use the current player input's response_id.");
            if (!responseState.Acknowledged)
                throw new InvalidOperationException("Reply to the player with update_copilot_status before resuming the Room.");
            FinishResponse();
            return new() { ["resumed"] = true, ["waiting_for_characters"] = readiness.WaitingForCharacters };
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

        private JsonObject Ask(JsonObject args)
        {
            if (responseState.IsActive)
                throw new InvalidOperationException("Finish the current response and call resume_room before asking another question.");
            if (world.Pacing.Question is not null)
                throw new InvalidOperationException("There is already a question waiting for the player.");
            var question = world.Pacing.CreateQuestion(args, Scene);
            state["question"] = question;
            world.Save();
            world.Pacing.Changed();
            ended = true;
            EmitState();
            return new() { ["waiting"] = true, ["id"] = question.GetString("id"),
                ["reminder"] = "When the player answers, reply privately before taking any in-story action." };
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

        private JsonObject SendMessage(JsonObject args)
        {
            var result = engine.SendRoomAgentMessage(PlayerId, args.GetString("to"), EnsembleConversation.Text(args));
            if (responseState.IsActive)
            {
                responseState.MarkRoomEffect();
                world.Save();
            }
            return result;
        }

        private JsonObject Show(string chat)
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
            return new() { ["shown"] = true, ["chat"] = chat };
        }

        private JsonObject Post(string chat, string text, bool privateAudience = false)
        {
            if (responseState.IsActive)
            {
                if (!responseState.Acknowledged)
                    throw new InvalidOperationException("Update the player before taking an in-story action.");
                if (responseState.ActionPosted)
                {
                    FinishResponse();
                    return new() { ["sent"] = false, ["resumed"] = true, ["next_action"] = "Wait for the scene to respond." };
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
            var result = new JsonObject { ["sent"] = true, ["chat"] = chat };
            if (responseState.IsActive)
            {
                responseState.MarkActionPosted();
                world.Save();
                result["next_action"] = "Call resume_room now, then wait for the scene to respond.";
            }
            return result;
        }
    }
}
