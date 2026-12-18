using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

public sealed partial class Engine
{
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
                        : "The room is still idle after the previous notification. No agent is working, and nothing is pausing playback. If you were waiting for an agent or event, use a room tool to create the next playable beat or send a concrete prompt to a character. If a player decision is required, ask the player through askQuestion when available."
                });
                idleNotifications++;
            }
        }

        public void Start()
        {
            var environment = engine.sessions["env"];
            environment.RoomLifecycle = room.LifecycleReceipt;
            void DeliverLifecycle(LifecycleRequestReceipt? receipt)
            {
                try
                {
                    if (!AgentHookJournal.QueueLifecycleFlows(environment, receipt)) return;
                    environment.Inbox?.SignalInput();
                    Volatile.Read(ref engine.roomAgentMail)?.Wake("env");
                }
                catch (Exception error) when (error is IOException or InvalidOperationException)
                {
                    engine.Emit(new() { ["kind"] = "error", ["agent"] = "env", ["message"] = error.Message });
                }
            }
            lock (room.SyncRoot)
            {
                room.LifecycleSaved = DeliverLifecycle;
                room.RestoreRoomMail(EnsembleConversation.EnvironmentAgent, environment);
                foreach (var character in characters.Values)
                {
                    character.RestoreLifecycleEffects();
                    room.RestoreDeliveries(character.Id, character.Session);
                    if (room.IsEnabled(character.Id)) room.RestoreRoomMail(character.Id, character.Session);
                }
            }
            workers = Task.WhenAll(characters.Values.Select(character => Task.Run(() => character.Listen(this, stopped.Token))));
            DeliverLifecycle(null);
        }

        public void WakeAll(bool checkIdle = true)
        {
            foreach (var character in characters.Values) character.Wake();
            if (checkIdle) CheckIdle();
        }

        public void RefreshRouting()
        {
            lock (room.SyncRoot)
            {
                if (Volatile.Read(ref engine.routing).For("chat") is not { Url.Length: > 0, Model.Length: > 0 })
                    foreach (var character in characters.Values) character.DeferLifecycle();
            }
            WakeAll();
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

        public LifecycleRequestReceipt RequestLifecycle(string member, bool enable, string message, CancellationToken token)
        {
            lock (room.SyncRoot)
            {
                if (closing || !characters.TryGetValue(member, out var character))
                    throw new InvalidOperationException("The character's room worker is unavailable.");
                var canConfirm = !world.Pacing.IsPaused &&
                    !engine.agentSessions.ForegroundToken().IsCancellationRequested &&
                    Volatile.Read(ref engine.routing).For("chat") is { Url.Length: > 0, Model.Length: > 0 };
                return character.RequestLifecycle(enable, message, !canConfirm, token);
            }
        }

        public async Task<LifecycleRequestReceipt> WaitLifecycle(LifecycleRequest input, CancellationToken token)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token, stopped.Token);
            await using var updates = room.ReadLifecycle(input, wait.Token).GetAsyncEnumerator();
            var pause = world.Pacing.WaitUntilPaused(wait.Token);
            try
            {
                while (true)
                {
                    var next = updates.MoveNextAsync().AsTask();
                    if (await Task.WhenAny(next, pause) == pause && !next.IsCompleted)
                    {
                        await wait.CancelAsync();
                        try { await next; }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested && !stopped.IsCancellationRequested) { }
                        lock (room.SyncRoot)
                        {
                            var current = room.LifecycleReceipt(input.Request) ??
                                throw new UnauthorizedAccessException("This lifecycle request is unavailable.");
                            if (characters.TryGetValue(current.Participant, out var character)) character.DeferLifecycle();
                            return room.LifecycleReceipt(input.Request) ?? current;
                        }
                    }
                    if (!await next) throw new InvalidOperationException("The lifecycle receipt closed without a final state.");
                    if (updates.Current.Status != "pending") return updates.Current;
                }
            }
            finally { await wait.CancelAsync(); }
        }

        public CancelReceipt CancelLifecycle(LifecycleRequest input, CancellationToken token)
        {
            lock (room.SyncRoot)
            {
                token.ThrowIfCancellationRequested();
                var current = room.LifecycleReceipt(input.Request) ??
                    throw new UnauthorizedAccessException("This lifecycle request is unavailable.");
                return new(characters.TryGetValue(current.Participant, out var character) &&
                    character.CancelLifecycle(input.Request));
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

        public async Task StopAsync()
        {
            lock (room.SyncRoot)
            {
                closing = true;
                foreach (var character in characters.Values) character.DeferLifecycle();
            }
            try { await Task.WhenAll(stopped.CancelAsync(), workers); }
            finally
            {
                turn?.Dispose();
                foreach (var cancelled in retired) cancelled.Dispose();
                stopped.Dispose();
            }
        }
    }

    /// <summary>Owns a character's durable chat and optional search sessions and a single model worker.</summary>
}
