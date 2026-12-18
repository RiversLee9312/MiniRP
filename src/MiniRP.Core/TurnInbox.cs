using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Messages addressed to the active turn. Only the model stream is interrupted.</summary>
internal sealed class TurnInbox(string chat, string session, Func<JsonObject, string?> deliveryId, bool keepOpen = false,
    string conversation = "", string preset = "", Action<JsonObject>? queued = null, bool interruptGeneration = true,
    Func<JsonObject, bool>? acceptsSteer = null, Func<bool>? readsSteers = null, Action<JsonObject>? accepted = null, string? interactionId = null)
{
    internal const string QueuedBlockId = "_steer_block";
    public string Agent => session;
    internal bool HideReplies { get; set; }
    internal bool ReadsSteers => readsSteers?.Invoke() ?? true;
    internal bool AcceptsSteer(JsonObject message) => acceptsSteer?.Invoke(message) ?? true;
    private readonly object gate = new();
    private MemoryDb? database;
    internal void Bind(MemoryDb db) { lock (gate) database = db; }
    private CancellationTokenSource? generation;
    private enum InboxState { Open, InputPending, Sealed, SealedWithInput }
    private InboxState state;
    private bool Sealed => state is InboxState.Sealed or InboxState.SealedWithInput;
    private bool InputPending => state is InboxState.InputPending or InboxState.SealedWithInput;

    public bool TryPost(string targetChat, string role, JsonObject message, string targetConversation = "", bool interrupt = false)
    {
        lock (gate)
        {
            if (Sealed || role != session || conversation != targetConversation ||
                (targetChat.Length > 0 && chat != targetChat))
            {
                return false;
            }
            if (database is null) return false;
            if (queued is not null) message[QueuedBlockId] = JsonValues.NewId();
            var id = deliveryId(message) ?? JsonValues.NewId();
            var input = new JsonObject { ["role"] = message.GetString("role", "user"), ["content"] = message.GetString("text") };
            if (message.GetString("_notification_type") == "lifecycle") input["_notification_type"] = "lifecycle";
            if (message.GetBoolean("_harness_hidden")) input["_harness_hidden"] = true;
            if (message["attachments"] is JsonArray files) input["attachments"] = files.DeepClone();
            if (interactionId is not null && input.GetString("role") == "user" && !input.ContainsKey("_notification_type"))
                input[InteractiveRun.MessageKey] = interactionId;
            AgentSession.StoreSteer(database, id, input);
            // Accepting a durable message and preventing this turn from finishing
            // are a single transition, even if transcript callbacks take time.
            SignalInput(interrupt);
        }
        queued?.Invoke(message);
        accepted?.Invoke(message);
        return true;
    }

    public bool TryFinish()
    {
        lock (gate)
        {
            if (InputPending) return false;
            if (!keepOpen) state = InboxState.Sealed;
            return true;
        }
    }

    public void SteerSystemMessages(string owner)
    {
        lock (gate)
        {
            if (Sealed || session != "preset" || preset != owner) return;
            SignalInput();
        }
    }

    public bool SignalInput(bool interrupt = false)
    {
        lock (gate)
        {
            if (Sealed) return false;
            state = InboxState.InputPending;
            if (interruptGeneration || interrupt) _ = generation?.CancelAsync();
            return true;
        }
    }

    public void ClearInputSignal()
    {
        lock (gate) state = Sealed ? InboxState.Sealed : InboxState.Open;
    }

    public CancellationTokenSource BeginGeneration(CancellationToken token)
    {
        lock (gate)
        {
            if (generation is not null)
                throw new InvalidOperationException("The inbox already has an active generation.");
            generation = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (interruptGeneration && InputPending)
            {
                generation.Cancel();
            }
            return generation;
        }
    }

    public void EndGeneration()
    {
        lock (gate)
        {
            generation?.Dispose();
            generation = null;
        }
    }

    public void Complete()
    {
        lock (gate) state = InputPending ? InboxState.SealedWithInput : InboxState.Sealed;
    }
}
