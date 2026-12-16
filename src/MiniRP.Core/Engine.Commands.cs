using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private async Task Execute(EngineCommand command, CancellationToken token)
    {
        AuthorizePluginCommand(command);
        var input = command.Input;
        if (await ExecuteExtensionCommand(input, token)) return;
        if (TryRunHostCommand(command.Name, input) || await TryNavigateWorkspace(command.Name, input, token)) return;
        await PrepareMessageConversation(command, token);
        await ExecuteConversationCommand(command, token);
    }

    private void AuthorizePluginCommand(EngineCommand command)
    {
        var input = command.Input;
        if (!input.ContainsKey("_plugin")) return;
        plugins.RequireMutation(input);
        if (input.GetString("action") is not ("createChat" or "createRoom" or "createPreset")) RequirePreset(input);
        RequireChat(input);
        if (input.ContainsKey("_library_expected")) VerifySessionLibraryMutation(input);
        if (input["_character_origin"] is JsonObject actor)
            RequirePluginMembership(actor, input.GetString("chat"), input.GetString("conversation"), input);
    }

    private async Task PrepareMessageConversation(EngineCommand command, CancellationToken token)
    {
        if (command.Input.GetBoolean("quick_reply") &&
            (command.Name != "message" || command.Agent != "chat" || ensemble is null || Workspace.CopilotEnabled))
            throw new InvalidOperationException("Quick reply requires a live player-controlled room.");
        if (chat is not null || command.Name is not ("message" or "system_message") || command.Agent != "chat") return;
        var target = command.Input.GetString("preset", Workspace.PresetId);
        if (Workspace.PresetSetupPending(target) || Workspace.NeedsUpgrade(target))
            throw new InvalidOperationException("Finish setting up the preset with PresetAgent before starting a chat.");
        await SelectConversation(target, null, token, fromHomeSend: command.Name == "message");
    }

    private async Task ExecuteConversationCommand(EngineCommand command, CancellationToken token)
    {
        var input = command.Input;
        switch (command.Name)
        {
            case "resume_run": await ResumeInteractiveRun(input, token); break;
            case "message": await SendConversationMessage(input, token); break;
            case "system_message": SendSystemMessage(input); break;
            case "branch": await OpenConversationBranch(input, token); break;
            case "memory": ReadConversationMemory(input); break;
            case "generate_title":
                RequireActiveChat(input);
                QueueTitleRequest();
                break;
            case "set_chat_avatar":
                RequireActiveChat(input);
                var room = Workspace;
                var change = await ChatAvatars.Set(room, ensemble, input, token);
                await Index(room);
                Emit(change);
                if (change.GetString("conversation").Length > 0) EnsembleChatsChanged();
                break;
            case "rename":
                RequireActiveChat(input);
                roomAgentMail?.CancelTitle();
                await UpdateRoomTitle(Workspace, input.GetString("name"), "manual", replaceManual: true, token);
                break;
            case "save_prompt": await UpdateAgentPrompt(input); break;
            case "save_search_mode": await UpdateSearchMode(input); break;
            case "reset_world":
                RequireActiveChat(input);
                Workspace.Commit(Workspace.InitialWorld());
                break;
            case "set_world_date" when input.GetString("_plugin").Length > 0: SetPluginWorldDate(input); break;
            default: throw new ArgumentException("Unknown operation: " + command.Name);
        }
    }

    private async Task UpdateAgentPrompt(JsonObject input)
    {
        RequireChat(input);
        EnsurePresetSelected();
        var agent = input.GetString("agent", "chat");
        var text = input.GetString("text");
        if (agent is not ("chat" or "env" or "preset" or "search" or "fetch" or "title") || text.Length > 16000)
            throw new ArgumentException("A supported agent and up to 16,000 characters are required.");
        var config = (JsonObject)Workspace.Config.DeepClone();
        var key = agent + "_agent";
        var settings = config.GetObject(key);
        if (settings.Parent is null) config[key] = settings;
        settings["system_prompt"] = text;
        Workspace.CommitConfig(config);
        await EmitConfig();
    }

    private async Task UpdateSearchMode(JsonObject input)
    {
        RequireChat(input);
        RequirePreset(input);
        EnsurePresetSelected();
        var updated = (JsonObject)Workspace.Config.DeepClone();
        updated["agentic_search"] = input.GetBoolean("enabled", true);
        Workspace.CommitConfig(updated);
        if (sessions.TryGetValue("chat", out var session))
            session.ConfigureWorldMode(Workspace.AgenticSearch);
        await EmitConfig();
    }

    private void SetPluginWorldDate(JsonObject input)
    {
        RequireActiveChat(input);
        WorldCalendar.RequirePluginMode(Workspace.Config);
        var date = WorldCalendar.RequireDate(input.GetString("date"));
        lock (Workspace.RoomGate)
        {
            if (WorldCalendar.Render(date) == Workspace.WorldDate) return;
            var state = (JsonObject)Workspace.State.DeepClone();
            WorldCalendar.Set(Workspace.Config, state, date, WorldCalendar.Today);
            Workspace.Commit(state);
        }
        EmitWorldChanged(input.GetString("request"));
    }

    private bool TryRunHostCommand(string operation, JsonObject command)
    {
        switch (operation)
        {
            case "_curl_available":
                curlAvailable = true;
                return true;
            case "_ffmpeg_available":
                mediaAvailable = true;
                return true;
            case "_transcript_checkpoint":
                TranscriptCheckpoint();
                return true;
            case "list_chats":
                var listedPreset = command.GetString("preset");
                Emit(new()
                {
                    ["kind"] = "chats",
                    ["preset"] = listedPreset,
                    ["setup_pending"] = Workspace.PresetSetupPending(listedPreset),
                    ["items"] = Workspace.Chats(listedPreset)
                });
                return true;
            case "list_presets":
                Emit(new()
                {
                    ["kind"] = "presets",
                    ["items"] = Workspace.Presets()
                });
                return true;
            case "show_copilot":
                RequireActiveChat(command);
                RequirePreset(command);
                (Volatile.Read(ref copilot) ?? throw new InvalidOperationException("Copilot is unavailable.")).ShowCamera(command.GetString("request"));
                return true;
            case "select_ensemble_chat":
                SelectEnsembleChat(command);
                return true;
            case "set_ensemble_presence":
                SetEnsemblePresence(command);
                return true;
            case "open_ensemble_dm":
                OpenDirectEnsembleChat(command);
                return true;
            case "ensemble_member_trace":
                ReadEnsembleMemberTrace(command);
                return true;
            case "rename_ensemble_chat":
                RequireActiveChat(command);
                var hub = ensemble ?? throw new InvalidOperationException("Choose an ensemble room.");
                lock (hub.SyncRoot)
                {
                    var conversation = command.GetString("conversation");
                    if (hub.PrivateParticipant(conversation).Length > 0)
                        throw new ArgumentException("A direct chat uses the character's name.");
                    hub.Chat(conversation)["name"] = PresetDesign.Name(command.GetString("name"));
                    Workspace.Save();
                    EnsembleChatsChanged();
                }
                return true;
            default:
                return false;
        }
    }

    private async Task<bool> TryNavigateWorkspace(string operation, JsonObject command, CancellationToken token)
    {
        switch (operation)
        {
            case "_preset_inbox":
                await RunPresetNotifications(command.GetString("preset"), token);
                return true;
            case "select_chat":
                var selectedPreset = command.GetString("preset");
                if (await RedirectToPresetSetup(selectedPreset, command)) return true;
                await SelectConversation(selectedPreset, command.GetString("id"), token);
                if (!command.GetBoolean("restore")) await GreetChat(token);
                return true;
            case "start_chat":
                var startingPreset = command.GetString("preset", Workspace.PresetId);
                if (!await RedirectToPresetSetup(startingPreset, command)) await StartChat(startingPreset, token);
                return true;
            case "greet_chat":
                if (Workspace.ChatId.Length > 0 && command.GetString("chat") == Workspace.ChatId &&
                    command.GetString("conversation") == activeEnsembleChat)
                    await GreetChat(token);
                return true;
            case "create_preset":
                await CreatePresetFromCommand(command);
                return true;
            case "open_preset":
                RequireChat(command);
                RequirePreset(command);
                OpenPresetEditor(command.GetString("request"));
                QueuePresetNotifications(Workspace.PresetId);
                return true;
            case "_preset_interview":
                await RunPresetInterview(command, token);
                return true;
            case "resume_preset_interview":
                RequirePreset(command);
                QueuePresetInterview(command);
                return true;
            default:
                return false;
        }
    }

    private async Task CreatePresetFromCommand(JsonObject command)
    {
        var name = command.GetString("name", "Preset");
        var open = command.GetBoolean("open");
        var preset = Workspace.CreatePreset(name, interview: command.GetBoolean("interview", true));
        (await catalog).Preset(preset, name);
        plugins.Publish("preset.created", new() { ["preset"] = preset, ["title"] = name },
            new() { ["preset"] = preset }, exclude: "base");
        Emit(new() { ["kind"] = "library_changed" });
        if (open)
        {
            await ShowHome(preset, notify: false);
            OpenPresetEditor(command.GetString("request"), created: true);
            QueuePresetInterview(command);
        }
        else Emit(new() { ["kind"] = "presets", ["items"] = Workspace.Presets() });
    }

    private async Task RunPresetInterview(JsonObject command, CancellationToken token)
    {
        if (command.GetString("preset") != Workspace.PresetId || !Workspace.SetupPending) return;
        EnsurePresetSession();
        // A partial trace may survive a crash before the session commits a model reply.
        if (InteractiveRun.Read(sessions["preset"]) is { } paused)
        {
            if (paused.Plan.GetBoolean("hidden") && paused.Plan.GetBoolean("editor_turn"))
                await RunMessage("preset", "", false, new(), token, resume: paused);
            return;
        }
        if (sessions["preset"].HasAssistantReply ||
            turnRouting.For("preset").Model.Length == 0 || turnRouting.For("preset").Url.Length == 0) return;
        var bootstrap = await plugins.InvokeBaseHook("preset.created",
            new() { ["locale"] = operationLocale.Value ?? AgentLanguage.Default }, PluginEnvironment("preset"), token);
        var setupInput = bootstrap.GetString("text");
        if (HasPresetTrace())
            setupInput += "\n\nA previous setup attempt was interrupted. Inspect the existing preset, then resume from its current configuration. Avoid repeating completed changes.";
        await RunMessage("preset", setupInput, false, new(), token,
            inputRole: "system", editorTurn: true, hiddenInput: true);
    }

    private async Task ResumeInteractiveRun(JsonObject command, CancellationToken token)
    {
        var resumeRole = command.GetString("agent");
        RequireAgent(command, resumeRole);
        if (!sessions.TryGetValue(resumeRole, out var resumeSession) || InteractiveRun.Read(resumeSession) is not { } resume)
            throw new InvalidOperationException("There is no interrupted run to resume.");
        await RunMessage(resumeRole, "", false, new(), token, request: command.GetString("request"), resume: resume);
    }

    private async Task SendConversationMessage(JsonObject command, CancellationToken token)
    {
        var messageAgent = command.GetString("agent", "chat");
        RequireAgent(command, messageAgent);
        if (messageAgent == "chat")
            await GreetChat(token);
        if (messageAgent == "chat" && Workspace.CopilotEnabled && !IsCharacterDebugChat(command) && Volatile.Read(ref copilot) is { } player)
        {
            if (command.GetString("role", "user") != "user" || command["open_ui_action"] is not null)
                throw new ArgumentException("Send private direction to Copilot.");
            command["chat"] = Workspace.ChatId;
            if (command.GetArray("attachments").Count > 0) await player.SubmitWithAttachments(command, token);
            else player.Submit(command);
            return;
        }
        if (messageAgent == "chat" && ensemble is not null)
        {
            await SubmitEnsembleMessage(command, token);
            return;
        }
        await RunMessage(messageAgent, command.GetString("text"), command.GetBoolean("stage"),
            command.GetArray("attachments"), token, command.GetString("role", "user"), command.GetString("request"),
            command["open_ui_action"] as JsonObject, command.GetBoolean("editor_turn"),
            upgrade: messageAgent == "preset" && command.GetBoolean("preset_upgrade") && Workspace.UpgradeRequired);
    }

    private void SendSystemMessage(JsonObject command)
    {
        var systemAgent = command.GetString("agent", "chat");
        var systemText = command.GetString("text").Trim();
        if (systemAgent is not ("chat" or "env" or "preset") || systemText.Length == 0)
            throw new ArgumentException("A system message requires a conversation agent and text.");
        RequireAgent(command, systemAgent);
        if (systemAgent == "chat" && Workspace.CopilotEnabled && !command.GetBoolean("_hidden_notice") && !IsCharacterDebugChat(command))
            throw new InvalidOperationException("Send private direction to Copilot.");
        if (systemAgent == "chat" && (ensemble is not null || command.GetBoolean("_hidden_notice")))
        {
            NotifyChat(command);
        }
        else if (systemAgent is "chat" or "env")
        {
            var block = JsonValues.NewId();
            if (!command.GetBoolean("_hidden_notice"))
                RecordInput(systemAgent, systemText, "system", new(), false, blockId: block);
            QueueRoomAgent(systemAgent, "room-" + block, new() { ["role"] = "system", ["content"] = systemText });
        }
        else
        {
            sessions[systemAgent].Insert(systemText, "system");
            RecordInput(systemAgent, systemText, "system", new(), false);
            SavePresetTrace();
        }
        if (command.GetString("request") is { Length: > 0 } systemRequest)
            Emit(new() { ["kind"] = "message_accepted", ["request"] = systemRequest, ["chat"] = Workspace.ChatId });
    }

    private void ReadConversationMemory(JsonObject command)
    {
        var memoryAgent = command.GetString("agent", "chat");
        RequireAgent(command, memoryAgent);
        var tool = command.GetString("tool", "db_list");
        var arguments = command.GetObject("arguments");
        JsonObject memory;
        if (ensemble is { } group && memoryAgent is "chat" or "search")
        {
            var member = group.Agent(command.GetString("participant")).GetString("id");
            if (LoadedCharacterSession(member, memoryAgent) is { } memberSession)
                memory = memberSession.Db.InspectNote(tool, arguments);
            else
            {
                using var database = new MemoryDb(group.Database(member, memoryAgent));
                memory = database.InspectNote(tool, arguments);
            }
        }
        else memory = sessions[memoryAgent].Db.InspectNote(tool, arguments);
        Emit(new()
        {
            ["kind"] = "memory",
            ["request"] = command.GetString("request"),
            ["result"] = memory
        });
    }
}
