using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class AgentOutbox
{
    internal static OutboxTaskRecord? ReadForCaller(MemoryDb db, string owner, string session, string taskId,
        bool recover = true)
    {
        if (!WorkspaceIds.IsValid(taskId)) return null;
        var database = DatabaseKey(db);
        lock (Gate)
        {
            var record = ReadRecord(db, taskId);
            if (record is null || (record.Legacy && record.Running))
            {
                record = MigrateLegacyLocked(db, taskId, owner, session);
                if (record is null) return null;
            }
            if (record.Owner.Length > 0 && (record.Owner != owner || record.Session != session)) return null;
            if (!record.Running) return record;
            if (recover && CanRecoverAutomatically(record) && !Active.ContainsKey((database, taskId)))
            {
                var (status, message) = LegacySubagentRecovery(db, record);
                var terminal = FinishLocked(db, record, status, message, false, null, true, out _);
                return terminal;
            }
            return record;
        }
    }

    internal static IReadOnlyList<OutboxTaskRecord> ListRunning(MemoryDb db, string owner, string session)
    {
        var database = DatabaseKey(db);
        lock (Gate)
        {
            var found = new Dictionary<string, OutboxTaskRecord>(StringComparer.Ordinal);
            foreach (var row in db.Query("SELECT key,content FROM entries WHERE key GLOB ? OR key GLOB ?",
                         TaskPrefix + "*", ChildPrefix + "*"))
            {
                var key = row["key"];
                if (key.StartsWith(TaskPrefix, StringComparison.Ordinal))
                {
                    var id = key[TaskPrefix.Length..];
                    if (ParseOutbox(id, row["content"]) is { } record) found[id] = record;
                }
                else if (key.StartsWith(ChildPrefix, StringComparison.Ordinal))
                {
                    var id = key[ChildPrefix.Length..];
                    if (found.ContainsKey(id) || db.Get(TaskKey(id)) is not null || db.Get(HistoryKey(id)) is not null)
                        continue;
                    if (ParseLegacy(id, row["content"]) is { } record) found[id] = record;
                }
            }
            var running = new List<OutboxTaskRecord>();
            foreach (var foundRecord in found.Values)
            {
                var record = foundRecord;
                if (!record.Running) continue;
                if (record.Owner.Length > 0 && (record.Owner != owner || record.Session != session))
                {
                    if (Active.ContainsKey((database, record.TaskId))) continue;
                    continue;
                }
                if (record.Legacy || record.Owner.Length == 0)
                    if (MigrateLegacyLocked(db, record.TaskId, owner, session) is { } migrated)
                        record = migrated;
                if (Active.ContainsKey((database, record.TaskId)))
                {
                    running.Add(record);
                    continue;
                }
                if (!CanRecoverAutomatically(record)) continue;
                var (status, message) = LegacySubagentRecovery(db, record);
                FinishLocked(db, record, status, message, false, null, true, out _);
            }
            return running;
        }
    }

    internal static OutboxTaskRecord? Find(MemoryDb db, string taskId) =>
        WorkspaceIds.IsValid(taskId) ? ReadRecord(db, taskId) : null;

    internal static bool OwnsTask(MemoryDb db, string taskId, string owner, string session)
    {
        if (!WorkspaceIds.IsValid(taskId)) return false;
        var record = ReadRecord(db, taskId);
        return record is not null && record.Owner == owner && record.Session == session;
    }

    internal static bool OwnsTaskForSession(MemoryDb db, AgentSession session, AgentRun? run, string taskId)
    {
        if (!WorkspaceIds.IsValid(taskId)) return false;
        try
        {
            var context = Context(session, run);
            if (!ReferenceEquals(db, context.Db)) return false;
            _ = GetAuthorizedRecord(context, taskId, recover: false);
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or System.Text.Json.JsonException)
        {
            return false;
        }
    }

    internal static SubagentRunUpdate? ReadSubagentUpdate(MemoryDb db, string taskId)
    {
        if (!WorkspaceIds.IsValid(taskId)) return null;
        var record = ReadRecord(db, taskId);
        if (record is null || record.WorkerId.Length == 0 ||
            record.Source is not (SourceSubagent or "") || !IsStoredWorkerId(record.WorkerId)) return null;
        return record.SubagentReport();
    }

    internal static string TaskKeyFor(string taskId) => TaskKey(taskId);

    private static OutboxTaskRecord? ReadRecord(MemoryDb db, string taskId)
    {
        if (db.Get(HistoryKey(taskId)) is { } history)
            return ParseOutbox(taskId, history);
        if (db.Get(TaskKey(taskId)) is { } content)
            return ParseOutbox(taskId, content); // A corrupt task record is never silently replaced.
        return db.Get(ChildKey(taskId)) is { } child ? ParseLegacy(taskId, child) : null;
    }

    private static string HistoryMarker(string taskId) => new JsonObject
    {
        ["version"] = 2, ["run"] = taskId, ["history"] = "outbox"
    }.ToJsonString();

    private static OutboxTaskRecord? ParseOutbox(string taskId, string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject raw) return null;
            var status = raw.GetString("status");
            if (!Statuses.Contains(status, StringComparer.Ordinal)) return null;
            var source = raw.GetString("source");
            if (string.IsNullOrWhiteSpace(source)) return null;
            var owner = raw.GetString("owner");
            var session = raw.GetString("session");
            if (owner.Length == 0 || !WorkspaceIds.IsValid(session)) return null;
            if (raw.GetString("run") is { Length: > 0 } run && run != taskId) return null;
            var workerId = raw.GetString("worker");
            if (workerId.Length == 0) workerId = source == SourceSubagent ? "" : raw.GetString("id");
            if (source == SourceSubagent && !IsStoredWorkerId(workerId)) return null;
            return new OutboxTaskRecord(taskId, source, owner, session, status, raw.GetString("result"),
                workerId, raw.GetString("name"), false, raw.GetBoolean("mirror", true), raw);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
