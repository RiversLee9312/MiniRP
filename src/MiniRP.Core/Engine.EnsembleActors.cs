using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private Dictionary<string, RoomCharacter> roomCharacters = new(StringComparer.Ordinal);
    private RoomActivity? roomActivity;
    private CancellationTokenSource? preparingRoom;

    internal AgentSession? LoadedCharacterSession(string participant, string role) =>
        Volatile.Read(ref roomCharacters).TryGetValue(participant, out var actor) ? actor.LoadedSession(role) : null;

    private void CloseRoomAgents()
    {
        Workspace.Pacing.StopObserving();
        Interlocked.Exchange(ref copilot, null)?.Dispose();
        Interlocked.Exchange(ref roomAgentMail, null)?.Dispose();
        Interlocked.Exchange(ref roomActivity, null)?.Stop();
        var closing = Interlocked.Exchange(ref roomCharacters, new(StringComparer.Ordinal));
        foreach (var actor in closing.Values) actor.Dispose();
    }

    private async Task PrepareRoom(Workspace workspace, EnsembleConversation room,
        Dictionary<string, RoomCharacter> characters, AgentSession environmentSession, bool newRoom, CancellationToken token)
    {
        foreach (var definition in room.Agents)
        {
            var id = definition.GetString("id");
            characters.Add(id, new(this, room, workspace, id, (recipient, delivery, input) =>
            {
                if (recipient == "EnvAgent")
                {
                    environmentSession.QueueSteer(delivery, input);
                    return true;
                }
                if (!room.IsEnabled(recipient) || !characters.TryGetValue(recipient, out var target)) return false;
                target.Steer(delivery, input);
                return true;
            }));
        }
        var greeting = workspace.ChatGreeting;
        var participants = characters.Values.Where(character => room.IsEnabled(character.Id)).ToArray();

        var ready = 0;
        var limits = plugins.RoomLoadingLimits(workspace.PresetId, participants.Select(character => character.Id));
        var declaredProgress = limits.Count > 0;
        long Maximum(string id) => limits.GetValueOrDefault(id, 100);
        var totalProgress = participants.Sum(character => Maximum(character.Id));
        var progress = new Dictionary<string, long>(StringComparer.Ordinal);
        var progressGate = new object();
        void EmitLoading(bool loading) => Emit(new()
        {
            ["kind"] = "room_loading", ["preset"] = workspace.PresetId, ["room"] = workspace.ChatId,
            ["value"] = loading, ["creating"] = newRoom, ["ready"] = ready, ["total"] = participants.Length,
            ["declared_progress"] = declaredProgress,
            ["progress"] = totalProgress == 0 ? 1d : progress.Values.Sum() / (double)totalProgress,
            ["messages"] = workspace.Config.GetObject("ensemble").GetArray("loading_messages").DeepClone()
        });
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(token);
        Volatile.Write(ref preparingRoom, preparation);
        async Task Together<T>(IEnumerable<T> work, Func<T, Task> run) => await Task.WhenAll(work.Select(async item =>
        {
            try { await run(item); }
            catch
            {
                await preparation.CancelAsync();
                throw;
            }
        }));

        var saved = false;
        try
        {
            EmitLoading(true);
            await Together(characters.Values, character => character.Initialize(preparation.Token));
            var pending = participants.Where(character => !character.IsReady(greeting)).ToArray();
            ready = participants.Length - pending.Length;
            foreach (var character in participants.Where(character => character.IsReady(greeting)))
                progress[character.Id] = Maximum(character.Id);
            EmitLoading(true);
            if (pending.Length == 0) return;
            if (!CanGreet) throw new InvalidOperationException("Configure a provider and model first.");
            if (newRoom)
            {
                workspace.Save();
                saved = true;
            }
            await Together(pending, async character =>
            {
                var maximum = Maximum(character.Id);
                await character.Prepare(greeting, maximum, limits.ContainsKey(character.Id), value =>
                {
                    lock (progressGate)
                    {
                        progress[character.Id] = value;
                        EmitLoading(true);
                    }
                }, preparation.Token);
                lock (progressGate)
                {
                    ready++;
                    progress[character.Id] = maximum;
                    EmitLoading(true);
                }
            });
        }
        catch
        {
            if (saved)
                await Index(workspace);
            throw;
        }
        finally
        {
            Volatile.Write(ref preparingRoom, null);
            EmitLoading(false);
        }
    }

    private sealed class RoomActivity(Engine engine, Workspace world, EnsembleConversation room, Dictionary<string, RoomCharacter> characters)
    {
        private const int MaxIdleNotifications = 2;
        private readonly CancellationTokenSource stopped = CancellationTokenSource.CreateLinkedTokenSource(engine.lifetime.Token);
        private CancellationTokenSource? turn;
        private readonly Dictionary<string, JsonObject> thinking = new(StringComparer.Ordinal);
        private readonly List<CancellationTokenSource> retired = [];
        private Task workers = Task.CompletedTask;
        private bool closing;
        private int idleNotifications;

        public void MarkSceneProgress()
        {
            lock (room.SyncRoot) idleNotifications = 0;
        }

        public void CheckIdle()
        {
            lock (room.SyncRoot)
            {
                if (closing || !ReferenceEquals(this, Volatile.Read(ref engine.roomActivity)) ||
                    idleNotifications >= MaxIdleNotifications || !world.CopilotEnabled || world.Pacing.IsPaused ||
                    engine.agentSessions.ForegroundToken().IsCancellationRequested ||
                    Volatile.Read(ref engine.copilot)?.IsIdle != true ||
                    Volatile.Read(ref engine.roomAgentMail)?.IsIdle("env") != true ||
                    Volatile.Read(ref engine.routing).For("env") is not { Url.Length: > 0, Model.Length: > 0 } ||
                    characters.Values.Any(character => character.HasWork)) return;

                var environment = engine.sessions["env"];
                if (InteractiveRun.IsPending(environment) || AgentSession.HasPendingSteers(environment.Db)) return;

                // An idle notification can itself produce another quiet turn. Allow one follow-up per scene beat.
                engine.QueueRoomAgent("env", "room-idle-" + JsonValues.NewId(), new()
                {
                    ["_notification_type"] = "room_idle", ["role"] = "system", ["_harness_hidden"] = true,
                    ["content"] = idleNotifications == 0
                        ? "The room is idle. All characters, Copilot, and EnvAgent are idle, and playback is not paused. Use a room tool to advance the current scene or send a message to a character who can take the next action. Give the player a natural opening without inventing their decision."
                        : "The room is still idle after the previous notification. No agent is working, and nothing is pausing playback. If you were waiting for an agent or event, use a room tool to create the next playable beat or send a concrete prompt to a character. If a player decision is required, ask the player through ask_question when available."
                });
                idleNotifications++;
            }
        }

        public void Start()
        {
            lock (room.SyncRoot)
            {
                room.RestoreRoomMail(EnsembleConversation.EnvironmentAgent, engine.sessions["env"]);
                foreach (var character in characters.Values)
                {
                    room.RestoreDeliveries(character.Id, character.Session);
                    if (room.IsEnabled(character.Id)) room.RestoreRoomMail(character.Id, character.Session);
                }
            }
            workers = Task.WhenAll(characters.Values.Select(character => Task.Run(() => character.Listen(this, stopped.Token))));
        }

        public void WakeAll(bool checkIdle = true)
        {
            foreach (var character in characters.Values) character.Wake();
            if (checkIdle) CheckIdle();
        }

        public void Report(Workspace workspace, string scene, string participant, string name, bool running)
        {
            lock (room.SyncRoot)
            {
                if (running && participant != EnsembleConversation.EnvironmentAgent &&
                    (scene.Length > 0 && !room.IsActive(scene) || !room.CanPost(participant))) return;
                var item = new JsonObject
                {
                    ["kind"] = "ensemble_activity", ["preset"] = workspace.PresetId, ["chat"] = workspace.ChatId,
                    ["conversation"] = scene, ["participant"] = participant, ["speaker"] = name, ["running"] = running
                };
                if (running) thinking[participant] = item;
                else thinking.Remove(participant);
                engine.Emit(item);
            }
        }

        public JsonArray Snapshot(string? scene = null)
        {
            lock (room.SyncRoot)
                return new JsonArray(thinking.Values.Where(item =>
                    (scene is null || item.GetString("conversation") == scene) &&
                    (item.GetString("conversation").Length == 0 || room.IsActive(item.GetString("conversation"))))
                    .Select(JsonValues.Clone).ToArray());
        }

        public void Publish(string scene, JsonObject item, string interaction = "", string? locale = null)
        {
            lock (room.SyncRoot)
            {
                if (closing || stopped.IsCancellationRequested) return;
                foreach (var member in item.GetArray("_deliver_to").Select(target => JsonValues.GetText(target)))
                {
                    Send(member, EnsembleConversation.DeliveryId(item), room.SteerInput(scene, item, interaction, locale));
                }
            }
        }

        public bool Send(string participant, string id, JsonObject input)
        {
            lock (room.SyncRoot)
            {
                if (closing || !room.IsEnabled(participant))
                    return false;
                if (participant == room.PlayerId)
                {
                    if (Volatile.Read(ref engine.copilot)?.Mail(id, input) == true) return true;
                    if (input["_agent_message"] is JsonObject direct)
                    {
                        var sender = direct.GetString("sender");
                        engine.Emit(new() { ["kind"] = "player_agent_message", ["chat"] = engine.Workspace.ChatId,
                            ["preset"] = engine.Workspace.PresetId, ["id"] = id,
                            ["sender"] = room.HasAgent(sender) ? room.Agent(sender).GetString("name") : sender,
                            ["text"] = direct.GetString("text") });
                    }
                    return true;
                }
                if (!characters.TryGetValue(participant, out var character)) return false;
                character.Steer(id, input);
                return true;
            }
        }

        public CancellationToken TurnToken()
        {
            lock (room.SyncRoot)
                return (turn ??= CancellationTokenSource.CreateLinkedTokenSource(stopped.Token)).Token;
        }

        public JsonObject RequestLifecycle(string member, bool enable, string message)
        {
            lock (room.SyncRoot)
            {
                if (closing || !characters.TryGetValue(member, out var character))
                    throw new InvalidOperationException("The character's room worker is unavailable.");
                return character.RequestLifecycle(enable, message);
            }
        }

        public void Cancel()
        {
            lock (room.SyncRoot)
            {
                if (closing) return;
                idleNotifications = MaxIdleNotifications;
                if (turn is { } cancelled)
                {
                    turn = null;
                    retired.Add(cancelled);
                    cancelled.Cancel();
                }
                foreach (var character in characters.Values) character.CancelLifecycle();
            }
        }

        public void Stop()
        {
            lock (room.SyncRoot) closing = true;
            stopped.Cancel();
            workers.GetAwaiter().GetResult();
            turn?.Dispose();
            foreach (var cancelled in retired) cancelled.Dispose();
            stopped.Dispose();
        }
    }

    /// <summary>Owns a character's durable chat and optional search sessions and a single model worker.</summary>
    private sealed partial class RoomCharacter : IDisposable
    {
        private readonly Engine engine;
        private readonly EnsembleConversation room;
        private readonly Workspace workspace;
        private readonly string name;
        private readonly string prompt;
        private readonly Func<string, string, JsonObject, bool> sendWhileOpening;
        private readonly Dictionary<string, JsonObject> currentTrace = new(StringComparer.Ordinal);
        private AgentSession? search;
        private string conversation = "";
        private bool opening;
        private Action<string, JsonObject>? posted;

        public string Id { get; }
        public AgentSession Session { get; private set; } = null!;
        private ChatAgent Agent { get; set; } = null!;
        public bool IsReady(string greeting) => Session.Db.Get("_room/ready") == "true" &&
            (greeting.Length == 0 || room.Opened(Id));

        public RoomCharacter(Engine engine, EnsembleConversation room, Workspace workspace, string participant,
            Func<string, string, JsonObject, bool> sendWhileOpening)
        {
            this.engine = engine;
            this.room = room;
            this.workspace = workspace;
            this.sendWhileOpening = sendWhileOpening;
            Id = participant;
            var definition = room.Agent(participant);
            name = definition.GetString("name");
            prompt = definition.GetString("prompt");
        }

        private JsonObject SendMessage(string sender, string recipient, string text) =>
            SendEnsembleAgentMessage(room, sender, recipient, text, PublishCharacterMail);

        private void PublishCharacterMail(JsonObject mail)
        {
            if (opening)
            {
                foreach (var recipient in mail.GetArray("recipients"))
                    sendWhileOpening(JsonValues.GetText(recipient), mail.GetString("id"), mail.GetObject("input"));
            }
            else engine.DeliverRoomMail(mail);
        }

        private void PublishCharacterPresence(JsonObject mail)
        {
            if (!opening) engine.PublishPresence(mail);
            else
                foreach (var recipient in mail.GetArray("recipients"))
                    sendWhileOpening(JsonValues.GetText(recipient), mail.GetString("id"), mail.GetObject("input"));
        }

        public async Task Initialize(CancellationToken token)
        {
            var chatStart = Task.Run(() => Session = ChatSession(), token);
            var searchStart = workspace.AgenticSearch ? Task.Run(() => SearchSession(), token) : Task.CompletedTask;
            await Task.WhenAll(chatStart, searchStart);
            var migration = "_room/shared-context";
            if (Session.Db.Get(migration) is null)
            {
                lock (room.SyncRoot) room.RestoreSharedContext(Id, Session);
                Session.Db.Write(migration, "1", internalWrite: true);
            }
            Agent = CreateAgent();
        }

        private AgentSession ChatSession() => engine.agentSessions.Open("chat", room.Database(Id, "chat"),
            () => Volatile.Read(ref engine.routing).For("chat"), () => Context("chat"), (item, info) => Record("chat", item, info),
            CharacterSkills, CanReadChat,
            conversationWorkspace: workspace);

        private ChatAgent CreateAgent()
        {
            var research = new SearchAgent(workspace, SearchSession, CreatePageSource(),
                "Research for " + name + ". " + prompt, () => RecentEnsembleChatReference(room, conversation));
            return new(workspace, Session, research, "Your character is " + name + ". Your agent ID is " + Id + ". " + prompt);
        }

        public async Task Prepare(string greeting, long maximum, bool declaredProgress, Action<long> progress, CancellationToken token)
        {
            string context;
            lock (room.SyncRoot) context = "Your chats: " + string.Join(", ", room.JoinedScenes(Id).Select(room.Name)) +
                "\n" + room.AgentDirectory() + "\n" + room.GroupGuidance(Id);
            if (greeting.Length > 0 && !room.Opened(Id))
            {
                await Run("", "", (_, _) => { }, token,
                    prepare: () => Agent.Prepare(context, greeting, maximum, declaredProgress, progress, token));
                room.ConfirmOpening(Id);
            }
            else
                await Agent.Prepare(context + "\n" + workspace.AgentPrompt("chat"), "", maximum, declaredProgress, progress, token);
            Session.Db.Write("_room/ready", "true", internalWrite: true);
        }

        public async Task Listen(RoomActivity activity, CancellationToken stopping)
        {
            wake.Writer.TryWrite(true);
            try
            {
                await foreach (var _ in wake.Reader.ReadAllAsync(stopping))
                while (!stopping.IsCancellationRequested && !engine.agentSessions.ForegroundToken().IsCancellationRequested)
                {
                    if (Volatile.Read(ref engine.routing).For("chat") is not { Url.Length: > 0, Model.Length: > 0 }) break;
                    JsonObject? input = null;
                    JsonObject? controls = null;
                    CancellationToken token;
                    lock (room.SyncRoot)
                    {
                        var state = room.CharacterState(Id);
                        if (state is "starting" or "stopping")
                            controls = room.Lifecycle(Id);
                        else if (state == "enabled")
                        {
                            engine.ReadRoomHooks(Session, "chat");
                            foreach (var (id, candidate) in Session.PendingSteers())
                            {
                                var source = candidate.GetString("_room_chat");
                                if (source.Length == 0 || room.IsMember(source, Id))
                                {
                                    input = candidate;
                                    break;
                                }
                                Session.DiscardSteer(id);
                            }
                        }
                        if (controls is null && input is null)
                        {
                            activity.CheckIdle();
                            break;
                        }
                        inFlight = input;
                        token = activity.TurnToken();
                    }
                    var scene = input.GetString("_room_chat");
                    try
                    {
                        engine.operationLocale.Value = AgentLanguage.Normalize(input.GetString("_room_locale"));
                        await Run(scene, controls is null ? "Process the messages in your inbox. Decide whether and where to respond."
                            : LifecyclePrompt(controls), (target, message) => engine.PostEnsembleMessage(target, message),
                            token, activity: activity, control: controls);
                        if (controls is null) Volatile.Read(ref engine.copilot)?.RemindReadiness(workspace, Id, Session);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested || stopping.IsCancellationRequested || engine.agentSessions.ForegroundToken().IsCancellationRequested) { break; }
                    catch (Exception error)
                    {
                        if (controls is not null) FailLifecycle(controls);
                        else Volatile.Read(ref engine.copilot)?.MarkReadinessStalled(workspace, Id);
                        engine.Emit(new() { ["kind"] = "error", ["agent"] = "chat", ["model_turn"] = true,
                            ["preset"] = workspace.PresetId, ["chat"] = workspace.ChatId, ["conversation"] = scene, ["participant"] = Id,
                            ["private_participant"] = room.IsPrivateChat(scene) ? Id : "", ["message"] = error.Message });
                        break;
                    }
                    finally
                    {
                        lock (room.SyncRoot) inFlight = null;
                        engine.operationLocale.Value = null;
                        activity.CheckIdle();
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        }

        private async Task Run(string scene, string input, Action<string, JsonObject> publish, CancellationToken token,
            RoomActivity? activity = null, JsonObject? control = null, Func<Task>? prepare = null)
        {
            var session = Session;
            var isOpening = prepare is not null;
            lock (room.SyncRoot)
            {
                if (!isOpening && control is null && !room.IsEnabled(Id)) return;
                conversation = scene;
                opening = isOpening;
                posted = publish;
                confirmedLifecycle = "";
                activeInbox = session.Inbox = new TurnInbox(workspace.ChatId, "chat", _ => null, interruptGeneration: false,
                    acceptsSteer: message => message.GetString("_room_chat") is not { Length: > 0 } source || room.IsMember(source, Id),
                    readsSteers: () => room.IsEnabled(Id));
            }
            var finishMessage = "Cancelled.";
            try
            {
                activity?.Report(workspace, scene, Id, name, running: true);
                Synchronize();
                token.ThrowIfCancellationRequested();
                var context = control is not null ? "Follow the lifecycle notice and use the confirmation tool when ready." :
                    "Messages in your inbox have their own sender and destination. Use my_chats for your memberships. " +
                    "Choose whether to respond. Use chat_send for visible chat messages and send_message for direct agent messages. " +
                    "A plain final answer stays private. If you mean for others in the scene to hear or see your reply, use chat_send, with the Chat where the exchange is happening. You can finish quietly when the scene calls for silence. " +
                    "Use chat_join and chat_leave to move in single-threaded groups. Use chat_participation to check where you are present. " +
                    "Respect private and out-of-character framing. Never repeat private details in a wider audience without authorization.";
                lock (room.SyncRoot) context += "\n" + room.AgentDirectory() + "\n" + room.GroupGuidance(Id);
                if (prepare is not null) await prepare();
                else await Agent.Run(input, token, inputRole: "system", privateInput: true, turnInstructions: context,
                    finishAfterTool: () => confirmedLifecycle.Length > 0, terminalTools: LifecycleTools);
                lock (room.SyncRoot)
                {
                    token.ThrowIfCancellationRequested();
                    activeInbox = null;
                    if (confirmedLifecycle.Length > 0) CompleteLifecycle();
                }
                if (control is not null && confirmedLifecycle.Length == 0)
                    throw new InvalidOperationException("The character did not confirm its lifecycle change.");
                finishMessage = "Finished.";
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested) finishMessage = error.Message;
                throw;
            }
            finally
            {
                try
                {
                    lock (room.SyncRoot)
                    {
                        foreach (var block in currentTrace.Values.Where(block => block.GetBoolean("running")).ToArray())
                        {
                            var end = new JsonObject { ["kind"] = block.GetBoolean("compaction") ? "context_trace" : "tool_end",
                                ["agent"] = block.GetString("agent"), ["block"] = block.GetString("id"), ["chat"] = workspace.ChatId,
                                ["preset"] = workspace.PresetId, ["conversation"] = scene, ["participant"] = Id, ["speaker"] = name,
                                ["session"] = JsonValues.Clone(block["session"]),
                                ["name"] = block.GetString("tool"), ["text"] = finishMessage };
                            if (room.IsPrivateChat(scene)) end["private_participant"] = Id;
                            RecordTrace(end, currentTrace, room.TraceBlocks(scene, Id), workspace.TraceJournal, room.OrderTrace);
                            if (!isOpening && (scene.Length == 0 || room.IsActive(scene))) engine.Emit(end);
                        }
                        workspace.Save();
                    }
                }
                finally
                {
                    lock (room.SyncRoot) activeInbox = null;
                    session.CompleteInbox();
                    currentTrace.Clear();
                    posted = null;
                    conversation = "";
                    opening = false;
                    activity?.Report(workspace, scene, Id, name, running: false);
                }
            }
        }

        public void Synchronize()
        {
            Session.ConfigureWorldMode(workspace.AgenticSearch);
            if (workspace.AgenticSearch) _ = SearchSession();
        }

        private bool CanReadChat(string target) => room.IsMember(target, Id);

        public AgentSession? LoadedSession(string role) => role switch
        {
            "chat" => Session,
            "search" => search,
            _ => null
        };

        private JsonObject Context(string role) => new()
        {
            ["agent"] = role, ["preset"] = workspace.PresetId, ["room"] = workspace.ChatId,
            ["chat"] = conversation.Length > 0 ? conversation : null, ["_ensemble"] = true,
            ["participant"] = Id, ["session"] = role + "-" + workspace.ChatId + "-" + Id
        };

        private AgentSession SearchSession() => search ??= engine.agentSessions.Open("search", room.Database(Id, "search"),
            () => Volatile.Read(ref engine.routing).For("search"), () => Context("search"), (item, info) => Record("search", item, info),
            canReadChat: CanReadChat, conversationWorkspace: workspace);

        private PageSource CreatePageSource()
        {
            Routing Selected() => Volatile.Read(ref engine.routing);
            var browser = new BrowserAgent(engine.Port, (job, parent) =>
            {
                var context = Context("fetch");
                context["session"] = "fetch-" + job;
                return engine.agentSessions.Open("fetch", SessionFiles.Fetch(workspace.ChatRoot, job), () => Selected().For("fetch"),
                    () => context, (item, info) =>
                    {
                        if (parent is not null) item["parent_agent"] = parent;
                        Record("fetch", item, info, context);
                    }, canReadChat: CanReadChat, conversationWorkspace: workspace);
            }, () => workspace.AgentPrompt("fetch"));
            return new(engine.Port, browser, () => Selected().Settings);
        }

        private void Record(string role, JsonObject item, SessionModelInfo? info, JsonObject? fetchContext = null)
        {
            // Dialogue goes through chat_send. Plain model prose remains in the character's history.
            var scene = fetchContext?.GetString("chat") ?? conversation;
            if (scene.Length == 0 && activeInbox is null || item.GetString("kind") == "delta" && item.GetString("type") == "content") return;
            if (item.GetString("kind") == "turn_end") item.Remove("asset_links");
            var session = (fetchContext ?? Context(role)).GetString("session");
            if (item.GetString("block") is { Length: > 0 } block)
                item["block"] = fetchContext is null ? Id + "-" + block : Id + "-" + session + "-" + block;
            item["preset"] = workspace.PresetId;
            item["conversation"] = scene;
            item["chat"] = workspace.ChatId;
            item["participant"] = Id;
            item["speaker"] = name;
            item["session"] = session;
            if (room.IsPrivateChat(scene)) item["private_participant"] = Id;
            lock (room.SyncRoot)
            {
                RecordTrace(item, currentTrace, room.TraceBlocks(scene, Id), workspace.TraceJournal, room.OrderTrace);
                if (!opening && (scene.Length == 0 || room.IsActive(scene)))
                {
                    engine.RecordWebDisplay(item, currentTrace, scene, workspace);
                    engine.IndexDisplayAssets(item, item.GetString("block"), scene, scope: workspace);
                    engine.Emit(item, info);
                }
            }
        }

        private void PublishAssets(JsonObject message, string text) =>
            Session.AddPublishedAssets(message, text);

        public void Dispose()
        {
            search?.Dispose();
            Session?.Dispose();
        }
    }
}
