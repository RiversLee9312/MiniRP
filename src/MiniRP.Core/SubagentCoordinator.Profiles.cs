using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator
{
    private sealed record WorkerStore(string Preset, string Database, string Directory, bool PresetRoot);

    // Archiving and resuming change the durable profile. Run outcomes live
    // in the parent's Outbox and are never overwritten by a profile edit.
    private enum ProfileMode { TrackRun, Archived, Idle }

    private static ProfileMode Profile(JsonObject state) => state.GetString("profile_status") switch
    {
        "archived" => ProfileMode.Archived,
        "idle" => ProfileMode.Idle,
        _ => ProfileMode.TrackRun
    };

    private static string DisplayStatus(ProfileMode mode, string? runStatus) => mode switch
    {
        ProfileMode.Archived => "archived",
        ProfileMode.Idle => "idle",
        _ => runStatus ?? "idle"
    };

    private static void ChangeProfile(JsonObject state, ProfileMode mode)
    {
        if (mode == ProfileMode.TrackRun) state.Remove("profile_status");
        else state["profile_status"] = DisplayStatus(mode, null);
        state["status"] = DisplayStatus(mode, "running");
    }

    private bool OwnsProfile(WorkerStore store, JsonObject state)
    {
        var parent = state.GetString("parent_database");
        if (parent.Length > 0 && !SamePath(parent, store.Database)) return false;
        var preset = state.GetString("preset");
        if (preset.Length > 0 && preset != store.Preset) return false;
        if (parent.Length == 0 && state.GetInt32("subagent_version") >= WorkerOwnershipVersion) return false;
        if (parent.Length == 0 && !store.PresetRoot) return false;
        return true;
    }

    private ParentInfo ParentFromState(WorkerStore store, JsonObject state)
    {
        var database = state.GetString("parent_database");
        if (database.Length == 0) database = store.Database;
        else database = Canonical(database);
        var owner = state.GetString("parent_owner");
        var session = state.GetString("parent_session");
        if (!WorkspaceIds.IsValid(session) || owner.Length == 0)
        {
            using var parent = new MemoryDb(database);
            (owner, session) = AgentOutbox.EnsureSessionIdentity(parent);
        }
        var address = state.GetString("parent_address");
        if (address.Length == 0) address = "PresetAgent";
        var presetRoot = state["parent_preset_root"] is JsonValue ? state.GetBoolean("parent_preset_root") : store.PresetRoot;
        return new(database, store.Preset, owner, session, address, presetRoot);
    }

    private static bool IsLegacyState(JsonObject state) =>
        state.GetBoolean("legacy") || state.GetInt32("subagent_version") < WorkerOwnershipVersion;

    private static bool IsRetiredWorkerRole(string role) =>
        role.Length > 0 && (AgentRoles.Retired.Contains(role, StringComparer.Ordinal) ||
            !AgentTemplate.Roles.Contains(role, StringComparer.Ordinal));

    private static bool IsReadOnlyProfile(JsonObject state, int version) =>
        IsLegacyState(state) || version < WorkerProfileVersion ||
        state["template"] is null or JsonValue ||
        IsRetiredWorkerRole(state.GetString("role")) ||
        IsRetiredWorkerRole(state.GetString("template_role"));

    private static bool IsReadOnlyWorker(JsonObject state) =>
        IsReadOnlyProfile(state, state.GetInt32("profile_version"));

    private static JsonObject ToolState(JsonObject state)
    {
        var result = (JsonObject)state.DeepClone();
        result.Remove("profile_status");
        result.Remove("profile_version");
        result.Remove("parent_database");
        result.Remove("parent_address");
        result.Remove("parent_session");
        result.Remove("parent_owner");
        result.Remove("parent_preset_root");
        result.Remove("preset");
        result.Remove("subagent_version");
        result.Remove("template_role");
        result.Remove("depth");
        var status = state.GetString("status");
        if (status is "archived" or "idle") result["archived"] = status == "archived";
        if (result.Remove("template_name", out var templateName)) result["templateName"] = templateName;
        if (result.Remove("_run", out var run) && run is not null) result["run"] = run.DeepClone();
        if (!state.GetBoolean("legacy")) result.Remove("legacy");
        return result;
    }

    private static string WorkerDatabase(WorkerStore store, string id)
    {
        var folder = Path.Combine(store.Directory, id);
        var repair = Path.Combine(folder, RepairDatabase);
        // Preserve the isolated database of an older read-only worker profile.
        if (File.Exists(repair)) return repair;
        return Path.Combine(folder, "session.sqlite");
    }

    private static readonly string[] WorkerProfileKeys =
        ["id", "name", "template", "role", "template_name", "template_role", "task", "_run", "profile_status",
         "subagent_version", "legacy", "depth", "parent_database", "parent_address", "parent_session",
         "parent_owner", "parent_preset_root", "preset"];
    private void Write(WorkerStore store, string id, JsonObject state)
    {
        var profile = new JsonObject { ["profile_version"] = WorkerProfileVersion };
        foreach (var key in WorkerProfileKeys)
            if (state[key] is { } value) profile[key] = value.DeepClone();
        AtomicFile.Write(Path.Combine(store.Directory, id, "worker.json"), JsonValues.Serialize(profile));
    }
    private const string WorkerArchivedMessage = "The agent was archived before the host stopped. Its saved context and tool outcomes remain available.";
    private const string WorkerInterruptedMessage = "The host stopped while the agent was working. Its saved context and tool outcomes remain available.";

    private JsonObject ReadState(WorkerStore store, string id)
    {
        var file = Path.Combine(store.Directory, id, "worker.json");
        if (!File.Exists(file)) throw new ArgumentException("There is no subagent with that ID in this session.");
        return JsonValues.ParseObject(File.ReadAllText(file));
    }

    private static OutboxTaskRecord? ReadRecordReadOnly(string database, string run)
    {
        if (!File.Exists(database)) return null;
        try
        {
            using var db = MemoryDb.ReadOnly(database);
            return db.HasEntriesTable() ? AgentOutbox.Find(db, run) : null;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private JsonObject ReadLegacyView(WorkerStore store, string id, JsonObject state)
    {
        var legacyStatus = state.GetString("status");
        var hadLegacyResult = state["result"] is not null;
        var legacyResult = hadLegacyResult ? JsonValues.GetText(state["result"]) : "";
        if (state["template"] is null or JsonValue)
        {
            var href = AssetUrlValue.RequireHref(state.GetString("template", AgentTemplate.BaseUrl("plugin")));
            state["template"] = AssetUrlValue.Write(href);
        }
        var archived = state.GetBoolean("archived") || legacyStatus == "archived";
        state.Remove("archived");
        state.Remove("status");
        state.Remove("result");
        state["legacy"] = true;
        state["profile_version"] = WorkerProfileVersion;
        var mode = archived ? ProfileMode.Archived : legacyStatus == "idle" && hadLegacyResult ? ProfileMode.Idle : ProfileMode.TrackRun;
        ChangeProfile(state, mode);
        if (running.ContainsKey((store.Database, id)))
        {
            state["status"] = archived ? "archived" : "running";
            return state;
        }
        OutboxTaskRecord? record = null;
        var run = state.GetString("_run");
        if (WorkspaceIds.IsValid(run)) record = ReadRecordReadOnly(store.Database, run);
        var legacyShouldRecover = legacyStatus == "running" ||
            legacyStatus is "archived" or "idle" && !hadLegacyResult;
        string? reportStatus = null;
        string? reportResult = null;
        if (record is { Running: false })
        {
            reportStatus = record.Status;
            reportResult = record.Result;
        }
        else if (hadLegacyResult && legacyStatus is "finished" or "failed" or "cancelled" or "interrupted" or "archived")
        {
            reportStatus = legacyStatus;
            reportResult = legacyResult;
        }
        else if (legacyShouldRecover)
        {
            reportStatus = archived ? "archived" : "interrupted";
            reportResult = archived ? WorkerArchivedMessage : WorkerInterruptedMessage;
        }
        var status = DisplayStatus(mode, reportStatus ?? (legacyStatus.Length > 0 ? legacyStatus : null));
        string? result = reportResult;
        if (mode == ProfileMode.Archived && result is null)
            result = hadLegacyResult ? legacyResult : WorkerArchivedMessage;
        else if (mode == ProfileMode.Idle && result is null && hadLegacyResult)
            result = legacyResult;
        else if (result is null && hadLegacyResult && record is null)
            result = legacyResult;
        state["status"] = status;
        if (result is not null) state["result"] = result;
        else state.Remove("result");
        return state;
    }

    private JsonObject Read(WorkerStore store, string id)
    {
        var state = ReadState(store, id);
        var version = state.GetInt32("profile_version");
        var readOnly = IsReadOnlyProfile(state, version);
        var recordedParent = state.GetString("parent_database");
        if (recordedParent.Length > 0 && !SamePath(recordedParent, store.Database))
            throw new UnauthorizedAccessException("This subagent belongs to another session.");
        var recordedPreset = state.GetString("preset");
        if (recordedPreset.Length > 0 && recordedPreset != store.Preset)
            throw new UnauthorizedAccessException("This subagent belongs to another preset.");
        if (recordedParent.Length == 0 && !readOnly && !store.PresetRoot)
            throw new UnauthorizedAccessException("This subagent belongs to another session.");
        if (readOnly && !store.PresetRoot)
            throw new UnauthorizedAccessException("Legacy plugin workers remain read-only history in their original preset.");
        if (readOnly) return ReadLegacyView(store, id, state);
        var mode = Profile(state);
        if (running.ContainsKey((store.Database, id)))
        {
            state["status"] = mode == ProfileMode.Archived ? "archived" : "running";
            state.Remove("result");
            return state;
        }
        var notify = false;
        OutboxTaskRecord? record = null;
        var run = state.GetString("_run");
        if (WorkspaceIds.IsValid(run))
        {
            using var parentDb = new MemoryDb(store.Database);
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(parentDb);
            record = AgentOutbox.MigrateLegacy(parentDb, run, owner, session) ?? AgentOutbox.Find(parentDb, run);
            if (record is { Running: true })
            {
                var (recoveredClass, _) = AgentOutbox.LegacySubagentRecovery(parentDb, record);
                var terminalStatus = mode == ProfileMode.Archived || recoveredClass == "archived"
                    ? "archived" : "interrupted";
                var terminalMessage = terminalStatus == "archived" ? WorkerArchivedMessage : WorkerInterruptedMessage;
                var recovered = AgentOutbox.Recover(parentDb, run, owner, session, terminalStatus, terminalMessage);
                if (recovered.Record is { } terminal)
                {
                    record = terminal;
                    if (recovered.Changed)
                    {
                        notify |= recovered.Notified;
                        PublishRun(store.Database, store.Preset, terminal.SubagentReport());
                    }
                }
            }
        }
        state["status"] = DisplayStatus(mode, record?.Status);
        if (record is { Running: false } finished) state["result"] = finished.Result;
        else state.Remove("result");
        if (notify) notificationQueued(store.Preset);
        return state;
    }
}
