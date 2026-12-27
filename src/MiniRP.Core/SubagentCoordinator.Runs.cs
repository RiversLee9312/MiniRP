using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator
{
    private readonly Dictionary<(string Database, string Run), FlowTopic> runTopics = new();

    internal static string RunReceiptKey(string run) => AgentRun.Prefix + "children/" + WorkspaceIds.Require(run);

    internal static SubagentRunUpdate? ReadRunReceipt(MemoryDb db, string run) =>
        AgentOutbox.ReadSubagentUpdate(db, run);

    private static string TopicDatabase(MemoryDb db) => TopicDatabase(db.Path);
    private static string TopicDatabase(string path)
    {
        var full = Path.GetFullPath(path);
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }

    private sealed record CallerIdentity(string Database, string Session, string Owner, bool PresetRoot);

    private CallerIdentity CallerIdentityFor(MemoryDb caller, string preset)
    {
        WorkspaceIds.Require(preset);
        if (caller.Path == ":memory:" || string.IsNullOrWhiteSpace(caller.Path))
            throw new UnauthorizedAccessException("Only the owning session can control this subagent run.");
        var database = Canonical(caller.Path);
        var presetRoot = IsPresetDatabase(database, preset);
        var session = caller.Get(AgentRun.Prefix + "session") ?? "";
        if (!WorkspaceIds.IsValid(session))
        {
            if (!presetRoot) throw new UnauthorizedAccessException("Only the owning session can control this subagent run.");
            return new(database, "", "", true);
        }
        return new(database, session, AgentOutbox.SubjectForSession(session), presetRoot);
    }

    private static bool IsLegacyRunRecord(OutboxTaskRecord record) =>
        record.Legacy && record.Owner.Length == 0 || record.Raw.GetBoolean("legacy_migrated");

    private bool TryFindLegacyWorkerByRun(WorkerStore store, string run, out string? id, out JsonObject? state)
    {
        id = null;
        state = null;
        if (!store.PresetRoot || !Directory.Exists(store.Directory)) return false;
        foreach (var directory in Directory.EnumerateDirectories(store.Directory).Order(StringComparer.Ordinal))
        {
            var workerId = Path.GetFileName(directory);
            if (!IsStoredWorkerId(workerId)) continue;
            var path = Path.Combine(directory, "worker.json");
            if (!File.Exists(path)) continue;
            JsonObject candidate;
            try { candidate = JsonValues.ParseObject(File.ReadAllText(path)); }
            catch (System.Text.Json.JsonException) { continue; }
            if (candidate.GetString("_run") != run) continue;
            if (!IsReadOnlyProfile(candidate, candidate.GetInt32("profile_version"))) continue;
            var recordedParent = candidate.GetString("parent_database");
            if (recordedParent.Length > 0 && !SamePath(recordedParent, store.Database)) continue;
            var recordedPreset = candidate.GetString("preset");
            if (recordedPreset.Length > 0 && recordedPreset != store.Preset) continue;
            id = workerId;
            state = candidate;
            return true;
        }
        return false;
    }

    private static bool HasLegacyTerminalStatus(JsonObject state) =>
        state.GetBoolean("archived") ||
        state.GetString("status") is "finished" or "failed" or "cancelled" or "interrupted" or "archived";

    private CallerIdentity AuthorizeRun(MemoryDb caller, string preset, string run)
    {
        WorkspaceIds.Require(run);
        var identity = CallerIdentityFor(caller, preset);
        var record = AgentOutbox.Find(caller, run);
        if (record is null)
        {
            if (identity.PresetRoot && caller.Get(RunReceiptKey(run)) is not null) return identity;
            if (identity.PresetRoot)
            {
                var store = StoreFor(preset, identity.Database, identity.PresetRoot, false);
                if (TryFindLegacyWorkerByRun(store, run, out _, out _)) return identity;
            }
            throw Unavailable();
        }
        var taskPreset = record.Raw.GetString("preset");
        if (taskPreset.Length > 0 && taskPreset != preset) throw Unavailable();
        if (taskPreset.Length == 0 && !identity.PresetRoot) throw Unavailable();
        if (record.Owner.Length == 0 && record.Legacy && identity.PresetRoot)
        {
            if (!LegacyWorkerProfileExists(identity.Database, preset, record.WorkerId)) throw Unavailable();
            return identity;
        }
        if (record.Owner != identity.Owner || record.Session != identity.Session) throw Unavailable();
        return identity;
    }

    private string WritableDatabase(MemoryDb caller, string preset, CallerIdentity identity)
    {
        if (identity.Database.Length == 0) throw Unavailable();
        return identity.Database;
    }

    private Worker? FindRun(string database, string run) =>
        running.Values.FirstOrDefault(worker => worker.Parent.Database == database && worker.Run == run);

    private SubagentRunUpdate? RestoreRun(MemoryDb caller, string preset, string run)
    {
        var receipt = ReadRunReceipt(caller, run);
        if (receipt is { Status: not "running" }) return receipt;
        var identity = CallerIdentityFor(caller, preset);
        var store = StoreFor(preset, identity.Database, identity.PresetRoot, false);
        if (TryFindLegacyWorkerByRun(store, run, out var legacyId, out var legacyState))
        {
            if (!HasLegacyTerminalStatus(legacyState!)) return null;
            var view = ReadLegacyView(store, legacyId!, legacyState!);
            var status = view.GetString("status");
            if (status is not ("finished" or "failed" or "cancelled" or "interrupted" or "archived")) return null;
            return new SubagentRunUpdate(legacyId!, run, view.GetString("name"), status, view.GetString("result"));
        }
        if (receipt is null && caller.Get(RunReceiptKey(run)) != "{}") return null;
        var folder = DirectoryFor(preset, identity.Database, identity.PresetRoot);
        if (Directory.Exists(folder))
        {
            foreach (var directory in Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal))
            {
                var path = Path.Combine(directory, "worker.json");
                if (!File.Exists(path)) continue;
                var id = Path.GetFileName(directory);
                if (!IsStoredWorkerId(id)) continue;
                JsonObject candidate;
                try { candidate = JsonValues.ParseObject(File.ReadAllText(path)); }
                catch (System.Text.Json.JsonException) { continue; }
                if (candidate.GetString("_run") != run) continue;
                if (IsReadOnlyProfile(candidate, candidate.GetInt32("profile_version"))) continue;
                _ = Read(store, id);
                if (ReadRunReceipt(caller, run) is { Status: not "running" } restored) return restored;
                using var durable = new MemoryDb(identity.Database);
                return ReadRunReceipt(durable, run) is { Status: not "running" } terminal ? terminal : null;
            }
        }
        var located = AgentOutbox.Find(caller, run);
        if (located is not null && IsLegacyRunRecord(located))
        {
            if (located.Running) return null;
            if (!LegacyWorkerProfileExists(identity.Database, preset, located.WorkerId)) return null;
            return located.SubagentReport();
        }
        // A task record may outlive its profile folder or predate the worker file.
        // Recovery still settles the durable receipt as interrupted without starting work.
        using (var parentDb = new MemoryDb(identity.Database))
        {
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(parentDb);
            var record = AgentOutbox.MigrateLegacy(parentDb, run, owner, session) ?? AgentOutbox.Find(parentDb, run);
            if (record is null) return null;
            if (record.Running)
            {
                var (status, message) = AgentOutbox.LegacySubagentRecovery(parentDb, record);
                if (status == "interrupted") message = WorkerInterruptedMessage;
                var recovered = AgentOutbox.Recover(parentDb, run, owner, session, status, message);
                if (recovered.Record is { Running: false } terminal)
                {
                    if (recovered.Changed) PublishRun(identity.Database, preset, terminal.SubagentReport());
                    if (recovered.Notified) notificationQueued(preset);
                    return terminal.SubagentReport();
                }
                return null;
            }
            return record.SubagentReport();
        }
    }

    internal Task<CancelReceipt> CancelRun(MemoryDb caller, string preset, SubagentRunRequest input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var run = WorkspaceIds.Require(input.Run);
        var identity = AuthorizeRun(caller, preset, run);
        lock (gate)
        {
            var located = AgentOutbox.Find(caller, run);
            if (located is not null && IsLegacyRunRecord(located))
                throw new UnauthorizedAccessException("Legacy plugin workers are read-only history.");
            var store = StoreFor(preset, identity.Database, identity.PresetRoot, false);
            if (TryFindLegacyWorkerByRun(store, run, out _, out _))
                throw new UnauthorizedAccessException("Legacy plugin workers are read-only history.");
            using var db = new MemoryDb(WritableDatabase(caller, preset, identity));
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(db);
            var record = AgentOutbox.MigrateLegacy(db, run, owner, session) ?? AgentOutbox.Find(db, run);
            if (record is not null && IsLegacyRunRecord(record))
                throw new UnauthorizedAccessException("Legacy plugin workers are read-only history.");
            if (record is null)
                return RestoreRun(caller, preset, run) is not null
                    ? Task.FromResult(new CancelReceipt(false)) : throw Unavailable();
            if (record.Owner != owner || record.Session != session) throw Unavailable();
            var result = AgentOutbox.Cancel(db, owner, session, run);
            if (result.TerminalChanged && result.Record is { } terminal)
            {
                PublishRun(identity.Database, preset, terminal.SubagentReport());
                if (result.Notified) notificationQueued(preset);
            }
            return Task.FromResult(new CancelReceipt(result.Requested));
        }
    }

    internal FlowSession.Binding WatchRun(MemoryDb caller, string preset, string run)
    {
        WorkspaceIds.Require(run);
        var identity = AuthorizeRun(caller, preset, run);
        void Authorize() => AuthorizeRun(caller, preset, run);
        lock (gate)
        {
            Authorize();
            var key = (TopicDatabase(identity.Database), run);
            if (!runTopics.TryGetValue(key, out var topic))
            {
                topic = new FlowTopic();
                if (FindRun(identity.Database, run) is { } worker)
                {
                    var stored = AgentOutbox.Find(caller, run);
                    var current = stored is { Running: true }
                        ? stored.SubagentReport()
                        : new SubagentRunUpdate(worker.Id, run, worker.Name, "running", "");
                    topic.Emit(RunValue(current), null);
                    runTopics.Add(key, topic);
                }
                else
                {
                    var receipt = RestoreRun(caller, preset, run) ?? throw Unavailable();
                    topic.Emit(RunValue(receipt), null);
                    topic.Complete();
                }
            }
            return new(topic, _ => Authorize(), mode =>
            {
                if (mode is not ("state" or "current")) throw new ArgumentException("Watch a subagent run as StateFlow.");
                Authorize();
            }, FlowOrigin.SubagentRun(identity.Owner, run));
        }
    }

    internal async IAsyncEnumerable<SubagentRunUpdate> ReadRun(MemoryDb caller, string preset, SubagentRunRequest input,
        [EnumeratorCancellation] CancellationToken token)
    {
        var binding = WatchRun(caller, preset, input.Run);
        var signal = Channel.CreateBounded<bool>(1);
        using var reader = binding.Topic.Open("state", () => signal.Writer.TryWrite(true), binding.Authorize);
        while (!reader.Completed && await signal.Reader.WaitToReadAsync(token))
        {
            signal.Reader.TryRead(out _);
            if (reader.Read(out var item)) yield return SubagentRunSkill.MethodWatchRun.ReadItem(item!.Value);
        }
    }

    private void PublishRun(string database, string preset, SubagentRunUpdate report)
    {
        if (!runTopics.Remove((TopicDatabase(database), report.Run), out var topic)) return;
        topic.Emit(RunValue(report), null);
        topic.Complete();
    }

    internal static JsonNode RunValue(SubagentRunUpdate report) => SubagentRunSkill.MethodWatchRun.WriteItem(report);

    private static UnauthorizedAccessException Unavailable() => new("This subagent run is unavailable.");
}
