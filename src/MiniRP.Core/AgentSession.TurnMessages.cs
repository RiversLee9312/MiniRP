using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private sealed class TurnMessages(AgentSession session, JsonArray working, JsonObject messageInput, string? inputId,
        InteractiveRun? interaction, bool checkpointBranch, CancellationToken ct)
    {
        private readonly HashSet<string> queuedSteers = new(inputId is null ? [] : [inputId], StringComparer.Ordinal);
        private readonly HashSet<string> unprocessedSteers = new(StringComparer.Ordinal);
        private int processedInterruptions;
        public List<JsonObject> Accepted { get; } = [messageInput];
        public List<(JsonObject Input, JsonObject Original)> Interruptions { get; } = [];

        public bool Processed(JsonObject input) => !unprocessedSteers.Contains(input.GetString("_inbox_id"));

        // A reply caused by this history subscription remains readable and live
        // observers see it. Feeding it back to its Inbox would start another run.
        public bool RespondingToHistoryChange => Accepted.Any(input =>
            input.GetBoolean(AgentHookJournal.HistoryNotification) && Processed(input));

        public void MarkInterruptionsProcessed()
        {
            unprocessedSteers.Clear();
            processedInterruptions = Interruptions.Count;
        }

        public IEnumerable<string> Deliveries() => Interruptions.Where(item => Processed(item.Original))
            .Select(item => item.Original.GetString("_inbox_id"))
            .Append(inputId ?? "");

        public IEnumerable<JsonObject> CompactionProtection() =>
            Interruptions.Skip(processedInterruptions).Select(item => item.Input);

        public void Append(JsonObject message)
        {
            if (message.GetString("_inbox_id") is { Length: > 0 } id) queuedSteers.Add(id);
            session.bindings.Assets?.RegisterMessage(message, ct);
            var original = (JsonObject)message.DeepClone();
            Interruptions.Add((message, original));
            Accepted.Add(original);
            working.AddNode(message);
        }
        public bool AppendSteers()
        {
            if (checkpointBranch) return false;
            session.Inbox?.ClearInputSignal();
            session.ReadAgentHooks();
            var added = false;
            foreach (var (id, input) in session.PendingSteers())
            {
                if (session.Inbox?.ReadsSteers == false && input.GetString("_notification_type") != "lifecycle") continue;
                if (!queuedSteers.Add(id)) continue;
                if (session.Inbox?.AcceptsSteer(input) == false)
                {
                    session.DiscardSteer(id);
                    continue;
                }
                input["_inbox_id"] = id;
                unprocessedSteers.Add(id);
                Append(input);
                added = true;
            }
            return added;
        }
        public void RememberReply(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var reply = new JsonObject { ["role"] = "assistant", ["content"] = text,
                [InteractiveRun.MessageKey] = interaction?.Id };
            if (session.Inbox?.HideReplies == true) reply["_harness_hidden"] = true;
            Accepted.Add(reply);
        }
    }

    private static JsonArray BuildTurnPrompt(JsonArray history, string checkpoint, string guide, bool readback,
        string? reference, string referenceId, string inputRole)
    {
        var messages = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = guide });
        if (checkpoint.Length > 0)
        {
            if (readback)
                messages.AddNode(new JsonObject { ["role"] = "system", [ContextCheckpoint.ReminderMarker] = true,
                    ["content"] = ContextCheckpoint.ReadbackReminder });
            messages.AddNode(new JsonObject { ["role"] = "user", ["content"] = ContextCheckpoint.SummaryLabel + checkpoint });
        }
        var prefixLength = messages.Count;
        var hasReference = false;
        foreach (var item in history)
        {
            if (reference is not null && item.GetString("_harness_reference") == referenceId)
            {
                messages.AddNode(new JsonObject { ["role"] = "user", ["content"] = reference });
                hasReference = true;
            }
            var copy = JsonValues.Clone(item);
            (copy as JsonObject)?.Remove("_harness_reference");
            messages.AddNode(copy);
        }
        if (reference is not null && !hasReference)
            messages.AddNode(new JsonObject { ["role"] = "user", ["content"] = reference });
        if (checkpoint.Length > 0 && messages.Count == prefixLength ||
            messages.LastOrDefault().GetString("role") == "system" &&
            (checkpoint.Length > 0 || inputRole == "system" || history.LastOrDefault().GetString("_room_chat").Length > 0))
            messages.AddNode(new JsonObject { ["role"] = "user", ["content"] = SystemEventContinue });
        return messages;
    }
}
