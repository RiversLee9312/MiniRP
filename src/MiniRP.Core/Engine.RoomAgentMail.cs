using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private RoomAgentMail? roomAgentMail;
    private readonly AsyncLocal<RoomMailTurn?> roomMailTurn = new();

    private sealed class RoomMailTurn(Routing routing)
    {
        public Routing Routing { get; } = routing;
        public bool PublicChatReply { get; private set; }
        public bool HasPrivateMail { get; private set; }

        // Copilot posts share the inbox with private mail and readiness notices.
        // Check the inputs actually delivered to this request, including mid-turn arrivals.
        public void ObserveChatInputs(IEnumerable<JsonObject> inputs)
        {
            // Inputs accumulate across tool calls. Once a direct message is present,
            // only an explicit chatSend may publish to the shared conversation.
            foreach (var input in inputs)
            {
                if (input.ContainsKey("_agent_message") || input.GetBoolean("_harness_hidden"))
                {
                    HasPrivateMail = true;
                    PublicChatReply = false;
                    return;
                }
                if (!HasPrivateMail && input.GetString("role") == "user" &&
                    input.GetString("_inbox_id").StartsWith("room-", StringComparison.Ordinal))
                    PublicChatReply = true;
            }
        }
    }

    private void ReadRoomHooks(AgentSession session, string role)
    {
        try { session.ReadAgentHooks(); }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Emit(new() { ["kind"] = "error", ["agent"] = role, ["model_turn"] = true, ["message"] = error.Message });
        }
    }

    private TurnInbox? InteractiveInbox(string role)
    {
        var current = Volatile.Read(ref inbox);
        return current?.Agent == role ? current : Volatile.Read(ref roomAgentMail)?.Inbox(role);
    }

    private sealed class RoomAgentMail : IAsyncDisposable
    {
        private sealed class Receiver
        {
            public readonly SemaphoreSlim Turn = new(1, 1);
            public readonly Channel<bool> Wake = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true
            });
            public volatile TurnInbox? Inbox;
            public CancellationTokenSource? Active;
        }

        private readonly Workspace workspace;
        private readonly CancellationTokenSource stopping;
        private readonly Dictionary<string, Receiver> receivers;
        private readonly Task workers;
        private Task titleTask = Task.CompletedTask;
        private CancellationTokenSource? titleCancellation;

        // Only the command queue starts a request. A slow title should never
        // block navigation, outlive this room, or overwrite a later manual edit.
        public void StartTitle(Engine engine, Provider provider, string transcript)
        {
            CancellationTokenSource? previous;
            var current = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            lock (workspace.RoomGate)
            {
                previous = titleCancellation;
                previous?.Cancel();
                titleCancellation = current;
            }
            var pending = titleTask;
            titleTask = Task.Run(async () =>
            {
                await pending;
                previous?.Dispose();
                if (current.IsCancellationRequested) return;
                try { await engine.GenerateChatTitle(workspace, provider, transcript, current.Token); }
                catch (OperationCanceledException) when (current.IsCancellationRequested) { }
                catch (Exception error)
                {
                    if (!current.IsCancellationRequested)
                        engine.Emit(new() { ["kind"] = "error", ["agent"] = "title", ["message"] = error.Message });
                }
            });
        }

        public void CancelTitle()
        {
            lock (workspace.RoomGate) titleCancellation?.Cancel();
        }

        public RoomAgentMail(Engine engine, Workspace workspace, IEnumerable<string> roles)
        {
            this.workspace = workspace;
            stopping = CancellationTokenSource.CreateLinkedTokenSource(engine.lifetime.Token);
            receivers = roles.ToDictionary(role => role, _ => new Receiver(), StringComparer.Ordinal);
            workers = Task.WhenAll(receivers.Select(entry => Task.Run(() => Listen(engine, entry.Key, entry.Value))));
        }

        public void Wake(string role)
        {
            if (receivers.TryGetValue(role, out var receiver)) receiver.Wake.Writer.TryWrite(true);
        }

        public void WakeAll()
        {
            foreach (var role in receivers.Keys) Wake(role);
        }

        public SemaphoreSlim? Turn(string role) => receivers.GetValueOrDefault(role)?.Turn;

        public TurnInbox? Inbox(string role) => receivers.GetValueOrDefault(role)?.Inbox;

        public bool IsGenerating() => receivers.Values.Any(receiver => receiver.Inbox is not null);
        public bool IsIdle(string role) =>
            receivers.TryGetValue(role, out var receiver) && receiver.Active is null && receiver.Turn.CurrentCount > 0;

        public void SetInbox(string role, TurnInbox? inbox) => receivers[role].Inbox = inbox;

        public void Cancel(string role)
        {
            if (role is "" or "title") CancelTitle();
            lock (workspace.RoomGate)
                foreach (var (agent, receiver) in receivers)
                    if (role.Length == 0 || agent == role) receiver.Active?.Cancel();
        }

        private async Task Listen(Engine engine, string role, Receiver receiver)
        {
            try
            {
                await foreach (var _ in receiver.Wake.Reader.ReadAllAsync(stopping.Token))
                {
                    if (engine.agentSessions.ForegroundToken().IsCancellationRequested) continue;
                    var selected = Volatile.Read(ref engine.routing);
                    if (selected.For(role) is not { Url.Length: > 0, Model.Length: > 0 }) continue;
                    var session = engine.sessions[role];
                    if (InteractiveRun.IsPending(session)) continue;
                    using var turn = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
                    lock (workspace.RoomGate) receiver.Active = turn;
                    try
                    {
                        engine.roomMailTurn.Value = new(selected);
                        await engine.RunMessage(role,
                            "Process your inbox. Choose whether to respond. Use sendMessage for private agent replies and chatSend for visible chat messages when it is available.",
                            false, new(), turn.Token, inputRole: "system", hiddenInput: true,
                            allowSilence: true, backgroundMail: this);
                        if (role == "chat" && Volatile.Read(ref engine.copilot)?.RemindReadiness(workspace, role, engine.sessions[role]) == true)
                            Wake(role);
                    }
                    catch (OperationCanceledException) when (turn.IsCancellationRequested || engine.agentSessions.ForegroundToken().IsCancellationRequested) { }
                    catch (Exception error)
                    {
                        if (role == "chat") Volatile.Read(ref engine.copilot)?.MarkReadinessStalled(workspace, role);
                        engine.Emit(new() { ["kind"] = "error", ["agent"] = role, ["model_turn"] = true, ["message"] = error.Message });
                    }
                    finally
                    {
                        engine.roomMailTurn.Value = null;
                        lock (workspace.RoomGate) receiver.Active = null;
                        if (!turn.IsCancellationRequested) Volatile.Read(ref engine.roomActivity)?.CheckIdle();
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        }

        public async ValueTask DisposeAsync()
        {
            try { await Task.WhenAll(stopping.CancelAsync(), titleTask, workers); }
            finally
            {
                lock (workspace.RoomGate)
                {
                    titleCancellation?.Dispose();
                    titleCancellation = null;
                }
                foreach (var receiver in receivers.Values) receiver.Turn.Dispose();
                stopping.Dispose();
            }
        }
    }
}
