using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

public sealed partial class Engine
{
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

        private AgentSession ChatSession() => engine.agentSessions.Open(AgentTemplate.BuiltIn("chat"), room.Database(Id, "chat"),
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
            lock (room.SyncRoot)
            {
                var chats = room.JoinedScenes(Id).Select(id => $"{room.Name(id)} ({id})");
                context = "Your chats: " + string.Join(", ", chats) +
                    "\nFor chatSend, copy the Chat UUID beside the name above." +
                    "\n" + room.AgentDirectory() + "\n" + room.GroupGuidance(Id);
            }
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
                    var inputId = "";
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
                                    inputId = id;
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
                        inFlight = input is null ? null : (inputId, input);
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
                        if (controls is not null) FailLifecycle(controls, error.Message);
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
            string priorCompletion;
            lock (room.SyncRoot)
            {
                if (!isOpening && control is null && !room.IsEnabled(Id)) return;
                conversation = scene;
                opening = isOpening;
                posted = publish;
                priorCompletion = room.Lifecycle(Id).GetString("completedRequest");
                activeLifecycle = control;
                activeInbox = session.Inbox = new TurnInbox(workspace.ChatId, "chat", _ => null, interruptGeneration: false,
                    acceptsSteer: message => message.GetString("_room_chat") is not { Length: > 0 } source || room.IsMember(source, Id),
                    readsSteers: () => room.IsEnabled(Id));
            }
            bool Confirmed()
            {
                lock (room.SyncRoot)
                {
                    if (control is not null)
                        return room.LifecycleReceipt(control.GetString("request")) is { Status: "completed" };
                    var completed = room.Lifecycle(Id).GetString("completedRequest");
                    return completed.Length > 0 && completed != priorCompletion &&
                        room.LifecycleReceipt(completed) is { Status: "completed" };
                }
            }
            var finishMessage = "Cancelled.";
            try
            {
                activity?.Report(workspace, scene, Id, name, running: true);
                Synchronize();
                token.ThrowIfCancellationRequested();
                if (prepare is not null) await prepare();
                else
                {
                    var context = control is not null ? "Follow the lifecycle notice and use the confirmation tool when ready." :
                        "Each inbox message gives its sender, Chat name and chat_id. Copy chat_id into chatSend to reply there. " +
                        "Use sendMessage for direct agent messages. A plain final answer stays private. You can finish quietly. " +
                        "Use chatJoin and chatLeave to move in single-threaded groups. Read the chats Library to check memberships. " +
                        "Respect private and out-of-character framing. Never repeat private details in a wider audience without authorization.";
                    lock (room.SyncRoot) context += "\n" + room.AgentDirectory() + "\n" + room.GroupGuidance(Id);
                    await Agent.Run(input, token, inputRole: "system", privateInput: true, turnInstructions: context,
                        finishAfterTool: Confirmed);
                }
                lock (room.SyncRoot)
                {
                    token.ThrowIfCancellationRequested();
                    activeInbox = null;
                }
                if (control is not null && !Confirmed())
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
                            TranscriptTrace.Record(end, currentTrace, room.TraceBlocks(scene, Id), workspace.TraceJournal, room.OrderTrace);
                            if (!isOpening && (scene.Length == 0 || room.IsActive(scene))) engine.Emit(end);
                        }
                        workspace.Save();
                    }
                }
                finally
                {
                    lock (room.SyncRoot)
                    {
                        activeInbox = null;
                        activeLifecycle = null;
                    }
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

        private AgentSession SearchSession() => search ??= engine.agentSessions.Open(AgentTemplate.BuiltIn("search"), room.Database(Id, "search"),
            () => Volatile.Read(ref engine.routing).For("search"), () => Context("search"), (item, info) => Record("search", item, info),
            canReadChat: CanReadChat, conversationWorkspace: workspace);

        private PageSource CreatePageSource()
        {
            Routing Selected() => Volatile.Read(ref engine.routing);
            var browser = new BrowserAgent(engine.Port, (job, parent) =>
            {
                var context = Context("fetch");
                context["session"] = "fetch-" + job;
                return engine.agentSessions.Open(AgentTemplate.BuiltIn("fetch"), SessionFiles.Fetch(workspace.ChatRoot, job), () => Selected().For("fetch"),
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
            // Dialogue goes through chatSend. Plain model prose remains in the character's history.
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
                TranscriptTrace.Record(item, currentTrace, room.TraceBlocks(scene, Id), workspace.TraceJournal, room.OrderTrace);
                if (!opening && (scene.Length == 0 || room.IsActive(scene)))
                {
                    engine.RecordWebDisplay(item, currentTrace, scene, workspace);
                    engine.displayAssets.Index(workspace, item, item.GetString("block"), scene);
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
