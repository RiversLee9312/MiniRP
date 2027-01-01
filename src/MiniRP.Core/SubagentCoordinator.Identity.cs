using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class SubagentCoordinator
{
    private sealed record ParentInfo(string Database, string Preset, string Owner, string Session, string Address,
        bool PresetRoot);

    private sealed record Caller(string Preset, string Database, string Owner, string Session, string Role,
        string Address, int Depth, bool PresetRoot);

    internal static bool IsPresetDatabase(string database, string preset)
    {
        if (!WorkspaceIds.IsValid(preset) || database.Length == 0) return false;
        try
        {
            var full = Path.GetFullPath(database);
            var directory = Path.GetDirectoryName(full);
            if (directory is null || !string.Equals(Path.GetFileName(full), "agent.sqlite", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(directory), preset, StringComparison.Ordinal)) return false;
            var parent = Path.GetDirectoryName(directory);
            return parent is not null && string.Equals(Path.GetFileName(parent), "preset_sessions", StringComparison.Ordinal);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string Canonical(string path)
    {
        var full = Path.GetFullPath(path);
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }

    private static bool SamePath(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0) return false;
        try { return Canonical(left) == Canonical(right); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static bool IsStoredWorkerId(string id) => WorkspaceIds.IsValid(id) ||
        id.Length == 12 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static bool LegacyWorkerProfileExists(string database, string preset, string id)
    {
        if (!IsPresetDatabase(database, preset) || !IsStoredWorkerId(id)) return false;
        var directory = Path.GetDirectoryName(Path.GetFullPath(database));
        return directory is not null && File.Exists(Path.Combine(directory, "plugin_agents", id, "worker.json"));
    }

    private string PresetDatabase(string preset) => SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));

    private string DirectoryFor(string preset, string database, bool presetRoot)
    {
        if (presetRoot && IsPresetDatabase(database, preset)) return SessionFiles.PluginDirectory(root, preset);
        var full = Path.GetFullPath(database);
        var directory = Path.GetDirectoryName(full) ?? throw new UnauthorizedAccessException("The session database is unavailable.");
        var stem = Path.GetFileNameWithoutExtension(full);
        return Path.Combine(directory, stem + ".subagents");
    }

    private WorkerStore StoreFor(string preset, string database, bool presetRoot) =>
        new(preset, Canonical(database), DirectoryFor(preset, database, presetRoot), presetRoot);

    private WorkerStore StoreFor(Caller caller) =>
        StoreFor(caller.Preset, caller.Database, caller.PresetRoot);

    private static string? RoleForProfile(string name) => name switch
    {
        "PresetAgent" => "preset",
        "ChatAgent" => "chat",
        "EnvAgent" => "env",
        "CopilotAgent" => "copilot",
        "TemporaryAgent" => "temporary",
        _ => null
    };

    private static string AddressFor(string role, JsonObject context)
    {
        if (role == "preset") return "PresetAgent";
        if (role == "env") return "EnvAgent";
        if (role == "chat" && context.GetString("participant") is { Length: > 0 } participant &&
            context.GetBoolean("_ensemble")) return participant;
        if (role == "copilot" && context.GetString("participant") is { Length: > 0 } player &&
            context.GetBoolean("_ensemble")) return player;
        return role switch
        {
            "chat" => "ChatAgent",
            "copilot" => "CopilotAgent",
            "temporary" => "TemporaryAgent",
            _ => role
        };
    }

    private Caller ResolveCaller(JsonObject context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var preset = WorkspaceIds.Require(context.GetString("preset"));
        var database = context.GetString("_agent_database");
        if (database.Length > 0)
        {
            var full = Canonical(database);
            using var db = new MemoryDb(full);
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(db);
            var execution = context["_agent_execution"] as JsonObject ??
                throw new UnauthorizedAccessException("A verified agent execution is required.");
            if (execution.GetString("kind") != "agent") throw new UnauthorizedAccessException();
            var executionName = execution.GetString("name");
            if (execution.GetString("uuid") != HarnessExecution.Agent(session, executionName).Subject)
                throw new UnauthorizedAccessException();
            var role = RoleForProfile(executionName) ?? throw new UnauthorizedAccessException("This agent cannot manage subagents.");
            if (!SupportsAgent(role)) throw new UnauthorizedAccessException("This agent cannot manage subagents.");
            var presetRoot = IsPresetDatabase(full, preset);
            if (presetRoot != (role == "preset"))
                throw new UnauthorizedAccessException("This session database does not match the agent identity.");
            var selfJson = db.Get(WorkerSelfKey);
            if (selfJson is not null)
            {
                if (presetRoot) throw new UnauthorizedAccessException("This subagent identity is unavailable.");
                var self = JsonValues.ParseObject(selfJson);
                if (self.GetString("preset") != preset) throw new UnauthorizedAccessException("This subagent belongs to another preset.");
                var selfRole = self.GetString("role");
                if (selfRole.Length > 0 && selfRole != role) throw new UnauthorizedAccessException("This subagent role is unavailable.");
                var workerId = self.GetString("id");
                if (!IsStoredWorkerId(workerId)) throw new UnauthorizedAccessException("This subagent identity is invalid.");
                var depth = self.GetInt32("depth");
                if (depth is < 1 or > MaxDelegationDepth) throw new UnauthorizedAccessException("This subagent delegation is invalid.");
                _ = Canonical(self.GetString("parent_database"));
                var parentOwner = self.GetString("parent_owner");
                var selfParentSession = self.GetString("parent_session");
                var parentAddress = self.GetString("parent_address");
                if (parentOwner.Length == 0 || !WorkspaceIds.IsValid(selfParentSession) || parentAddress.Length == 0)
                    throw new UnauthorizedAccessException("This subagent parent is unavailable.");
                return new(preset, full, owner, session, role, workerId, depth, false);
            }
            if (role is not ("preset" or "chat" or "env" or "copilot"))
                throw new UnauthorizedAccessException("Only a conversation session or its subagent can manage subagents.");
            return new(preset, full, owner, session, role, AddressFor(role, context), 0, presetRoot);
        }
        // Direct host API compatibility for the original preset coordinator surface.
        if (context.GetString("agent") != "preset")
            throw new UnauthorizedAccessException("A verified agent session is required.");
        var contextSession = context.GetString("session");
        if (contextSession.Length > 0 && contextSession != "preset-" + preset)
            throw new UnauthorizedAccessException("Only the parent session can manage its subagents.");
        var presetDatabase = Canonical(PresetDatabase(preset));
        using (var db = new MemoryDb(presetDatabase))
        {
            var (owner, session) = AgentOutbox.EnsureSessionIdentity(db);
            return new(preset, presetDatabase, owner, session, "preset", "PresetAgent", 0, true);
        }
    }

    private ParentInfo ParentFor(Caller caller) =>
        new(caller.Database, caller.Preset, caller.Owner, caller.Session, caller.Address, caller.PresetRoot);
}
