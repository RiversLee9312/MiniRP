using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private async Task SelectConversation(string preset, string? id, CancellationToken token, bool fromHomeSend = false)
    {
        if (ensemble is not null && id == Workspace.ChatId && preset == Workspace.PresetId)
        {
            activeEnsembleChat = "";
            Workspace.Pacing.Watch("");
            EmitLoaded(presetConversation!, fromHomeSend);
            EmitEnvironmentQuestion();
            Volatile.Read(ref copilot)?.Refresh();
            QueuePresetNotifications(preset);
            return;
        }
        Volatile.Read(ref roomActivity)?.Cancel();
        Volatile.Read(ref roomAgentMail)?.Cancel("");
        var prepared = await PrepareConversation(preset, id, token);
        ActivateConversation(prepared, string.IsNullOrEmpty(id), fromHomeSend);
    }

    private sealed record PreparedConversation(Workspace Workspace, PresetConversation Preset, Dictionary<string, AgentSession> Sessions,
        EnsembleConversation? Ensemble, Dictionary<string, RoomCharacter> Characters, PageSource Web);

    private async Task<PreparedConversation> PrepareConversation(string preset, string? id, CancellationToken token)
    {
        var nextWorkspace = new Workspace(Workspace.Root, seedDefaultPreset: false);
        nextWorkspace.Select(preset, id);
        if (string.IsNullOrEmpty(id) && nextWorkspace.Mode != "ensemble" && nextWorkspace.ChatGreeting.Length > 0)
            nextWorkspace.Chat[GreetingPending] = true;
        nextWorkspace.Chat["mode"] ??= nextWorkspace.Mode;
        ConversationTitle.ClearLegacyTitle(nextWorkspace.Chat);
        var nextPreset = LoadPresetConversation(nextWorkspace);
        var nextSessions = new Dictionary<string, AgentSession>(StringComparer.Ordinal);
        var nextEnsemble = nextWorkspace.Mode == "ensemble" ? new EnsembleConversation(nextWorkspace,
            reply => ConversationVersions.Capture(nextWorkspace, nextSessions, reply)) : null;
        var nextCharacters = new Dictionary<string, RoomCharacter>(StringComparer.Ordinal);
        var nextWeb = CreatePageSource(nextWorkspace, nextWorkspace.ChatRoot);
        try
        {
            foreach (var role in new[] { "chat", "search", "env", "preset" })
            {
                var database = role == "preset" ? nextPreset.Database : SessionFiles.Conversation(nextWorkspace.ChatRoot, role);
                var previous = role == "preset" ? nextPreset.LegacySession : nextWorkspace.Chat.GetObject(role);
                nextSessions[role] = CreateWorkspaceSession(role, database, previous, nextWorkspace);
            }
            if (nextEnsemble is not null)
            {
                if (nextWorkspace.ChatGreeting.Length > 0)
                    containers.Select(new(nextWorkspace.PresetId, nextWorkspace.ChatId, nextSessions["chat"].Db.Path));
                await PrepareRoom(nextWorkspace, nextEnsemble, nextCharacters, nextSessions["env"], string.IsNullOrEmpty(id), token);
            }
            token.ThrowIfCancellationRequested();
        }
        catch
        {
            if (nextEnsemble is not null && nextWorkspace.ChatGreeting.Length > 0)
                containers.Select(Workspace.ChatId.Length > 0
                    ? new(Workspace.PresetId, Workspace.ChatId, sessions["chat"].Db.Path) : null);
            foreach (var character in nextCharacters.Values) character.Dispose();
            foreach (var session in nextSessions.Values)
            {
                session.Dispose();
            }

            throw;
        }
        return new(nextWorkspace, nextPreset, nextSessions, nextEnsemble, nextCharacters, nextWeb);
    }

    private void ActivateConversation(PreparedConversation prepared, bool created, bool fromHomeSend)
    {
        var (nextWorkspace, nextPreset, nextSessions, nextEnsemble, nextCharacters, nextWeb) = prepared;
        CloseRoomAgents();
        foreach (var session in sessions.Values)
        {
            session.Dispose();
        }
        Volatile.Write(ref roomCharacters, nextCharacters);
        sessions.Clear();
        trace.Clear();
        displayAssets.Clear();
        Workspace = nextWorkspace;
        ensemble = nextEnsemble;
        activeEnsembleChat = "";
        nextWorkspace.Pacing.ReadingSpeed = Volatile.Read(ref readingSpeed);
        nextWorkspace.Pacing.Activate();
        presetConversation = nextPreset;
        foreach (var session in nextSessions)
        {
            sessions[session.Key] = session.Value;
        }
        containers.Select(new(Workspace.PresetId, Workspace.ChatId, sessions["chat"].Db.Path));

        search = new(Workspace, sessions["search"], nextWeb);
        chat = new(Workspace, sessions["chat"], search);
        environment = new(Workspace, sessions["env"], CreatePageSource(Workspace, Workspace.ChatRoot, owner: "EnvAgent"),
            (title, replaceManual, ct) => UpdateRoomTitle(nextWorkspace, title, "generated", replaceManual, ct));
        presets = CreatePresetAgent(sessions["preset"]);
        if (created || nextEnsemble?.Migrated == true) Workspace.Save();
        var mail = new RoomAgentMail(this, Workspace, nextEnsemble is null ? ["chat", "env"] : ["env"]);
        Volatile.Write(ref roomAgentMail, mail);
        if (nextEnsemble is not null)
        {
            var activity = new RoomActivity(this, nextWorkspace, nextEnsemble, nextCharacters);
            Volatile.Write(ref roomActivity, activity);
            activity.Start();
        }
        EmitLoaded(nextPreset, fromHomeSend);
        if (nextEnsemble is not null) EmitRoomPause();
        EmitEnvironmentQuestion();
        nextWorkspace.Pacing.ObserveNetwork(nextEnsemble is not null, state =>
        {
            Emit(new() { ["kind"] = "room_network", ["preset"] = nextWorkspace.PresetId, ["chat"] = nextWorkspace.ChatId, ["state"] = state });
            if (state.Length == 0) Volatile.Read(ref roomActivity)?.CheckIdle();
        });
        nextWorkspace.Pacing.ObservePause(paused => NotifyEnvironmentOfPause(nextWorkspace, paused),
            nextSessions["env"].Db.Get(EnvironmentPauseState) == "true");
        SyncCopilot();
        mail.Wake("env");
        if (nextEnsemble is null) mail.Wake("chat");
        QueuePresetNotifications(nextWorkspace.PresetId);
    }

    private void EmitLoaded(PresetConversation conversation, bool fromHomeSend)
    {
        lock (Workspace.RoomGate)
        lock (presetTraceGate)
        {
            var history = WebHistory ? new JsonObject() : null;
            var item = new JsonObject
            {
                ["kind"] = "loaded",
                ["from_home_send"] = fromHomeSend,
                ["copilot_enabled"] = Workspace.CopilotEnabled,
                ["draft"] = JsonValues.Clone(Workspace.Chat["draft"]),
                ["ensemble_chats"] = ensemble?.List(),
                ["ensemble_groups"] = ensemble?.Groups.DeepClone(),
                ["participants"] = ensemble?.Agents.DeepClone(),
                ["activity"] = ensemble is null ? null : Volatile.Read(ref roomActivity)?.Snapshot() ?? new JsonArray(),
                ["private_in_story"] = true,
                ["chat"] = new JsonObject
                {
                    ["id"] = Workspace.ChatId,
                    ["name"] = Workspace.Chat.GetString("name"),
                    ["display_name"] = ConversationTitle.Display(Workspace.Chat),
                    ["untitled_branch"] = Workspace.Chat.GetString("name").Length == 0 && Workspace.Chat.GetString("parent_chat").Length > 0,
                    ["blocks"] = transcriptProjection.ProjectRoom(Workspace, conversation, history)
                },
                ["preset"] = Workspace.PresetId,
                ["config"] = Workspace.Config.DeepClone()
            };
            if (history is not null) item["history"] = history;
            Emit(item);
            foreach (var role in new[] { "chat", "env", "preset" }) EmitRunRecovery(role);
        }
    }

    private async Task OpenConversationBranch(JsonObject command, CancellationToken token)
    {
        if (command.GetString("chat") != Workspace.ChatId)
        {
            throw new InvalidOperationException("The conversation has changed.");
        }
        var mode = command.GetString("mode", "replay");
        var branchAgent = command.GetString("agent", "chat");
        if (mode is not ("replay" or "edit" or "reply") ||
            branchAgent is not ("chat" or "env" or "preset") || mode == "replay" && branchAgent != "chat")
            throw new ArgumentException("Unknown branch mode.");
        RequirePreset(command);
        RequireAgent(command, branchAgent);
        if (branchAgent == "preset")
        {
            var fork = presetConversation!.Fork(Workspace, command.GetString("block"), mode == "reply", presetTraceGate, token);
            (await catalog).Preset(fork.Id, fork.Name);
            Emit(new() { ["kind"] = "library_changed", ["presets_changed"] = true });
            ShowHome(fork.Id, notify: false);
            OpenPresetEditor(command.GetString("request"), created: true, selected: true);
            return;
        }
        var sceneId = command.GetString("conversation");
        var markerId = command.GetString("block");
        var roles = sessions.Keys.Where(role => role != "preset");
        JsonArray? sceneBlocks = null;
        (string Id, string Input, JsonArray Attachments, JsonObject? OpenUiAction) branch;
        lock (Workspace.RoomGate)
        {
            if (sceneId.Length > 0)
            {
                var room = ensemble ?? throw new InvalidOperationException("Choose an ensemble room.");
                sceneBlocks = (JsonArray)room.TraceBlocks(sceneId, "").DeepClone();
            }
            branch = ConversationVersions.Fork(Workspace, markerId, roles,
                afterReply: mode == "reply", seedDraft: mode == "edit", agent: branchAgent, sceneBlocks: sceneBlocks, scene: sceneId);
        }
        await SelectConversation(Workspace.PresetId, branch.Id, token);
        if (sceneId.Length > 0)
        {
            SelectEnsembleChat(new() { ["chat"] = branch.Id, ["conversation"] = sceneId });
            Emit(new() { ["kind"] = "ensemble_branch_opened", ["chat"] = branch.Id,
                ["conversation"] = sceneId, ["private_participant"] = ensemble!.PrivateParticipant(sceneId) });
            if (mode == "replay")
                await SubmitEnsembleMessage(new() { ["chat"] = branch.Id, ["conversation"] = sceneId,
                    ["role"] = sceneBlocks!.First(b => b.GetString("id") == command.GetString("block")).GetString("role"),
                    ["text"] = branch.Input, ["attachments"] = branch.Attachments.DeepClone(),
                    ["open_ui_action"] = branch.OpenUiAction?.DeepClone() }, token);
        }
        else if (mode == "replay")
            await RunMessage("chat", branch.Input, false, branch.Attachments, token, openUiAction: branch.OpenUiAction);
    }
}
