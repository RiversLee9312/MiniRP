using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private PageSource CreatePageSource(Workspace workspace, string sessionRoot, string? owner = null,
        Action<JsonObject>? workerTrace = null, bool copilotResponse = false, bool presetTask = false,
        Func<JsonObject>? fetchContext = null, Func<string, bool>? canReadChat = null)
    {
        var workerRouting = workerTrace is null ? null : Volatile.Read(ref routing);
        Routing Selected() => workerRouting ?? turnRouting;
        var browser = new BrowserAgent(Port, (job, parent) =>
        {
            var context = presetTask
                ? new JsonObject { ["agent"] = "fetch", ["preset"] = workspace.PresetId }
                : fetchContext?.Invoke() ?? PluginEnvironment("fetch");
            var session = "fetch-" + job;
            context["session"] = session;
            var fetch = agentSessions.Open(AgentTemplate.BuiltIn("fetch"), SessionFiles.Fetch(sessionRoot, job), () => Selected().For("fetch"),
                () => context, (item, info) =>
                {
                    item["session"] = session;
                    if ((parent ?? owner) is { } parentAgent) item["parent_agent"] = parentAgent;
                    if (owner is not null)
                    {
                        item["agent"] = owner;
                        item["speaker"] = "BrowserAgent";
                    }
                    if (workerTrace is null) Record(item, sessionInfo: info);
                    else workerTrace(item);
                }, canReadChat: canReadChat, presetWorkspace: presetTask ? workspace : null, conversationWorkspace: presetTask ? null : workspace);
            fetch.CanRunDuringCopilotResponse = copilotResponse;
            fetch.RunsWhileRoomPaused = owner == "EnvAgent";
            return fetch;
        }, () => workspace.AgentPrompt("fetch"));
        return new(Port, browser, () => Selected().Settings);
    }

    private PresetAgent CreatePresetAgent(AgentSession session)
    {
        var preset = Workspace.PresetId;
        var web = CreatePageSource(Workspace, SessionFiles.PresetDirectory(Workspace.Root, preset), owner: "PresetAgent", presetTask: true);
        return new(Workspace, session, plugins, web);
    }

    private AgentSession CreateWorkspaceSession(string role, string database, JsonObject? previous, Workspace workspace)
    {
        var session = agentSessions.Open(AgentTemplate.BuiltIn(role), database, () => (roomMailRouting.Value ?? turnRouting).For(role), () => PluginEnvironment(role),
            (item, info) =>
            {
                if (roomMailRouting.Value is not null && item.GetString("kind") == "delta" && item.GetString("type") == "content") return;
                Record(item, sessionInfo: info);
            },
            () => RoomSkills(role),
            role == "env" ? target => ensemble?.List().Any(chat => chat.GetString("id") == target) == true : null,
            presetWorkspace: role == "preset" ? workspace : null,
            conversationWorkspace: role == "preset" ? null : workspace);
        try
        {
            if (!session.HasHistory && previous?["history"] is JsonArray legacy)
                session.Restore(legacy, previous.GetString("summary"));
            session.ConfigureWorldMode(role == "chat" ? workspace.AgenticSearch : null);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private void EnsurePresetSession()
    {
        if (presetConversation is not null) return;
        EnsurePresetSelected();
        var conversation = LoadPresetConversation(Workspace);
        var session = CreateWorkspaceSession("preset", conversation.Database, conversation.LegacySession, Workspace);
        sessions.Add("preset", session);
        presetConversation = conversation;
        presets = CreatePresetAgent(session);
    }

    private void OpenPresetEditor(string request, bool created = false, bool selected = false)
    {
        EnsurePresetSession();
        lock (presetTraceGate)
        {
            var history = WebHistory ? new JsonObject() : null;
            var item = new JsonObject
            {
                ["kind"] = "preset_opened",
                ["request"] = request,
                ["created"] = created,
                ["selected"] = selected,
                ["preset"] = Workspace.PresetId,
                ["config"] = Workspace.Config.DeepClone(),
                ["draft"] = presetConversation!.Draft?.DeepClone(),
                ["blocks"] = transcriptProjection.ProjectPreset(Workspace, presetConversation!, history)
            };
            if (history is not null) item["history"] = history;
            Emit(item);
            EmitRunRecovery("preset");
        }
    }

    private void EmitRunRecovery(string role)
    {
        var pending = sessions.TryGetValue(role, out var session) && InteractiveRun.IsPending(session);
        Emit(new() { ["kind"] = "run_recovery", ["agent"] = role, ["available"] = pending,
            ["preset"] = Workspace.PresetId, ["chat"] = role == "preset" ? "" : Workspace.ChatId });
    }

    private static JsonObject LoadedBlock(JsonObject block, string? fallbackId = null)
    {
        var cleaned = (JsonObject)block.DeepClone();
        RemoveDeliveryMetadata(cleaned);
        cleaned.Remove(RunTraceJournal.Streaming);
        cleaned.Remove(RunTraceJournal.Position);
        cleaned.Remove(RunTraceJournal.Database);
        cleaned.Remove(RunTraceJournal.Call);
        if (string.IsNullOrWhiteSpace(cleaned.GetString("id"))) cleaned["id"] = fallbackId ?? JsonValues.NewId();
        if (!cleaned.ContainsKey("kind") && cleaned.GetString("role") is "user" or "system")
            cleaned["kind"] = cleaned.GetString("role");
        cleaned["running"] = false;
        return cleaned;
    }
}
