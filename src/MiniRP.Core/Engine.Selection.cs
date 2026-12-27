using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private async Task SelectConversation(string preset, string? id, CancellationToken token, bool fromHomeSend = false,
        string? switchPane = null)
    {
        if (Workspace.NeedsUpgrade(preset))
        {
            await ShowHome(preset);
            return;
        }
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
        var prepared = await PrepareConversationSwitch(preset, id, token);
        await ActivateConversation(prepared, string.IsNullOrEmpty(id), fromHomeSend, switchPane);
    }

    private sealed record PreparedConversation(Workspace Workspace, PresetConversation Preset, Dictionary<string, AgentSession> Sessions,
        EnsembleConversation? Ensemble, Dictionary<string, RoomCharacter> Characters, PageSource Web);

    private async Task<PreparedConversation> PrepareConversationSwitch(string preset, string? id, CancellationToken token)
    {
        var nextWorkspace = new Workspace(Workspace.Root, seedDefaultPreset: false) { UpgradePlugins = plugins };
        nextWorkspace.Select(preset, id);
        if (string.IsNullOrEmpty(id) && nextWorkspace.Mode != "ensemble" && nextWorkspace.ChatGreeting.Length > 0)
            nextWorkspace.RoomInfo[GreetingPending] = true;
        nextWorkspace.RoomInfo["mode"] ??= nextWorkspace.Mode;
        var nextPreset = LoadPresetConversation(nextWorkspace);
        var nextSessions = new Dictionary<string, AgentSession>(StringComparer.Ordinal);
        var nextEnsemble = nextWorkspace.Mode == "ensemble" ? new EnsembleConversation(nextWorkspace,
            reply => ConversationVersions.Capture(nextWorkspace, nextSessions, reply)) : null;
        var nextCharacters = new Dictionary<string, RoomCharacter>(StringComparer.Ordinal);
        var nextWeb = CreatePageSource(nextWorkspace, nextWorkspace.ChatRoot);
        try
        {
            foreach (var role in new[] { "chat", "env", "preset" })
            {
                var database = role == "preset" ? nextPreset.Database : SessionFiles.Conversation(nextWorkspace.ChatRoot, role);
                var previous = role == "preset" ? nextPreset.LegacySession : nextWorkspace.RoomInfo.GetObject(role);
                nextSessions[role] = CreateWorkspaceSession(role, database, previous, nextWorkspace);
            }
            if (nextEnsemble is not null)
            {
                if (nextWorkspace.ChatGreeting.Length > 0)
                    containers.Select(new(nextWorkspace.PresetId, nextWorkspace.ChatId, nextSessions["chat"].Db.Path));
                await PrepareRoom(nextWorkspace, nextEnsemble, nextCharacters, nextSessions["env"], string.IsNullOrEmpty(id), token);
            }
            token.ThrowIfCancellationRequested();
            // Once teardown begins, finish switching even if navigation is cancelled.
            // A failed drain still releases every newly prepared session below.
            await CloseRoomAgents();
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

    private async Task ActivateConversation(PreparedConversation prepared, bool created, bool fromHomeSend, string? switchPane)
    {
        var (nextWorkspace, nextPreset, nextSessions, nextEnsemble, nextCharacters, nextWeb) = prepared;
        foreach (var session in sessions.Values)
        {
            session.Dispose();
        }
        Volatile.Write(ref roomCharacters, nextCharacters);
        sessions.Clear();
        subagents.ClearPresetProjects();
        trace.Clear();
        displayAssets.Clear();
        Workspace = nextWorkspace;
        var index = await catalog;
        index.MarkRetryOpened(nextWorkspace.PresetId, nextWorkspace.ChatId);
        index.MarkRetryOpened("", nextWorkspace.PresetId);
        ensemble = nextEnsemble;
        activeEnsembleChat = "";
        lock (roomReadingGate) nextWorkspace.Pacing.ConfigureReading(readingSpeed, ensembleReadingAnimation);
        nextWorkspace.Pacing.ObserveQuestion(change => OnQuestionChanged(nextWorkspace, change));
        nextWorkspace.Pacing.Activate();
        presetConversation = nextPreset;
        foreach (var session in nextSessions)
        {
            sessions[session.Key] = session.Value;
        }
        QuestionRuntime.Restore(nextWorkspace, sessions, null);
        if (!nextWorkspace.CopilotEnabled) QuestionRuntime.CancelDisabledCopilot(nextWorkspace);
        if (sessions.TryGetValue("preset", out var presetSession))
            BindPresetPluginProject(Workspace, presetSession, createIfMissing: false);
        containers.Select(new(Workspace.PresetId, Workspace.ChatId, sessions["chat"].Db.Path));

        chat = new(Workspace, sessions["chat"], nextWeb);
        environment = new(Workspace, sessions["env"], CreatePageSource(Workspace, Workspace.ChatRoot, owner: "EnvAgent"),
            (title, replaceManual, ct) => UpdateRoomTitle(nextWorkspace, title, "generated", replaceManual && roomMailTurn.Value is null, ct),
            () => roomMailTurn.Value is null);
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
        EmitLoaded(nextPreset, fromHomeSend, switchPane);
        if (nextEnsemble is not null) EmitRoomPause();
        EmitEnvironmentQuestion();
        nextWorkspace.Pacing.ObserveNetwork(nextEnsemble is not null, state =>
        {
            Emit(new() { ["kind"] = "room_network", ["preset"] = nextWorkspace.PresetId, ["chat"] = nextWorkspace.ChatId, ["state"] = state });
            if (state.Length == 0) Volatile.Read(ref roomActivity)?.CheckIdle();
        });
        var environmentSession = nextSessions["env"];
        var (_, environmentSessionId) = AgentOutbox.EnsureSessionIdentity(environmentSession.Db, environmentSession.Name);
        nextWorkspace.Pacing.ObservePause(paused => NotifyEnvironmentOfPause(nextWorkspace, paused),
            environmentSession.Db.Get(EnvironmentPauseState) == "true", actorRole: "env", actorSession: environmentSessionId);
        await SyncCopilot();
        mail.Wake("env");
        if (nextEnsemble is null) mail.Wake("chat");
        QueuePresetNotifications(nextWorkspace.PresetId);
    }

    private void EmitLoaded(PresetConversation conversation, bool fromHomeSend, string? switchPane = null)
    {
        foreach (var role in new[] { "chat", "env", "preset" }) ReconcilePausedInput(role);
        lock (Workspace.RoomGate)
        lock (presetTraceGate)
        {
            var web = WebHistory;
            var history = web || AndroidHistory ? new JsonObject() : null;
            var item = new JsonObject
            {
                ["kind"] = "loaded",
                ["avatar"] = ChatAvatars.Entry(Workspace.RoomInfo),
                ["from_home_send"] = fromHomeSend,
                ["copilot_enabled"] = Workspace.CopilotEnabled,
                ["draft"] = JsonValues.Clone(Workspace.RoomInfo["draft"]),
                ["ensemble_chats"] = ensemble?.PlayerOverview(),
                ["ensemble_groups"] = ensemble?.Groups.DeepClone(),
                ["participants"] = ensemble?.Agents.DeepClone(),
                ["activity"] = ensemble is null ? null : Volatile.Read(ref roomActivity)?.Snapshot() ?? new JsonArray(),
                ["private_in_story"] = true,
                ["chat"] = new JsonObject
                {
                    ["id"] = Workspace.ChatId,
                    ["name"] = ConversationTitle.Name(Workspace.RoomInfo),
                    ["untitled_branch"] = ConversationTitle.IsUntitledBranch(Workspace.RoomInfo),
                    ["ensemble"] = Workspace.Mode == "ensemble",
                    ["blocks"] = transcriptProjection.ProjectRoom(Workspace, conversation, history, android: !web, switchPane: switchPane)
                },
                ["preset"] = Workspace.PresetId,
                ["upgrade_required"] = Workspace.UpgradeRequired,
                ["config"] = Workspace.Config.DeepClone()
            };
            if (history is not null) item["history"] = history;
            Emit(item);
            foreach (var role in new[] { "chat", "env", "preset" }) EmitRunRecovery(role);
        }
    }

    private static WorkspaceCatalog.RetryPoint RetryPoint(Workspace workspace, string agent, string scene, string block) =>
        agent == "preset" ? new("", workspace.PresetId, agent, "", block) :
            new(workspace.PresetId, workspace.ChatId, agent, scene, block);

    private WorkspaceCatalog? readyCatalog;

    private void ProjectRetries(Workspace workspace, JsonObject item, string scene)
    {
        item.Remove("retry_branches");
        item.Remove("retry_index");
        var kind = item.GetString("kind", item.GetString("role"));
        if (kind is not ("user" or "system" or "reply_end") || item.GetString("version").Length == 0) return;
        var input = kind == "reply_end" ? item.GetString("retry_block") : item.GetString("id", item.GetString("block"));
        if (input.Length == 0) return;
        var point = RetryPoint(workspace, item.GetString("agent", "chat"), scene, input);
        if (readyCatalog is not { } index) return;
        var variants = index.Variants(point);
        if (variants.Length < 2) return;
        var position = Array.IndexOf(variants, point.Owner);
        if (position < 0) return;
        var ids = new JsonArray();
        foreach (var id in variants) ids.AddNode(id);
        item["retry_branches"] = ids;
        item["retry_index"] = position;
    }

    private void OpenBranchScene(string chat, string scene)
    {
        SelectEnsembleChat(new() { ["chat"] = chat, ["conversation"] = scene });
        Emit(new() { ["kind"] = "ensemble_branch_opened", ["chat"] = chat,
            ["conversation"] = scene, ["private_participant"] = ensemble!.PrivateParticipant(scene) });
    }

    private async Task OpenConversationBranch(JsonObject command, CancellationToken token)
    {
        if (command.GetString("chat") != Workspace.ChatId)
        {
            throw new InvalidOperationException("The conversation has changed.");
        }
        var mode = command.GetString("mode", "replay");
        var branchAgent = command.GetString("agent", "chat");
        if (mode is not ("replay" or "edit" or "reply" or "switch") ||
            branchAgent is not ("chat" or "env" or "preset"))
            throw new ArgumentException("Unknown branch mode.");
        RequirePreset(command);
        RequireAgent(command, branchAgent);
        var sceneId = command.GetString("conversation");
        var markerId = command.GetString("block");
        if (sceneId.Length > 0 && (branchAgent != "chat" || ensemble is null))
            throw new InvalidOperationException("Choose an ensemble chat.");
        var index = await catalog;
        if (mode == "switch")
        {
            var target = WorkspaceIds.Require(command.GetString("target"));
            if (command.GetString("preset") != Workspace.PresetId) throw new InvalidOperationException("The preset has changed.");
            lock (branchAgent == "preset" ? presetTraceGate : Workspace.RoomGate)
            {
                var blocks = branchAgent == "preset" ? presetConversation!.Blocks :
                    sceneId.Length > 0 ? ensemble!.TraceBlocks(sceneId, "") : Workspace.Chat.GetArray("blocks");
                var marker = blocks.FirstOrDefault(row => row.GetString("id") == markerId);
                if (marker.GetString("kind") == "reply_end" && marker.GetString("agent") == branchAgent)
                    markerId = marker.GetString("retry_block");
                ConversationVersions.Find(blocks, markerId, false, branchAgent, sceneId.Length > 0);
                var point = RetryPoint(Workspace, branchAgent, sceneId, markerId);
                if (point.Owner == target || !index.Variants(point).Contains(target))
                    throw new InvalidOperationException("This retry branch is unavailable.");
            }
            if (branchAgent == "preset")
            {
                await ShowHome(target, notify: false);
                OpenPresetEditor(command.GetString("request"), selected: true);
                Emit(new() { ["kind"] = "library_changed", ["presets_changed"] = true });
            }
            else
            {
                await SelectConversation(Workspace.PresetId, target, token, switchPane: branchAgent);
                if (sceneId.Length > 0) OpenBranchScene(target, sceneId);
                Emit(new() { ["kind"] = "library_changed", ["preset"] = Workspace.PresetId });
            }
            return;
        }
        var origin = RetryPoint(Workspace, branchAgent, sceneId, markerId);
        Action<string>? registerRetry = mode == "replay" ? id => index.RegisterRetryBranch(origin.Scope, origin.Owner, id) : null;
        void Link(string input)
        {
            index.LinkRetry(origin, branchAgent == "preset" ? Workspace.PresetId : Workspace.ChatId, input);
            Emit(new() { ["kind"] = "library_changed", ["preset"] = Workspace.PresetId, ["presets_changed"] = branchAgent == "preset" });
        }
        if (branchAgent == "preset")
        {
            var originalName = Workspace.Config.GetString("name", Workspace.PresetId);
            var name = mode == "replay" ? originalName : ConversationTitle.Branch(originalName, operationLocale.Value ?? pluginCommands.Locale);
            var fork = await presetConversation!.Fork(Workspace, command.GetString("block"), mode == "reply",
                presetTraceGate, token, name, registerRetry, Port, replay: mode == "replay");
            (await catalog).Preset(fork.Id, fork.Name);
            Emit(new() { ["kind"] = "library_changed", ["presets_changed"] = true });
            await ShowHome(fork.Id, notify: false);
            OpenPresetEditor(command.GetString("request"), created: true, selected: true);
            if (mode == "replay" && fork.Input is not null && InteractiveRun.Read(sessions["preset"]) is { } retry)
                await RunMessage("preset", "", false, new(), token, resume: retry);
            return;
        }
        var roles = sessions.Keys.Where(role => role != "preset");
        var sceneRole = "user";
        (string Id, string Input, JsonArray Attachments, JsonObject? OpenUiAction) branch;
        lock (Workspace.RoomGate)
        {
            JsonArray? sceneBlocks = null;
            if (sceneId.Length > 0)
            {
                var room = ensemble ?? throw new InvalidOperationException("Choose an ensemble room.");
                sceneBlocks = room.TraceBlocks(sceneId, "");
                if (mode == "replay") sceneRole = sceneBlocks.FirstOrDefault(b => b.GetString("id") == markerId).GetString("role");
            }
            var currentName = ConversationTitle.Name(Workspace.RoomInfo);
            var name = mode == "replay" || currentName.Length == 0 ? currentName :
                ConversationTitle.Branch(currentName, operationLocale.Value ?? pluginCommands.Locale, Workspace.Mode == "ensemble");
            branch = ConversationVersions.Fork(Workspace, markerId, roles,
                afterReply: mode == "reply", seedDraft: mode == "edit", agent: branchAgent, sceneBlocks: sceneBlocks, scene: sceneId, ct: token,
                name: name, retry: mode == "replay", registerRetry: registerRetry);
        }
        await SelectConversation(Workspace.PresetId, branch.Id, token);
        if (mode != "replay") await Index(Workspace);
        if (sceneId.Length > 0)
        {
            OpenBranchScene(branch.Id, sceneId);
            if (mode == "replay")
                await SubmitEnsembleMessage(new() { ["chat"] = branch.Id, ["conversation"] = sceneId,
                    ["role"] = sceneRole,
                    ["text"] = branch.Input, ["attachments"] = branch.Attachments.DeepClone(),
                    ["open_ui_action"] = branch.OpenUiAction?.DeepClone() }, token, Link);
        }
        else if (mode == "replay")
            await RunMessage(branchAgent, branch.Input, false, branch.Attachments, token, openUiAction: branch.OpenUiAction, onReplayInput: Link);
    }
}
