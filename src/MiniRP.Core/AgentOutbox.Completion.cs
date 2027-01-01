using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class AgentOutbox
{
    private static OutboxTaskRecord FinishLocked(MemoryDb db, OutboxTaskRecord record, string status, string result,
        bool plain, JsonObject? metadata, bool notify, out bool notified,
        IReadOnlyList<(string Key, string? Content)>? execTerminalEntries = null, JsonNode? state = null,
        bool hasState = false)
    {
        var raw = (JsonObject)record.Raw.DeepClone();
        long? terminalStateIndex = null;
        // A recovered Subagent run has no live producer to write its terminal State.
        if (!hasState && record.Source == SourceSubagent && SourceDefinition(record.Source) is not null)
        {
            state = SavedSubagentState(record with { Status = status, Result = result });
            hasState = true;
        }
        if (hasState)
        {
            var definition = DefinitionForRecord(record) ??
                throw new UnauthorizedAccessException("This task source is unavailable.");
            if (!definition.ValueTask || definition.ReadHistory is not null)
                throw new InvalidOperationException("A terminal State requires a ValueTask source with generic incremental history.");
            ValidateState(definition, state);
            var count = StateCount(raw);
            raw["value_count"] = checked(count + 1);
            terminalStateIndex = count;
        }
        if (metadata is not null)
            foreach (var (key, value) in metadata)
                if (key is not ("version" or "task" or "run" or "id" or "worker" or "source" or "owner" or "session" or
                    "name" or "status" or "result" or "mirror" or "value_count"))
                    raw[key] = value?.DeepClone();
        raw["version"] = 1;
        raw["task"] = record.TaskId;
        raw["run"] = record.TaskId;
        raw["id"] = record.WorkerId.Length > 0 ? record.WorkerId : record.TaskId;
        raw["worker"] = record.WorkerId;
        raw["source"] = record.Source;
        raw["owner"] = record.Owner;
        raw["session"] = record.Session;
        raw["name"] = record.Name;
        raw["mirror"] = record.Mirror;
        raw["status"] = status;
        raw["result"] = result;
        raw["plain"] = plain;
        raw["finished_at"] = Now();
        var terminal = new OutboxTaskRecord(record.TaskId, record.Source, record.Owner, record.Session, status,
            result, record.WorkerId, record.Name, record.Legacy, record.Mirror, raw);
        if (terminal.Source == SourceSubagent)
        {
            raw["id"] = terminal.WorkerId;
            raw["run"] = terminal.TaskId;
            raw["name"] = terminal.Name;
        }
        var entries = new List<(string Key, string? Content)>();
        if (terminalStateIndex is long stateIndex)
            entries.Add((ValueKey(terminal.TaskId, stateIndex), JsonValues.Serialize(state)));
        entries.Add((TaskKey(terminal.TaskId), null));
        entries.Add((HistoryKey(terminal.TaskId), raw.ToJsonString()));
        if (terminal.Mirror)
            entries.Add((ChildKey(terminal.TaskId), HistoryMarker(terminal.TaskId)));
        notified = false;
        var hasFlow = terminal.Source == SourceSubagent && AgentHookJournal.HasSubagentFlow(db, terminal.TaskId);
        if (notify && !hasFlow)
        {
            if (terminal.Source == SourceExec && terminal.Raw.GetBoolean("execLease"))
            {
                // Exec outbox terminal records are the authoritative query/cancel
                // state. Model delivery happens once through exec_output, with the
                // terminal status at the outer level, and no duplicate run- notice.
                if (terminal.Raw.GetBoolean("detached"))
                {
                    IReadOnlyList<(string Key, string? Content)> terminalEntries;
                    if (execTerminalEntries is not null) terminalEntries = execTerminalEntries;
                    else
                    {
                        try { terminalEntries = ExecOutputStore.TerminalEntries(db, terminal.TaskId, terminal.Status); }
                        catch (Exception error) when (error is not OutOfMemoryException)
                        {
                            terminalEntries = ExecOutputStore.FallbackTerminalEntries(db, terminal.TaskId,
                                terminal.Status, error.Message);
                        }
                    }
                    entries.AddRange(terminalEntries);
                    notified = true;
                }
            }
            else
            {
                var id = "run-" + terminal.TaskId;
                if (db.Get("_inbox/" + id) is null && db.Get(SessionNotifications.NotificationPrefix + id) is null)
                {
                    entries.Add((SessionNotifications.NotificationPrefix + id, Notification(terminal).ToJsonString()));
                    notified = true;
                }
            }
        }
        db.WriteInternal(entries.ToArray());
        if (terminalStateIndex is long committedState)
            PublishToWatchersLocked(db, terminal.TaskId, state, committedState);
        CompleteWatchersLocked(db, terminal.TaskId);
        if (terminal.Source == SourceSubagent && terminal.WorkerId.Length > 0)
            notified |= AgentHookJournal.QueueSubagentFlows(db, terminal.SubagentReport());
        return terminal;
    }

    private static JsonObject Notification(OutboxTaskRecord record) => new()
    {
        ["role"] = "user", ["_harness_hidden"] = true, ["_notification_type"] = "outbox",
        ["_outbox_task"] = new JsonObject { ["id"] = record.TaskId, ["source"] = record.Source, ["status"] = record.Status },
        ["content"] = "Background task status changed. Read the full task with Outbox.getTask({id}).\n" +
            new JsonObject { ["id"] = record.TaskId, ["source"] = record.Source, ["status"] = record.Status }.ToJsonString()
    };

    private static void ForgetActive(string database, string taskId) => Active.Remove((database, taskId));
}
