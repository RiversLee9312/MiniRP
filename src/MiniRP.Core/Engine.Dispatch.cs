using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    public void Dispatch(JsonObject input)
    {
        var command = new EngineCommand(input);
        ValidateDispatch(command);
        if (command.Name == "retry_storage_migration")
        {
            Volatile.Read(ref retryMigration)?.TrySetResult();
            return;
        }
        if (command.RedispatchAfterScopeChange && WebScopeChanged(input))
        {
            var queued = (JsonObject)input.DeepClone();
            queued["_web_dispatch"] = true;
            commands.Enqueue(queued);
            return;
        }

        switch (command.DispatchLane(Volatile.Read(ref inbox) is not null))
        {
            case EngineCommand.Lane.Transport: DispatchTransport(command); break;
            case EngineCommand.Lane.RoomControl: DispatchRoomControl(command); break;
            case EngineCommand.Lane.Generation: DispatchGeneration(command); break;
            case EngineCommand.Lane.Model: DispatchModelCommand(command); break;
            case EngineCommand.Lane.Read: DispatchRead(command); break;
            case EngineCommand.Lane.Workspace: EnqueueWorkspaceCommand(input, command.Name); break;
        }
    }

    private void ValidateDispatch(EngineCommand command)
    {
        var input = command.Input;
        if (IsTranscriptExport(input) && !IsRoomTranscript(input)) RequireIdleTranscript();
        if (command.Name == "home" && input.GetBoolean("restore") &&
            input.GetString("preset") is { Length: > 0 } savedPreset && !WorkspaceIds.IsValid(savedPreset))
            input["preset"] = WorkspaceIds.Preset(savedPreset);
        foreach (var key in new[] { "preset", "chat", "conversation" })
            if (input.GetString(key) is { Length: > 0 } identifier) WorkspaceIds.Require(identifier);
        if (command.Name is "delete_chat" or "delete_preset") WorkspaceIds.Require(input.GetString("id"));
    }

    private void DispatchTransport(EngineCommand command)
    {
        switch (command.Name)
        {
            case "agent_foreground": SetAgentForeground(command.Input); break;
            case "io_reply": Port.Reply(command.Input); break;
            case "interaction_open": plugins.OpenUrl(command.Input.GetString("url"), PluginEnvironment()); break;
        }
    }

    private void DispatchRoomControl(EngineCommand command)
    {
        var input = command.Input;
        switch (command.Name)
        {
            case "copilot_input":
                var receiver = Volatile.Read(ref copilot) ?? throw new InvalidOperationException("Copilot is unavailable.");
                if (input.GetArray("attachments").Count == 0) receiver.Submit(input);
                else _ = SubmitCopilotAttachments(input, receiver);
                break;
            case "copilot_history": ReadCopilotHistory(input); break;
            case "answer_room_question":
                if (input.GetArray("attachments").Count == 0) AnswerEnvironmentQuestion(input);
                else _ = AnswerEnvironmentWithAttachments(input);
                break;
            case "set_room_paused": SetRoomPaused(input); break;
            case "retry_room_network":
                RequirePreset(input);
                RequireActiveChat(input);
                Workspace.Pacing.RetryNetwork();
                break;
            case "retry_copilot_readiness":
                RequirePreset(input);
                RequireActiveChat(input);
                Volatile.Read(ref copilot)?.RetryReadiness();
                break;
            case "room_reading_speed":
                var speed = Math.Clamp(input.GetInt32("characters_per_second", RoomPacing.DefaultReadingSpeed), 4, 80);
                Volatile.Write(ref readingSpeed, speed);
                Workspace.Pacing.ReadingSpeed = speed;
                break;
        }
    }

    private void DispatchGeneration(EngineCommand command)
    {
        switch (command.Name)
        {
            case "cancel": CancelGeneration(command.Input); break;
            case "steer": DispatchSteer(command.Input); break;
            case "system_message":
                var message = (JsonObject)command.Input.DeepClone();
                message["op"] = "message";
                message["role"] = "system";
                Dispatch(message);
                break;
        }
    }

    private void DispatchModelCommand(EngineCommand command)
    {
        switch (command.Name)
        {
            case "configure": UpdateRouting(command.Input); break;
            case "models":
                _ = DiscoverModels(Provider.From(command.Input.GetObject("provider")), command.Request);
                break;
            case "model_effort_levels":
                _ = DiscoverModelEffortLevels(Provider.From(command.Input.GetObject("provider")), command.Request);
                break;
            default: modelHelp.Dispatch(command.Input); break;
        }
    }

    private void DispatchRead(EngineCommand command)
    {
        var input = command.Input;
        // Built-in settings are global and can be read while a model is replying.
        if (command.Name == "plugin_page")
        {
            pluginCommands.EmitPluginPage(input);
            return;
        }

        switch (command.Name)
        {
            case "library_page": _ = Task.Run(() => LibraryPage(input)); break;
            case "search_chats": _ = Task.Run(() => SearchChats(input)); break;
            case "conversation_details": _ = Task.Run(() => ReadConversationDetails(input)); break;
            case "transcript_page": _ = Task.Run(() => TranscriptPage(input)); break;
            case "preset_activity": _ = Task.Run(() => ReadPresetActivity(input)); break;
            case "ensemble_archive": _ = Task.Run(() => ReadEnsembleArchive(input)); break;
            default: _ = Task.Run(() => hostAssets.Read(input)); break;
        }
    }

    private void SetAgentForeground(JsonObject command)
    {
        var visible = command.GetBoolean("visible");
        agentSessions.SetForeground(visible, command.GetBoolean("protected_run"));
        if (visible)
        {
            Volatile.Read(ref roomAgentMail)?.WakeAll();
            Volatile.Read(ref roomActivity)?.WakeAll();
            Volatile.Read(ref copilot)?.Wake();
            QueuePresetNotifications(Workspace.PresetId);
        }
    }

    private void CancelGeneration(JsonObject command)
    {
        if (WebScopeChanged(command)) return;
        var operation = commands.Active;
        var targetAgent = command.GetString("agent");
        var roomPreparation = Volatile.Read(ref preparingRoom);
        if (targetAgent.Length == 0 || Volatile.Read(ref inbox)?.Agent == targetAgent ||
            targetAgent == "chat" && roomPreparation is not null)
            operation?.RequestCancellation();
        if (targetAgent is "" or "chat")
            Volatile.Read(ref roomActivity)?.Cancel();
        Volatile.Read(ref roomAgentMail)?.Cancel(targetAgent);
    }

    private void DispatchSteer(JsonObject command)
    {
        if (WebScopeChanged(command)) throw new InvalidOperationException("That conversation is no longer generating.");
        var role = command.GetString("agent", "chat");
        if (command.GetString("text").Trim().Length == 0 && command.GetArray("attachments").Count == 0 ||
            command.GetString("role", "user") is not ("user" or "system"))
            throw new ArgumentException("A message must contain text or supported attachments.");
        if (role == "chat" && Volatile.Read(ref roomActivity) is not null)
        {
            var message = (JsonObject)command.DeepClone();
            message["op"] = "message";
            message["chat"] = command.GetString("chat", Workspace.ChatId);
            Dispatch(message);
            return;
        }
        if (command.GetArray("attachments").Count > 0)
        {
            _ = SubmitSteerAttachments(command, role);
            return;
        }
        SubmitSteer(command, role, InteractiveInbox(role));
    }

    private void UpdateRouting(JsonObject command)
    {
        var updated = new Routing(Provider.From(command.GetObject("provider")), command.GetObject("agents"), command.GetObject("settings"));
        var previous = Interlocked.Exchange(ref routing, updated);
        Volatile.Read(ref roomAgentMail)?.WakeAll();
        Volatile.Read(ref roomActivity)?.RefreshRouting();
        Volatile.Read(ref copilot)?.Wake();
        if (PresetConnection(previous.For("preset")) != PresetConnection(updated.For("preset")))
            QueuePresetNotifications("");
    }

    private void EnqueueWorkspaceCommand(JsonObject command, string operationName)
    {
        var branchFromScene = operationName == "branch" && command.GetString("mode") != "switch" && ensemble is not null &&
            command.GetString("chat") == Workspace.ChatId && command.GetString("preset") == Workspace.PresetId &&
            command.GetString("conversation").Length > 0;
        if (operationName is "home" or "select_chat" or "start_chat" || branchFromScene)
        {
            try { Volatile.Read(ref preparingRoom)?.Cancel(); } catch (ObjectDisposedException) { }
            var operation = commands.Active;
            // A deliberate sidebar switch must not queue behind a long preset turn.
            // Use normal cancellation so pending edits stay resumable. Restores, a
            // stale tab and a click on the current preset do not interrupt it.
            var switchPreset = operationName == "home" && !command.GetBoolean("restore") &&
                command.GetString("switch_from") is { Length: > 0 } from && from == Workspace.PresetId &&
                command.GetString("preset") is { Length: > 0 } to && to != from &&
                Volatile.Read(ref inbox)?.Agent == "preset" &&
                (File.Exists(PresetLibrary.Location(Workspace.Root, to)) ||
                    File.Exists(Path.ChangeExtension(PresetLibrary.Location(Workspace.Root, to), ".json")));
            if (switchPreset || Workspace.Pacing.IsPaused || Workspace.Pacing.IsNetworkRecovering)
                operation?.RequestCancellation();
        }
        commands.Enqueue((JsonObject)command.DeepClone());
    }
}
