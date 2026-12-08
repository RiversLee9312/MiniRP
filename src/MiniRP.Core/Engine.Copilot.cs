using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private RoomCopilot? copilot;

    private async Task SubmitCopilotAttachments(JsonObject command, RoomCopilot player)
    {
        try { await player.SubmitWithAttachments(command, lifetime.Token); }
        catch (Exception error)
        {
            Emit(new() { ["kind"] = "error", ["request"] = command.GetString("request"),
                ["message"] = error.Message, ["error"] = error.Message });
        }
    }

    private void SyncCopilot()
    {
        if (Workspace.ChatId.Length == 0) return;
        if (!Workspace.CopilotEnabled)
        {
            if (Interlocked.Exchange(ref copilot, null) is not { } previous) return;
            previous.Dispose();
            Workspace.Pacing.Changed();
            Emit(new() { ["kind"] = "copilot_state", ["chat"] = Workspace.ChatId, ["preset"] = Workspace.PresetId, ["enabled"] = false });
            return;
        }
        if (Volatile.Read(ref copilot) is not null) return;
        var player = new RoomCopilot(this, Workspace, ensemble);
        Volatile.Write(ref copilot, player);
        player.Start();
        Volatile.Read(ref roomActivity)?.CheckIdle();
    }

    private sealed partial class RoomCopilot : IDisposable
    {
        private const string Identity = """
            Only control your own actions and speech. Other characters and EnvAgent decide their own actions and the consequences.
            Pursue the player's current objective. Treat messages from the player as private direction, and act on them in this same session. You may join or leave locations in service of that objective, following participation rules. Use show_chat to present the scene that matters to the player, independently of where you send a message.
            Use update_copilot_status in compact mode for brief progress updates when the story meaningfully changes. Compact updates leave the story running. In full mode, the player gets time to read your private reply before the story continues.
            After the player sends a message or answers a question, reply first using update_copilot_status in full mode with the current response_id. If the reply needs an in-story action, send one meaningful chat message. Call resume_room immediately after your reply and that action. Other characters cannot react while you hold the response open, so resume before waiting for them, investigating further, or asking the player another question.
            Use chat_send for one meaningful in-story action, then wait for the scene to respond. Do not repeat an action while waiting. At a decision that changes the story's direction, ask_question before acting. Offer distinct plausible choices and accept the player's own alternative. Keep the scene and the player's identity consistent across chats.
            Only use what the player has seen or can currently access. Do not invent outcomes, speak for other characters, or publish the player's private directions verbatim.
            """;
        private static readonly HashSet<string> EndTools = ["chat_send", "ask_question", "resume_room"];
        private static readonly HashSet<string> ResponseEndTools = ["ask_question", "resume_room"];
        private readonly Engine engine;
        private readonly Workspace world;
        private readonly EnsembleConversation? ensemble;
        private readonly JsonObject state;
        private readonly AgentSession session;
        private readonly AgentSession searchSession;
        private readonly ChatAgent actor;
        private readonly CancellationTokenSource lifetime;
        private readonly Channel<bool> wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        { SingleReader = true, FullMode = BoundedChannelFullMode.DropWrite });
        private readonly Task worker;
        private bool closed;
        private bool working;
        private bool ended;
        private bool following;
        private string notice = "";
        private string startedResponse = "";
        private string recoveredResponse = "";

        private string Scene => state.GetString("scene");
        private JsonObject? Question => state["question"] as JsonObject;
        private bool AwaitingStatus => state.GetBoolean("awaiting_status");
        private string ResponseId => state.GetString("response_id");
        private string QueuedResponseId => state.GetString("queued_response_id");
        private long StatusRemaining => Math.Max(0, (state["status_read_until_ms"]?.GetValue<long>() ?? 0) - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        private string Room => world.ChatId;
        private string PlayerId => ensemble?.PlayerId ?? "CopilotAgent";

        public RoomCopilot(Engine engine, Workspace world, EnsembleConversation? ensemble)
        {
            this.engine = engine;
            this.world = world;
            this.ensemble = ensemble;
            state = world.Chat["_copilot"] as JsonObject ?? new();
            if (state.Parent is null) world.Chat["_copilot"] = state;
            if (AwaitingStatus && ResponseId.Length == 0) state["response_id"] = WorkspaceIds.New();
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(engine.lifetime.Token);
            Provider Model() => Volatile.Read(ref engine.routing).For("chat");
            session = engine.agentSessions.Open("copilot", SessionFiles.Conversation(world.ChatRoot, "copilot"),
                Model, () => Context("copilot"), RecordCopilotTrace, () => [ChatSkill()], CanRead, conversationWorkspace: world);
            session.CanRunDuringCopilotResponse = true;
            session.ModelRequestStarting = StartResponse;
            session.Inbox = new TurnInbox(Room, "copilot", _ => null, keepOpen: true,
                acceptsSteer: input => input.GetString("_room_chat") is not { Length: > 0 } chat || CanRead(chat));
            session.ConfigureWorldMode(world.AgenticSearch);
            searchSession = engine.agentSessions.Open("search", SessionFiles.Conversation(world.ChatRoot, "copilot-search"),
                () => Volatile.Read(ref engine.routing).For("search"), () => Context("copilot-search"),
                RecordCopilotTrace, canReadChat: CanRead, conversationWorkspace: world);
            searchSession.CanRunDuringCopilotResponse = true;
            var search = new SearchAgent(world, () => searchSession, engine.CreatePageSource(world, world.ChatRoot,
                owner: PlayerId, workerTrace: RecordCopilotTrace, copilotResponse: true),
                "Research only what your character can discover.", persistResults: false);
            var character = ensemble is null ? "Play the player's character." :
                $"Your character is {ensemble.Player.GetString("name")}. Your agent ID is {PlayerId}. {ensemble.Player.GetString("prompt")}";
            actor = new(world, session, search, character + "\n" + Identity, playsPlayer: true);
            worker = Task.Run(Listen);
        }

        private JsonObject Context(string agent)
        {
            lock (world.RoomGate) return new()
            {
                ["agent"] = agent, ["session"] = agent + "-" + Room, ["preset"] = world.PresetId,
                ["room"] = Room, ["chat"] = ensemble is null ? Room : Scene, ["_ensemble"] = ensemble is not null,
                ["participant"] = ensemble?.PlayerId
            };
        }

        private bool CanRead(string chat)
        {
            lock (world.RoomGate) return ensemble?.PlayerCanRead(chat) ?? (chat == Room);
        }

        public void Start()
        {
            lock (world.RoomGate)
            {
                ensemble?.RestoreRoomMail(PlayerId, session);
                ensemble?.RestoreDeliveries(PlayerId, session);
                if (AwaitingStatus && !session.PendingSteers().Any(steer => IsResponseInput(steer.Input, ResponseId)))
                    recoveredResponse = ResponseId;
                if (AwaitingStatus && (world.Chat.GetBoolean(GreetingPending) || WaitingForCharacters))
                {
                    // Repair older saves that could hold the Room while Copilot itself was waiting for the Room.
                    if (QueuedResponseId.Length == 0) state["queued_response_id"] = ResponseId;
                    state.Remove("awaiting_status");
                    world.Save();
                    world.Pacing.Changed();
                }
                RestoreReadiness();
                if (state.GetArray("visits").Count == 0 && (ensemble is null || Scene.Length > 0 && CanRead(Scene)))
                {
                    RecordView(ensemble is null ? Room : Scene, "copilot_scene");
                    world.Save();
                }
                Refresh();
                if (!state.GetBoolean("started"))
                {
                    session.QueueSteer("copilot-start", new() { ["role"] = "user",
                        ["content"] = "The player has opened this room. Continue from its current state." }, signal: false);
                    state["started"] = true;
                    world.Save();
                }
                Wake();
            }
        }

        public void Refresh()
        {
            lock (world.RoomGate)
            {
                following = false;
                if (ensemble is not null && Scene.Length > 0 && !CanRead(Scene)) Show("");
                else EmitState();
            }
        }

        public void ShowCamera(string request)
        {
            lock (world.RoomGate)
            {
                if (closed || ensemble is null) throw new InvalidOperationException("Copilot has no room camera.");
                following = true;
                engine.EmitEnsembleChat(ensemble, Scene, request, camera: true);
            }
        }

        public void StopFollowing()
        {
            lock (world.RoomGate) following = false;
        }

        public bool SceneRemoved(string removed)
        {
            lock (world.RoomGate)
            {
                if (Scene != removed) return false;
                Show("");
                return following;
            }
        }

        private void EmitState()
        {
            var focused = ensemble is not null && Scene.Length > 0 && CanRead(Scene) ? ensemble.Chat(Scene) : null;
            var latest = focused?.GetArray("messages").OfType<JsonObject>().LastOrDefault(EnsembleConversation.IsMessage);
            var text = latest.GetString("content");
            var previewLength = Math.Min(300, text.Length);
            if (previewLength < text.Length && char.IsHighSurrogate(text[previewLength - 1])) previewLength--;
            var preview = text[..previewLength];
            var timing = latest is null ? null : world.Pacing.AnimateMessage(new() { ["id"] = latest.GetString("id") });
            engine.Emit(new()
            {
                ["kind"] = "copilot_state", ["chat"] = Room, ["preset"] = world.PresetId, ["enabled"] = true,
                ["scene"] = Scene, ["scene_name"] = focused.GetString("name"), ["preview"] = preview,
                ["preview_id"] = latest.GetString("id"),
                ["preview_reveal_ms"] = timing.GetInt32("reveal_ms") > 0
                    ? Math.Min(timing.GetInt32("reveal_ms"), world.Pacing.RevealDuration(preview)) : 0,
                ["preview_elapsed_ms"] = timing?["reveal_elapsed_ms"]?.DeepClone(),
                ["working"] = working, ["awaiting_status"] = AwaitingStatus,
                ["response_started"] = AwaitingStatus && ResponseId == startedResponse,
                ["waiting_for_characters"] = WaitingForCharacters,
                ["readiness_stalled"] = ReadinessStalled,
                ["response_queued"] = QueuedResponseId.Length > 0,
                ["response_acknowledged"] = state.GetBoolean("response_acknowledged"),
                ["status"] = state.GetString("status"), ["status_id"] = state.GetString("status_id"),
                ["status_style"] = state.GetString("status_style", "compact"),
                ["status_reveal_ms"] = state.GetInt32("status_reveal_ms"),
                ["status_elapsed_ms"] = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() -
                    (state["status_started_ms"]?.GetValue<long>() ?? 0)),
                ["question"] = RoomPacing.PresentQuestion(Question),
                ["notice"] = notice
            });
        }

        private (string Text, JsonObject? Question) ReadSubmission(JsonObject command, bool hasFiles)
        {
            if (closed || !world.CopilotEnabled || command.GetString("chat") != Room ||
                command.GetString("preset", world.PresetId) != world.PresetId)
                throw new InvalidOperationException("The active Copilot room has changed.");
            if (world.Pacing.EnvironmentQuestion is not null)
                throw new InvalidOperationException("Answer the room question before messaging Copilot.");
            var questionId = command.GetString("question");
            var question = Question;
            if (questionId != question.GetString("id"))
                throw new InvalidOperationException("The Copilot question has changed.");
            var text = RoomPacing.ReadAnswer(command, question);
            if (text.Length > 16000 || text.Length == 0 && !hasFiles)
                throw new ArgumentException("Enter a message of up to 16,000 characters or attach a file.");
            return (text, question);
        }

        public async Task SubmitWithAttachments(JsonObject command, CancellationToken token)
        {
            lock (world.RoomGate) ReadSubmission(command, hasFiles: true);
            var context = Context("copilot");
            context["locale"] = engine.PluginLocale(command);
            var files = await engine.PrepareAttachments(command.GetArray("attachments"), context, token);
            token.ThrowIfCancellationRequested();
            Submit(command, files);
        }

        public void Submit(JsonObject command, JsonArray? files = null)
        {
            lock (world.RoomGate)
            {
                var (text, question) = ReadSubmission(command, files is { Count: > 0 });
                Volatile.Read(ref engine.roomActivity)?.MarkSceneProgress();
                var questionId = question.GetString("id");
                var responseId = WorkspaceIds.New();
                var direction = question is null
                    ? "Private message from the player:\n" + text
                    : "The player answered this story question.\n" + JsonValues.Serialize(new JsonObject
                    { ["question"] = question.GetString("question"), ["answer"] = text });
                var input = new JsonObject { ["role"] = "user", ["content"] = direction +
                    $"\nCurrent response_id: {responseId}. Reply promptly with update_copilot_status in full mode. Send one in-story message if needed, then immediately call resume_room with this response_id before waiting for anyone else.",
                    ["_copilot_response_id"] = responseId,
                    ["attachments"] = files?.DeepClone() };
                session.QueueSteer(questionId.Length > 0 ? "copilot-answer-" + questionId : "copilot-steer-" + JsonValues.NewId(), input);
                state.Remove("question");
                var waiting = WaitingForCharacters || world.Chat.GetBoolean(GreetingPending);
                if (waiting || QueuedResponseId.Length > 0) state["queued_response_id"] = responseId;
                if (!waiting) ActivateResponse(responseId);
                world.Save();
                world.Pacing.Changed();
                notice = "";
                EmitState();
                if (command.GetString("request") is { Length: > 0 } request)
                    engine.Emit(new() { ["kind"] = "copilot_input_accepted", ["request"] = request, ["chat"] = Room });
                Wake();
            }
        }

        public void Observe(string chat, JsonObject message, bool ownPost = false)
        {
            lock (world.RoomGate)
            {
                if (closed || !CanRead(chat) || !EnsembleConversation.IsMessage(message)) return;
                if (Scene == chat) EmitState();
                if (ownPost) return;
                var id = message.GetString("id");
                if (id.Length == 0) return;
                var input = ensemble is not null ? ensemble.SteerInput(chat, message) :
                    new JsonObject { ["role"] = "user", ["content"] = "New scene activity:\n" + JsonValues.Serialize(new JsonObject
                        { ["from"] = message.GetString("speaker", "ChatAgent"), ["message"] = message.GetString("content") }) };
                session.QueueSteer("copilot-scene-" + id, input, signal: false);
                if (Question is null) Wake();
            }
        }

        public void RefreshPreview(string chat)
        {
            lock (world.RoomGate)
                if (!closed && Scene == chat) EmitState();
        }

        public bool Mail(string id, JsonObject input)
        {
            lock (world.RoomGate)
            {
                if (closed) return false;
                session.QueueSteer(id, input, signal: input.GetBoolean("_room_interrupt"));
                if (Question is null) Wake();
                return true;
            }
        }

        public void Wake() => wake.Writer.TryWrite(true);

        public bool IsIdle => !closed && world.CopilotEnabled && !working && !AwaitingStatus &&
            !WaitingForCharacters && Question is null && !world.Chat.GetBoolean(GreetingPending) &&
            !session.PendingSteers().Any();

        private void ActivateResponse(string id)
        {
            state["awaiting_status"] = true;
            state["response_id"] = id;
            state.Remove("response_acknowledged");
            state.Remove("response_posted");
        }

        private static bool IsResponseInput(JsonObject input, string id) =>
            input.GetString("_copilot_response_id") is { Length: > 0 } response ? response == id :
                input.GetString("content").Contains($"\nCurrent response_id: {id}. Reply promptly with update_copilot_status", StringComparison.Ordinal);

        private void StartResponse(IEnumerable<JsonObject> inputs)
        {
            lock (world.RoomGate)
            {
                var id = ResponseId;
                if (closed || !AwaitingStatus || id == startedResponse ||
                    id != recoveredResponse && !inputs.Any(input => IsResponseInput(input, id))) return;
                startedResponse = id;
                recoveredResponse = "";
                if (QueuedResponseId == id)
                {
                    state.Remove("queued_response_id");
                    world.Save();
                }
                EmitState();
            }
        }

        private async Task Listen()
        {
            var token = lifetime.Token;
            try
            {
                await foreach (var _ in wake.Reader.ReadAllAsync(token))
                {
                    if (engine.agentSessions.ForegroundToken().IsCancellationRequested) continue;
                    string response;
                    string context;
                    lock (world.RoomGate)
                    {
                        if (closed || !world.CopilotEnabled || Question is not null || WaitingForCharacters || world.Chat.GetBoolean(GreetingPending)) continue;
                        if (PromoteQueuedResponse())
                        {
                            world.Save();
                            world.Pacing.Changed();
                        }
                        if (Volatile.Read(ref engine.routing).For("chat") is not { Url.Length: > 0, Model.Length: > 0 }) continue;
                        engine.ReadRoomHooks(session, "copilot");
                        if (!AwaitingStatus && !session.PendingSteers().Any()) continue;
                        ended = false;
                        working = true;
                        notice = "";
                        response = AwaitingStatus ? ResponseId : "";
                        context = ensemble is null ? "" : ensemble.AgentDirectory() + "\n" + ensemble.GroupGuidance(PlayerId);
                        if (response.Length > 0)
                            context += $"\nRoom responses are waiting on you. Current response_id: {response}. Reply, optionally make one in-story post, and call resume_room immediately.";
                        EmitState();
                    }
                    try
                    {
                        var reply = await actor.Run("Continue your scene using new events and direction from your inbox.", token,
                            inputRole: "system", privateInput: true, turnInstructions: context,
                            finishAfterTool: () => ended, terminalTools: response.Length > 0 ? ResponseEndTools : EndTools);
                        lock (world.RoomGate)
                        {
                            // Steer can replace the response while this same Agent turn is running.
                            if (closed || !OwnsResponse(startedResponse)) continue;
                            if (!state.GetBoolean("response_acknowledged") && !string.IsNullOrWhiteSpace(reply))
                            {
                                reply = reply.Trim();
                                if (reply.Length > 1200)
                                    reply = reply[..(char.IsHighSurrogate(reply[1199]) ? 1199 : 1200)];
                                UpdateStatus(reply, "full", startedResponse);
                            }
                            if (!state.GetBoolean("response_acknowledged")) notice = "Copilot finished without replying.";
                            FinishResponse();
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested || engine.agentSessions.ForegroundToken().IsCancellationRequested) { }
                    catch (Exception error)
                    {
                        lock (world.RoomGate)
                        {
                            notice = error.Message;
                            if (!closed && (OwnsResponse(startedResponse) || OwnsResponse(response))) FinishResponse();
                        }
                    }
                    finally
                    {
                        lock (world.RoomGate)
                        {
                            working = false;
                            if (traceChanged)
                            {
                                try
                                {
                                    world.Save();
                                    traceChanged = false;
                                }
                                catch (IOException error) { notice = error.Message; }
                            }
                            currentTrace.Clear();
                            if (!closed) EmitState();
                        }
                        Volatile.Read(ref engine.roomActivity)?.CheckIdle();
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || engine.agentSessions.ForegroundToken().IsCancellationRequested) { }
        }

        private AgentSkill ChatSkill()
        {
            var tools = new JsonArray(EnsembleConversation.ListChatsTool(), ChatHistory.Tool(),
                EnsembleConversation.ChatSendTool(), EnsembleConversation.SendMessageTool(),
                RoomPacing.Tool("Pause the entire room for a consequential decision and offer distinct choices. Acknowledge the answer promptly and call resume_room when your response is complete."),
                Tools.Define("update_copilot_status",
                    "Show a private status. Use compact for up to four lines and 280 characters, or full for a reply (up to 1,200 characters) that briefly pauses the story for reading. Include the current response_id when replying to a player message or answer. Pass empty compact text to clear the status.",
                    new() { ["text"] = Tools.String(), ["style"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("compact", "full") },
                        ["response_id"] = Tools.String() }, "text", "style"),
                Tools.Define("resume_room", "Call this immediately after the full reply and one optional in-story post. The Room can then resume after the reading grace period. Copilot waits only for enabled characters to confirm readiness. Call this before waiting for another Agent or asking a new question.",
                    new() { ["response_id"] = Tools.String() }, "response_id"));
            if (ensemble is not null)
            {
                tools.AddNode(EnsembleConversation.ParticipationTool());
                tools.AddNode(EnsembleConversation.JoinTool());
                tools.AddNode(EnsembleConversation.LeaveTool());
                tools.AddNode(Tools.Define("show_chat", "Show the player a chat they are currently able to participate in.", new()
                    { ["chat"] = Tools.String() }, "chat"));
            }
            return new("ensemble-chats", "Play the player character in this room and ask for important decisions.", tools,
                (tool, args, token) =>
                {
                    lock (world.RoomGate)
                    {
                        token.ThrowIfCancellationRequested();
                        if (closed || !world.CopilotEnabled || Question is not null || WaitingForCharacters)
                            throw new UnauthorizedAccessException("Copilot is waiting for the player or the room's characters.");
                        if (AwaitingStatus && startedResponse != ResponseId && tool is ("chat_send" or "send_message" or "chat_join" or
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
                            "chat_send" when CanRead(chat) => Post(chat, AgentMessageAttachments.PublicText(args)),
                            "send_message" => engine.SendRoomAgentMessage(PlayerId, args.GetString("to"), EnsembleConversation.Text(args)),
                            "ask_question" => Ask(args),
                            "update_copilot_status" => UpdateStatus(args.GetString("text"),
                                args.GetString("style", AwaitingStatus ? "full" : "compact"), args.GetString("response_id")),
                            "resume_room" => ResumeRoom(args.GetString("response_id")),
                            _ => throw new UnauthorizedAccessException("Choose a chat where the player can participate.")
                        };
                        return Task.FromResult<JsonNode?>(result);
                    }
                }, Required: true);
        }

        private JsonObject UpdateStatus(string text, string style, string responseId)
        {
            text = text.ReplaceLineEndings("\n").Trim();
            if (style is not ("compact" or "full")) throw new ArgumentException("Choose compact or full.");
            var full = style == "full";
            if (full && text.Length is 0 or > 1200)
                throw new ArgumentException("Keep the full Copilot reply to 1–1,200 characters.");
            if (!full && (text.Length > 280 || text.Count(character => character == '\n') > 3))
                throw new ArgumentException("Keep the Copilot update to four lines and 280 characters.");
            if (AwaitingStatus && (text.Length == 0 || responseId != ResponseId))
                throw new ArgumentException("Acknowledge the current player input with a nonempty status and its response_id.");
            var changed = state.GetString("status") != text || state.GetString("status_style", "compact") != style ||
                AwaitingStatus && !state.GetBoolean("response_acknowledged");
            if (changed)
            {
                if (StatusRemaining > 0 && (!full || !AwaitingStatus || state.GetBoolean("response_acknowledged")))
                    return new() { ["updated"] = false, ["reading"] = true };
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var reveal = world.Pacing.RevealDuration(text);
                var status = RecordStatus(text, style);
                state["status"] = text;
                state["status_id"] = status;
                state["status_style"] = style;
                state["status_reveal_ms"] = reveal;
                state["status_started_ms"] = now;
                state["status_read_until_ms"] = full ? now + reveal + 750 : 0;
                if (AwaitingStatus && full) state["response_acknowledged"] = true;
                world.Save();
                world.Pacing.Changed();
                EmitState();
            }
            return new() { ["updated"] = true };
        }

        private JsonObject ResumeRoom(string responseId)
        {
            if (!AwaitingStatus || responseId != ResponseId)
                throw new InvalidOperationException("Use the current player input's response_id.");
            if (!state.GetBoolean("response_acknowledged"))
                throw new InvalidOperationException("Reply to the player with update_copilot_status in full mode before resuming the Room.");
            FinishResponse();
            return new() { ["resumed"] = true, ["waiting_for_characters"] = WaitingForCharacters };
        }

        private bool OwnsResponse(string responseId) => responseId.Length > 0 && AwaitingStatus && responseId == ResponseId;

        private void FinishResponse()
        {
            var id = ResponseId;
            var sharedResponse = state.GetBoolean("response_acknowledged");
            state.Remove("awaiting_status");
            state.Remove("response_id");
            state.Remove("queued_response_id");
            state.Remove("response_acknowledged");
            state.Remove("response_posted");
            startedResponse = "";
            recoveredResponse = "";
            if (sharedResponse) RequestCharacterReadiness(id);
            world.Save();
            world.Pacing.Changed();
            ended = true;
            EmitState();
        }

        private JsonObject Ask(JsonObject args)
        {
            if (AwaitingStatus)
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
                ["reminder"] = "When the player answers, send a full reply, make one in-story post if needed, then call resume_room immediately." };
        }

        private JsonObject Move(string chat, bool join, string note)
        {
            var result = ensemble!.ChangePresence(PlayerId, chat, join, note, engine.PublishPresence);
            if (result.GetBoolean("changed"))
            {
                if (join) Show(chat);
                else if (Scene == chat) Show("");
                else
                {
                    RecordView(Scene, "copilot_location");
                    world.Save();
                }
            }
            return result;
        }

        private JsonObject Show(string chat)
        {
            if (Scene != chat)
            {
                state["scene"] = chat;
                RecordView(chat, "copilot_scene");
                world.Save();
                if (following) engine.EmitEnsembleChat(ensemble!, chat, "", camera: true);
                EmitState();
            }
            return new() { ["shown"] = true, ["chat"] = chat };
        }

        private JsonObject Post(string chat, string text)
        {
            if (AwaitingStatus)
            {
                if (!state.GetBoolean("response_acknowledged"))
                    throw new InvalidOperationException("Send the full private reply before taking an in-story action.");
                if (state.GetBoolean("response_posted"))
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
                if (Scene.Length == 0 || !CanRead(Scene)) Show(chat);
                engine.PostEnsembleMessage(chat, ensemble.Post(chat, PlayerId, "user", text, copilot: true));
            }
            ended = !AwaitingStatus;
            var result = new JsonObject { ["sent"] = true, ["chat"] = chat };
            if (AwaitingStatus)
            {
                state["response_posted"] = true;
                world.Save();
                result["next_action"] = "Call resume_room now, then wait for the scene to respond.";
            }
            return result;
        }

        public void Dispose()
        {
            lock (world.RoomGate) closed = true;
            lifetime.Cancel();
            worker.GetAwaiter().GetResult();
            searchSession.Dispose();
            session.Dispose();
            lifetime.Dispose();
        }
    }
}
