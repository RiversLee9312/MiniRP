using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private readonly PluginRuntime plugins;
    private JsonObject PluginEnvironment(string agent = "")
    {
        var workspace = Workspace;
        var container = workspace.ChatId;
        var ensembleChat = roomMailTurn.Value is not null ? "" :
            operationEnsembleChat.Length > 0 ? operationEnsembleChat : activeEnsembleChat;
        var chat = ensemble is null ? container : ensembleChat;
        return new()
        {
            ["session"] = agent == "preset" && workspace.PresetId.Length > 0 ? agent + "-" + workspace.PresetId :
                agent.Length == 0 || container.Length == 0 ? null : agent + "-" + container,
            ["agent"] = agent.Length == 0 ? null : agent,
            ["locale"] = operationLocale.Value ?? pluginCommands.Locale,
            ["chat"] = chat.Length == 0 ? null : chat,
            ["room"] = container.Length == 0 ? null : container,
            ["_ensemble"] = ensemble is not null,
            ["_workspace_command"] = workspaceOperation.Value is { } operation && ReferenceEquals(commands.Active, operation)
                ? operation.Id : null,
            ["preset"] = workspace.PresetId.Length == 0 ? null : workspace.PresetId
        };
    }

    private async Task<bool> ExecuteExtensionCommand(JsonObject command, CancellationToken token)
    {
        if (command.GetString("op") == "plugin_locale" && operationWebClient.Value is { } client)
        {
            var locale = webPresentation.SetLocale(client, command.GetString("locale"));
            var requestId = command.GetString("request");
            pluginCommands.EmitPluginList(requestId, locale, client);
            pluginCommands.EmitPluginSettings(requestId, locale, client);
            RefreshCards(locale: locale, client: client);
            return true;
        }
        var notifyCompatibility = command.GetString("op") == "plugins_start" && !Workspace.UpgradeRequired;
        if (pluginCommands.TryHandle(command))
        {
            if (notifyCompatibility && Workspace.UpgradeRequired) await EmitConfig();
            return true;
        }
        var request = command.GetString("request");
        if (TryExecutePluginProjects(command)) return true;
        switch (command.GetString("op"))
        {
            case "plugin_secret_configure":
                await plugins.ConfigureSecret(command, Workspace.PresetId, token);
                events.Enqueue(new() { ["kind"] = "plugin_secret_configured", ["request"] = request });
                return true;
            case "archive_export":
                if (IsTranscriptExport(command))
                {
                    await ExportTranscript(command, token);
                    Emit(new() { ["kind"] = "archive_exported", ["request"] = request });
                    return true;
                }
                if (command.GetString("type") is "room" or "save")
                    await containers.Flush(command.GetString("preset"), command.GetString("room"), token);
                if (command.GetString("type") == "save")
                    await presetContainers.Flush(command.GetString("preset"), "", token);
                Action<int>? progress = command.GetBoolean("progress") ? percent =>
                    Emit(new() { ["kind"] = "archive_progress", ["request"] = request, ["percent"] = percent }) : null;
                await new WorkspaceTransfer(Workspace, plugins, progress, await catalog, Port).Export(command.GetString("type"),
                    command.GetString("preset"), command.GetString("room"), command.GetString("id"), command.GetString("path"), token);
                Emit(new() { ["kind"] = "archive_exported", ["request"] = request });
                return true;
            case "archive_import":
                var (imported, room, changed) = await new WorkspaceTransfer(Workspace, plugins, catalog: await catalog, port: Port)
                    .ImportWithResult(command.GetString("type"), command.GetString("path"), token);
                var index = await catalog;
                var importedPreset = new Workspace(Workspace.Root, seedDefaultPreset: false);
                importedPreset.UsePreset(imported);
                index.Preset(imported, importedPreset.Config.GetString("name", imported));
                foreach (var item in importedPreset.ChatEntries(imported))
                    index.Chat(imported, item.GetString("id"), item.GetString("name"), item.GetString("updated_at"), item["avatar"] as JsonObject,
                        item.GetBoolean("untitled_branch"), item.GetBoolean("ensemble"));
                if (changed)
                {
                    if (room.Length > 0) await SelectConversation(imported, room, token);
                    else await OpenPresetHome(imported, command);
                }
                Emit(new() { ["kind"] = "library_changed", ["preset"] = imported, ["presets_changed"] = true });
                pluginCommands.EmitPluginList();
                Emit(new() { ["kind"] = "archive_imported", ["request"] = request, ["preset"] = imported,
                    ["changed"] = changed });
                return true;
            case "home":
                var preset = command.GetString("preset");
                if (!command.GetBoolean("restore") || Workspace.PresetEntries().Any(item => item.GetString("id") == preset))
                    await OpenPresetHome(preset, command);
                else if (Workspace.SetupPending)
                    await OpenPresetHome(Workspace.PresetId, command);
                return true;
            case "delete_chat":
            case "delete_preset":
                await Remove(command);
                Emit(new() { ["kind"] = "deleted", ["request"] = request, ["id"] = command.GetString("id") });
                return true;
        }
        return false;
    }

    private async Task OpenPresetHome(string preset, JsonObject command)
    {
        await ShowHome(preset, notify: false);
        if (Workspace.SetupPending && !Workspace.UpgradeRequired)
        {
            OpenPresetEditor("", selected: true);
        }
        else EmitHome();
    }

    private void EmitHome()
    {
        transcriptProjection.Reset();
        Emit(new() { ["kind"] = "home", ["preset"] = Workspace.PresetId, ["upgrade_required"] = Workspace.UpgradeRequired, ["config"] = Workspace.Config.DeepClone() });
    }

    private async Task ShowHome(string preset, bool notify = true)
    {
        await CloseRoomAgents();
        containers.Select(null);
        var next = new Workspace(Workspace.Root, seedDefaultPreset: false) { UpgradePlugins = plugins };
        if (preset.Length == 0 && seedDefaultPreset) preset = next.InitialPreset().Id;
        if (preset.Length > 0) next.UsePreset(preset);
        foreach (var session in sessions.Values) session.Dispose();
        sessions.Clear();
        subagents.ClearPresetProjects();
        trace.Clear();
        chat = null;
        environment = null;
        presets = null;
        presetConversation = null;
        Workspace = next;
        if (preset.Length > 0) (await catalog).MarkRetryOpened("", preset);
        ensemble = null;
        activeEnsembleChat = "";
        if (notify) EmitHome();
        QueuePresetNotifications(preset);
    }

    private async Task Remove(JsonObject command)
    {
        var preset = WorkspaceIds.Require(command.GetString("preset"));
        var id = WorkspaceIds.Require(command.GetString("id"));
        var index = await catalog;
        if (command.GetString("op") == "delete_chat")
        {
            if (Workspace.PresetId == preset && Workspace.ChatId == id) await OpenPresetHome(preset, command);
            Workspace.Trash(preset, id);
            index.RemoveChat(preset, id);
        }
        else
        {
            if (preset != id) throw new ArgumentException("The preset has changed.");
            var next = Workspace.PresetEntries().FirstOrDefault(item => item.GetString("id") != preset)?.GetString("id");
            if (next is null && seedDefaultPreset)
            {
                next = Workspace.CreatePreset("Default");
                index.Preset(next, "Default");
            }
            await subagents.StopPreset(preset);
            await presetContainers.ClosePreset(preset, lifetime.Token);
            presetTraces.Remove(preset);
            if (Workspace.PresetId == preset) await OpenPresetHome(next ?? "", command);
            Workspace.Trash(preset, null);
            index.RemovePreset(preset);
            Emit(new() { ["kind"] = "preset_removed", ["id"] = preset, ["fallback"] = next ?? "" });
        }
        Emit(new() { ["kind"] = "library_changed", ["preset"] = preset, ["presets_changed"] = preset == id && command.GetString("op") == "delete_preset" });
        commands.RequestMaintenance();
    }

    private static (string Protocol, string Url, string Model, string Key) PresetConnection(Provider provider) =>
        (provider.Protocol, provider.Url, provider.Model, provider.Key);

    private void SubagentCompleted(string preset)
    {
        // The receiving session has already persisted the notification.
        try { Volatile.Read(ref inbox)?.SteerSystemMessages(preset); }
        finally { QueuePresetNotifications(preset); }
        if (preset != Workspace.PresetId) return;
        Volatile.Read(ref roomAgentMail)?.Wake("chat");
        Volatile.Read(ref roomAgentMail)?.Wake("env");
        Volatile.Read(ref roomActivity)?.WakeAll(checkIdle: false);
        Volatile.Read(ref copilot)?.Wake();
    }

    private void QueuePresetNotifications(string preset) =>
        commands.TryEnqueue(new() { ["op"] = "_preset_inbox", ["preset"] = preset, ["agent"] = "preset" });

    private async Task RunPresetNotifications(string requestedPreset, CancellationToken token)
    {
        var preset = Workspace.PresetId;
        if (preset.Length == 0 || requestedPreset.Length > 0 && requestedPreset != preset) return;
        if (Workspace.UpgradeRequired || agentSessions.ForegroundToken().IsCancellationRequested) return;
        var provider = turnRouting.For("preset");
        if (provider.Model.Length == 0 || provider.Url.Length == 0) return;
        var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(Workspace.Root, preset));
        if (!File.Exists(database)) return;
        using (var db = MemoryDb.ReadOnly(database))
            if (!db.HasEntriesTable() || !AgentSession.HasPendingSteers(db) &&
                !db.Query("SELECT 1 FROM entries WHERE key GLOB ? LIMIT 1",
                    AgentHookJournal.Subscriptions + "*").Any()) return;

        EnsurePresetSession();
        var session = sessions["preset"];
        var recovery = InteractiveRun.Read(session);
        if (recovery is not null && (!recovery.Plan.GetBoolean("hidden") || recovery.Plan.GetBoolean("editor_turn") || recovery.Plan.GetBoolean("user_continued"))) return;
        session.ReadAgentHooks();
        if (!session.PendingSteers().Any()) return;
        Emit(new() { ["kind"] = "busy", ["value"] = true });
        try
        {
            await RunMessage("preset",
                "Process the notifications in your inbox. Continue the user's outstanding request when appropriate.",
                false, new(), token, inputRole: "system", hiddenInput: true, resume: recovery);
        }
        finally
        {
            try { SavePresetTrace(); }
            finally { Emit(new() { ["kind"] = "busy", ["value"] = false }); }
        }
    }


}
