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
        private readonly string roomPrompt;
        private readonly Func<string, string, JsonObject, bool> sendWhileOpening;
        private sealed record TraceScope(string Scene, bool Opening)
        {
            internal Dictionary<string, JsonObject> Blocks { get; } = new(StringComparer.Ordinal);
        }

        private readonly AsyncLocal<TraceScope?> traceScope = new();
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
            roomPrompt = definition.GetString("prompt");
        }

        private JsonObject SendMessage(string sender, string recipient, string text)
        {
            if (engine.subagents.TrySendToSubagent(Session.Db.Path, workspace.PresetId, sender, recipient, text,
                    item => engine.Record(item, workerOwner: engine.presetConversation), out var receipt))
                return new JsonObject { ["accepted"] = receipt.Accepted, ["id"] = receipt.Id, ["to"] = receipt.To,
                    ["run"] = receipt.Run };
            return SendEnsembleAgentMessage(room, sender, recipient, text, PublishCharacterMail);
        }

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
            Session = await Task.Run(() => ChatSession(), token);
            var migration = "_room/shared-context";
            if (Session.Db.Get(migration) is null)
            {
                lock (room.SyncRoot) room.RestoreSharedContext(Id, Session);
                Session.Db.Write(migration, "1", internalWrite: true);
            }
            Agent = new(workspace, Session, CreatePageSource());
        }

        private AgentSession ChatSession() => engine.agentSessions.Open(AgentTemplate.BuiltIn("chat"), room.Database(Id, "chat"),
            () => Volatile.Read(ref engine.routing).For("chat"), () => Context("chat"), (item, info) => Record("chat", item, info),
            CharacterSkills, CanReadChat,
            conversationWorkspace: workspace, characterInstructions: CharacterInstructions);

        private string CharacterInstructions(JsonObject config)
        {
            var published = config.GetObject("ensemble").GetArray("agents").OfType<JsonObject>()
                .FirstOrDefault(agent => agent.GetString("id") == Id);
            var prompt = published?["prompt"] is JsonValue value && value.TryGetValue<string>(out var text)
                ? text : roomPrompt;
            return "Your character is " + name + ". Your agent ID is " + Id + ". " + prompt;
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
                await Agent.Prepare(context, "", maximum, declaredProgress, progress, token);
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
            var previousTrace = traceScope.Value;
            var currentTrace = new TraceScope(scene, isOpening);
            traceScope.Value = currentTrace;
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
                        foreach (var block in currentTrace.Blocks.Values.Where(block => block.GetBoolean("running") &&
                            !block.GetBoolean(ToolTrace.ExecutionOwned)).ToArray())
                        {
                            var end = new JsonObject { ["kind"] = block.GetBoolean("compaction") ? "context_trace" : "tool_end",
                                ["agent"] = block.GetString("agent"), ["block"] = block.GetString("id"), ["chat"] = workspace.ChatId,
                                ["preset"] = workspace.PresetId, ["conversation"] = scene, ["participant"] = Id, ["speaker"] = name,
                                ["session"] = JsonValues.Clone(block["session"]),
                                ["name"] = block.GetString("tool"), ["text"] = finishMessage };
                            if (room.IsPrivateChat(scene)) end["private_participant"] = Id;
                            TranscriptTrace.Record(end, currentTrace.Blocks, room.TraceBlocks(scene, Id), workspace.TraceJournal, room.OrderTrace);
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
                    traceScope.Value = previousTrace;
                    posted = null;
                    conversation = "";
                    opening = false;
                    activity?.Report(workspace, scene, Id, name, running: false);
                }
            }
        }

        public void Synchronize()
        {
        }

        private bool CanReadChat(string target) => room.IsMember(target, Id);

        public AgentSession? LoadedSession(string role) => role == "chat" ? Session : null;

        private JsonObject Context(string role) => new()
        {
            ["agent"] = role, ["preset"] = workspace.PresetId, ["room"] = workspace.ChatId,
            ["chat"] = conversation.Length > 0 ? conversation : null, ["_ensemble"] = true,
            ["participant"] = Id, ["session"] = role + "-" + workspace.ChatId + "-" + Id
        };

        private PageSource CreatePageSource()
        {
            Routing Selected() => Volatile.Read(ref engine.routing);
            return new(engine.Port, new LocalPageFetcher(engine.Port), () => Selected().Settings);
        }

        private void Record(string role, JsonObject item, SessionModelInfo? info)
        {
            // Dialogue goes through chatSend. Plain model prose remains in the character's history.
            // A detached exec still writes to the scene that accepted it, even
            // if the character has started another turn or the foreground closed.
            if (traceScope.Value is not { } scope ||
                item.GetString("kind") == "delta" && item.GetString("type") == "content") return;
            var scene = scope.Scene;
            if (item.GetString("kind") == "turn_end") item.Remove("asset_links");
            var session = Context(role).GetString("session");
            if (item.GetString("block") is { Length: > 0 } block)
                item["block"] = Id + "-" + block;
            item["preset"] = workspace.PresetId;
            item["conversation"] = scene;
            item["chat"] = workspace.ChatId;
            item["participant"] = Id;
            item["speaker"] = name;
            item["session"] = session;
            if (room.IsPrivateChat(scene)) item["private_participant"] = Id;
            lock (room.SyncRoot)
            {
                TranscriptTrace.Record(item, scope.Blocks, room.TraceBlocks(scene, Id), workspace.TraceJournal, room.OrderTrace);
                if (!scope.Opening && (scene.Length == 0 || room.IsActive(scene)))
                {
                    engine.RecordWebDisplay(item, scope.Blocks, scene, workspace);
                    engine.displayAssets.Index(workspace, item, item.GetString("block"), scene);
                    engine.Emit(item, info);
                }
            }
        }

        private void PublishAssets(JsonObject message, string text) =>
            Session.AddPublishedAssets(message, text);

        public void Dispose()
        {
            Session?.Dispose();
        }
    }
}
