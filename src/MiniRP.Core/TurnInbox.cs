using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Messages addressed to the active turn. Only the model stream is interrupted.</summary>
internal sealed class TurnInbox(string chat, string session, Func<JsonObject, string?> accept, bool keepOpen = false,
    string conversation = "", string preset = "", Action<JsonObject>? queued = null, bool interruptGeneration = true,
    Func<JsonObject, bool>? acceptsSteer = null, Func<bool>? readsSteers = null)
{
    internal const string QueuedBlockId = "_steer_block";
    public string Agent => session;
    internal bool ReadsSteers => readsSteers?.Invoke() ?? true;
    internal bool AcceptsSteer(JsonObject message) => acceptsSteer?.Invoke(message) ?? true;
    private readonly object gate = new();
    private sealed record PendingInput(JsonObject Message, Lazy<string?> Accept);
    private readonly Queue<PendingInput> queue = new();
    private readonly List<TurnInbox> subscribers = [];
    private CancellationTokenSource? generation;
    private bool sealedInbox;
    private bool systemMessagesChanged;
    private TaskCompletionSource available = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Each session owns its queue and generation token.
    public TurnInbox Subscribe()
    {
        var subscriber = new TurnInbox(chat, session, accept, conversation: conversation, interruptGeneration: interruptGeneration);
        lock (gate) subscribers.Add(subscriber);
        return subscriber;
    }

    public bool TryPost(string targetChat, string role, JsonObject message, string targetConversation = "", bool interrupt = false)
    {
        lock (gate)
        {
            if (sealedInbox || role != session || conversation != targetConversation ||
                (targetChat.Length > 0 && chat != targetChat))
            {
                return false;
            }
            if (queued is not null) message[QueuedBlockId] = JsonValues.NewId();
            queued?.Invoke(message);
            var input = new PendingInput(message, new(() => accept(message)));
            Enqueue(input, interrupt);
            foreach (var subscriber in subscribers) subscriber.Enqueue(input, interrupt);
            return true;
        }
    }

    private void Enqueue(PendingInput input, bool interrupt)
    {
        lock (gate)
        {
            if (sealedInbox) return;
            queue.Enqueue(input);
            available.TrySetResult();
            if (interruptGeneration || interrupt) generation?.Cancel();
        }
    }

    public bool Drain(Action<JsonObject> append, bool finish = false)
    {
        PendingInput[] messages;
        lock (gate)
        {
            if (queue.Count == 0)
            {
                sealedInbox |= finish && !keepOpen;
                return false;
            }
            messages = queue.ToArray();
            queue.Clear();
            if (!systemMessagesChanged) available = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        foreach (var (message, acknowledge) in messages)
        {
            var delivery = acknowledge.Value;
            var input = new JsonObject { ["role"] = message.GetString("role", "user"), ["content"] = message.GetString("text") };
            if (delivery is not null) input["_inbox_id"] = delivery;
            if (message["attachments"] is JsonArray files) input["attachments"] = files.DeepClone();
            if (message.GetBoolean("_harness_hidden")) input["_harness_hidden"] = true;
            append(input);
        }
        return true;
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
            if (interruptGeneration || interrupt) generation?.Cancel();
            return true;
        }
    }

    public void ClearSystemMessageSignal()
    {
        lock (gate)
        {
            systemMessagesChanged = false;
            if (queue.Count == 0) available = new(TaskCreationOptions.RunContinuationsAsynchronously);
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
            if (interruptGeneration && (queue.Count > 0 || systemMessagesChanged))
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
        Drain(append ?? (_ => { }));
    }
}
