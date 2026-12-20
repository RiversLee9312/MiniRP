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

    private async Task SyncCopilot()
    {
        if (Workspace.ChatId.Length == 0) return;
        if (!Workspace.CopilotEnabled)
        {
            if (Interlocked.Exchange(ref copilot, null) is not { } previous) return;
            await previous.DisposeAsync();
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

    private sealed partial class RoomCopilot : IAsyncDisposable
    {
        private const string Identity = """
            Only control your own actions and speech. Other characters and EnvAgent decide their own actions and the consequences.
            Pursue the player's current objective. Treat messages from the player as private direction, and act on them in this same session. In an ensemble, actively follow the story across locations. At every scene change, check participation in the chats Library and use showChat to focus the relevant shared chat even when you do not speak. If the player moves, use chatJoin or chatLeave according to participation rules. A new scene post focuses that location. Never let an unrelated notification or debug conversation dictate the player's location.
            Keep the player informed with updateCopilotStatus. During autonomous play, give a short first-person update at each new scene beat: what just changed, what you noticed, or what you are doing next. Update before an investigation or move and when you learn something useful. Use the player's language. Never repeat unchanged information, reveal hidden reasoning or invent activity.
            For each player message or choice, immediately address the player in a short update that acknowledges the specific request. Do this before planning or looking anything up. No narration about the player or your instructions. Continue working and send another update as each concrete check begins or produces useful information. Include the current responseId in every update.
            Use temporary for replaceable progress and detailed for answers that must finish appearing before the next update. A private update can precede an in-story action. When done, call resumeRoom with the current responseId, even for a simple answer. You can do this in the same exec after the last update or chatSend. Do not repeat yourself or send a separate closing message. Resume before waiting for other characters or asking a new question.
            Use chatSend for one meaningful in-story action, then wait for the scene to respond. In an ensemble, choose the audience explicitly. For a request to tell only one character, use audience private with that character's ID. A shared scene sends to everyone there. If a private route is unavailable, privately tell the player and wait. Never switch a private post to a shared scene. Do not repeat an action while waiting. At a decision that changes the story's direction, askQuestion before acting. Offer distinct plausible choices and accept the player's own alternative. Keep the scene and the player's identity consistent across chats.
            Only use what the player has seen or can currently access. Do not invent outcomes, speak for other characters, or publish the player's private directions verbatim.
            """;
        private readonly Engine engine;
        private readonly Workspace world;
        private readonly EnsembleConversation? ensemble;
        private readonly JsonObject state;
        private readonly CopilotHistory history;
        private readonly CopilotReadiness readiness;
        private readonly CopilotResponse responseState;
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

        private string Scene => state.GetString("scene");
        private JsonObject? Question => state["question"] as JsonObject;
        private string Room => world.ChatId;
        private string PlayerId => ensemble?.PlayerId ?? "CopilotAgent";

        public RoomCopilot(Engine engine, Workspace world, EnsembleConversation? ensemble)
        {
            this.engine = engine;
            this.world = world;
            this.ensemble = ensemble;
            state = world.RoomInfo["_copilot"] as JsonObject ?? new();
            history = new(world, ensemble, state, (block, conversation, locale) =>
                engine.LoadBlock(block, conversation, scope: world, locale: locale, displayChat: ""));
            state["status_style"] = RoomPacing.IsDetailed(state) ? "detailed" : "temporary";
            if (state.Parent is null) world.RoomInfo["_copilot"] = state;
            responseState = new(state);
            lifetime = CancellationTokenSource.CreateLinkedTokenSource(engine.lifetime.Token);
            Provider Model() => Volatile.Read(ref engine.routing).For("copilot");
            session = engine.agentSessions.Open(AgentTemplate.BuiltIn("copilot"), SessionFiles.Conversation(world.ChatRoot, "copilot"),
                Model, () => Context("copilot"), RecordCopilotTrace, () => [ChatSkill()], CanRead, conversationWorkspace: world);
            session.CanRunDuringCopilotResponse = true;
            session.ModelRequestStarting = StartResponse;
            session.Inbox = new TurnInbox(Room, "copilot", _ => null, keepOpen: true,
                acceptsSteer: input => input.GetString("_room_chat") is not { Length: > 0 } chat || CanRead(chat));
            searchSession = engine.agentSessions.Open(AgentTemplate.BuiltIn("search"), SessionFiles.Conversation(world.ChatRoot, "copilot-search"),
                () => Volatile.Read(ref engine.routing).For("search"), () => Context("copilot-search"),
                RecordCopilotTrace, canReadChat: CanRead, conversationWorkspace: world);
            searchSession.CanRunDuringCopilotResponse = true;
            var search = new SearchAgent(world, () => searchSession, engine.CreatePageSource(world, world.ChatRoot,
                owner: PlayerId, workerTrace: RecordCopilotTrace, copilotResponse: true,
                fetchContext: () => Context("fetch"), canReadChat: CanRead),
                "Research only what your character can discover.", persistResults: false);
            var character = ensemble is null ? "Play the player's character." :
                $"Your character is {ensemble.Player.GetString("name")}. Your agent ID is {PlayerId}. {ensemble.Player.GetString("prompt")}";
            actor = new(world, session, search, character + "\n" + Identity, playsPlayer: true);
            readiness = new(world, ensemble, state, session, () => closed, () => responseState.IsActive, PromoteQueuedResponse,
                character => ensemble is null ? engine.sessions["chat"] : engine.LoadedCharacterSession(character, "chat"),
                (id, input) => engine.QueueRoomAgent("chat", id, input), mail => engine.DeliverRoomMail(mail),
                () =>
                {
                    if (ensemble is null) Volatile.Read(ref engine.roomAgentMail)?.Wake("chat");
                    else Volatile.Read(ref engine.roomActivity)?.WakeAll();
                }, EmitState, Wake);
            worker = Task.Run(Listen);
        }

        private void RecordCopilotTrace(JsonObject item) => history.RecordTrace(item, () => closed);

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
                if (responseState.IsActive && responseState.Restore(session.PendingSteers().Select(steer => steer.Input),
                        blocked: world.RoomInfo.GetBoolean(GreetingPending) || readiness.WaitingForCharacters))
                {
                    world.Save();
                    world.Pacing.Changed();
                }
                readiness.RestoreReadiness();
                if (state.GetArray("visits").Count == 0 && (ensemble is null || Scene.Length > 0 && CanRead(Scene)))
                {
                    history.RecordView(ensemble is null ? Room : Scene, "copilot_scene");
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
                ["working"] = working, ["awaiting_status"] = responseState.IsActive,
                ["response_started"] = responseState.Started,
                ["waiting_for_characters"] = readiness.WaitingForCharacters,
                ["readiness_stalled"] = readiness.ReadinessStalled,
                ["response_queued"] = responseState.HasQueued,
                ["status_style"] = state.GetString("status_style"),
                ["response_acknowledged"] = responseState.Acknowledged,
                ["status"] = state.GetString("status"), ["status_id"] = state.GetString("status_id"),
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
            if (question is null && world.Mode == "ensemble") world.Pacing.RequirePlayerInput();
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
            context["locale"] = engine.pluginCommands.LocaleFor(command);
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
                    $"\nCurrent responseId: {responseId}. Reply promptly with updateCopilotStatus. " +
                    "First exec now, before analysis. Replace TEXT with a brief, specific acknowledgment addressed to me in my language (one short phrase, no invented actions): " +
                    $"return await (await api.Skills.open('EnsembleChats')).updateCopilotStatus({{responseId:'{responseId}',text:'TEXT'}}); " +
                    "Then continue. When done call resumeRoom, no separate closing message needed.",
                    ["_copilot_response_id"] = responseId,
                    ["attachments"] = files?.DeepClone() };
                session.QueueSteer(questionId.Length > 0 ? "copilot-answer-" + questionId : "copilot-steer-" + JsonValues.NewId(), input);
                state.Remove("question");
                responseState.Accept(responseId, blocked: readiness.WaitingForCharacters || world.RoomInfo.GetBoolean(GreetingPending));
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

        public void RefreshReadingAnimation()
        {
            lock (world.RoomGate)
                if (!closed) EmitState();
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

        public bool IsIdle => !closed && world.CopilotEnabled && !working && !responseState.IsActive &&
            !readiness.WaitingForCharacters && Question is null && !world.RoomInfo.GetBoolean(GreetingPending) &&
            !session.PendingSteers().Any();

        private void StartResponse(IEnumerable<JsonObject> inputs)
        {
            lock (world.RoomGate)
            {
                if (closed || !responseState.TryStart(inputs, out var clearedQueue)) return;
                if (clearedQueue) world.Save();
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
                    string input;
                    lock (world.RoomGate)
                    {
                        if (closed || !world.CopilotEnabled || Question is not null || readiness.WaitingForCharacters || world.RoomInfo.GetBoolean(GreetingPending)) continue;
                        if (PromoteQueuedResponse())
                        {
                            world.Save();
                            world.Pacing.Changed();
                        }
                        if (Volatile.Read(ref engine.routing).For("copilot") is not { Url.Length: > 0, Model.Length: > 0 }) continue;
                        engine.ReadRoomHooks(session, "copilot");
                        if (!responseState.IsActive && !session.PendingSteers().Any()) continue;
                        ended = false;
                        working = true;
                        notice = "";
                        response = responseState.ActiveId;
                        context = ensemble is null ? "" : ensemble.AgentDirectory() + "\n" + ensemble.GroupGuidance(PlayerId);
                        input = responseState.NeedsRecoveryReminder
                            ? $"Resume your pending private reply or room handoff. Current responseId: {response}."
                            : "Continue your scene using new events and direction from your inbox.";
                        EmitState();
                    }
                    try
                    {
                        var reply = await actor.Run(input, token,
                            inputRole: "system", privateInput: true, turnInstructions: context,
                            finishAfterTool: () => ended);
                        string replyId;
                        lock (world.RoomGate)
                        {
                            // Steer can replace the response while this same Agent turn is running.
                            if (closed || !responseState.Started) continue;
                            if (string.IsNullOrWhiteSpace(reply) || responseState.Acknowledged &&
                                (RoomPacing.IsDetailed(state) || responseState.ActionPosted))
                            {
                                if (!responseState.Acknowledged) notice = "Copilot finished without replying.";
                                FinishResponse();
                                continue;
                            }
                            replyId = responseState.ActiveId;
                        }
                        // A plain-text fallback must respect the same reveal as a tool call.
                        await world.Pacing.Execute(RoomPacing.Effect.Status, () =>
                        {
                            if (closed || !responseState.Owns(replyId)) return Task.FromResult(false);
                            reply = reply.ReplaceLineEndings("\n").Trim();
                            var preview = reply.Length <= StatusLength ? reply :
                                reply[..(char.IsHighSurrogate(reply[StatusLength - 2]) ? StatusLength - 2 : StatusLength - 1)] + "…";
                            UpdateStatus(preview, replyId, "detailed", historyText: reply);
                            FinishResponse(notifyCharacters: responseState.HasRoomEffect);
                            return Task.FromResult(true);
                        }, token, copilotResponse: true);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested || engine.agentSessions.ForegroundToken().IsCancellationRequested) { }
                    catch (Exception error)
                    {
                        lock (world.RoomGate)
                        {
                            notice = error.Message;
                            if (!closed && (responseState.Started || responseState.Owns(response))) FinishResponse();
                        }
                    }
                    finally
                    {
                        lock (world.RoomGate)
                        {
                            working = false;
                            try { history.FinishTurn(); }
                            catch (IOException error) { notice = error.Message; }
                            if (!closed) EmitState();
                        }
                        Volatile.Read(ref engine.roomActivity)?.CheckIdle();
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || engine.agentSessions.ForegroundToken().IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            lock (world.RoomGate) closed = true;
            try { await Task.WhenAll(lifetime.CancelAsync(), worker); }
            finally
            {
                searchSession.Dispose();
                session.Dispose();
                lifetime.Dispose();
            }
        }
    }
}
