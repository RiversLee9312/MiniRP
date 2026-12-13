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
    private bool sealedInbox;
    private bool systemMessagesChanged;
    private TaskCompletionSource available = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool TryPost(string targetChat, string role, JsonObject message, string targetConversation = "", bool interrupt = false)
    {
        lock (gate)
        {
            if (sealedInbox || role != session || conversation != targetConversation ||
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
        }
        try
        {
            queued?.Invoke(message);
            accepted?.Invoke(message);
        }
        finally { SignalInput(interrupt); }
        return true;
    }

    public bool Drain(Action<JsonObject> append, bool finish = false)
    {
        lock (gate)
        {
            if (systemMessagesChanged) return true;
            sealedInbox |= finish && !keepOpen;
            return false;
        }
    }

    public void SteerSystemMessages(string owner)
    {
        lock (gate)
        {
            if (sealedInbox || session != "preset" || preset != owner) return;
            SignalInput();
        }
    }

    public bool SignalInput(bool interrupt = false)
    {
        lock (gate)
        {
            if (sealedInbox) return false;
            systemMessagesChanged = true;
            available.TrySetResult();
            if (interruptGeneration || interrupt) _ = generation?.CancelAsync();
            return true;
        }
    }

    public void ClearSystemMessageSignal()
    {
        lock (gate)
        {
            systemMessagesChanged = false;
            available = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public Task WhenAvailable()
    {
        lock (gate) return available.Task;
    }

    public CancellationTokenSource BeginGeneration(CancellationToken token)
    {
        lock (gate)
        {
            generation = CancellationTokenSource.CreateLinkedTokenSource(token);
            if (interruptGeneration && systemMessagesChanged)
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

    public void Complete(Action<JsonObject>? append = null)
    {
        lock (gate) sealedInbox = true;

    }
}
