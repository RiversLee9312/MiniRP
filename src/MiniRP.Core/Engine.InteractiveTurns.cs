using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private void QueuePresetInterview(JsonObject command)
    {
        if (Workspace.SetupPending)
            Dispatch(new() { ["op"] = "_preset_interview", ["preset"] = Workspace.PresetId,
                ["agent"] = "preset", ["locale"] = AgentLanguage.Normalize(command.GetString("locale")) ??
                    AgentLanguage.Normalize(PluginEnvironment("preset").GetString("locale")) ?? AgentLanguage.Default });
    }

    private bool RedirectToPresetSetup(string preset, JsonObject command)
    {
        if (!Workspace.PresetSetupPending(preset)) return false;
        OpenPresetHome(preset, command);
        return true;
    }

    private async Task RunMessage(string role, string input, bool advanceRequested, JsonArray attachments, CancellationToken token,
        string inputRole = "user", string request = "", JsonObject? openUiAction = null, bool editorTurn = false,
        bool hiddenInput = false, bool userInitiated = true, bool allowSilence = false, RoomAgentMail? backgroundMail = null,
        InteractiveRun? resume = null)
    {
        var gate = (backgroundMail ?? Volatile.Read(ref roomAgentMail))?.Turn(role);
        if (gate is not null) await gate.WaitAsync(token);
        try
        {
            if (backgroundMail is not null)
            {
                var session = sessions[role];
                if (InteractiveRun.IsPending(session)) return;
                session.ReadAgentHooks();
                if (!AgentSession.HasPendingSteers(session.Db)) return;
            }
            await RunMessageCore(role, input, advanceRequested, attachments, token, inputRole, request, openUiAction,
                editorTurn, hiddenInput, userInitiated, allowSilence, backgroundMail, resume);
        }
        finally
        {
            gate?.Release();
            if (role == "env" && backgroundMail is null && !token.IsCancellationRequested)
                Volatile.Read(ref roomActivity)?.CheckIdle();
        }
    }

    private async Task RunMessageCore(string role, string input, bool advanceRequested, JsonArray attachments, CancellationToken token,
        string inputRole, string request, JsonObject? openUiAction, bool editorTurn, bool hiddenInput, bool userInitiated,
        bool allowSilence, RoomAgentMail? backgroundMail, InteractiveRun? resume)
    {
        var modelInput = PrepareModelInput(role, input, inputRole, attachments, openUiAction, resume);
        if (resume is null) attachments = await PrepareAttachments(attachments, PluginEnvironment(role), token);
        var session = sessions[role];
        if (role == "chat") session.ConfigureWorldMode(Workspace.AgenticSearch);
        var interaction = resume;
        if (interaction is null && !hiddenInput && backgroundMail is null)
            interaction = InteractiveRun.Create(session, input, modelInput, inputRole, attachments, advanceRequested, editorTurn, openUiAction);
        var operation = interaction is null ? null : commands.Active;
        var turn = CreateTurnInbox(role, interaction);
        session.Inbox = turn;
        BeginInteractiveTurn(turn, editorTurn, userInitiated, backgroundMail);
        var activity = role == "env" ? Volatile.Read(ref roomActivity) : null;
        activity?.Report(Workspace, "", EnsembleConversation.EnvironmentAgent, "", running: true);
        var transcript = role == "preset" ? new TurnTranscript(presetConversation!.Blocks, presetTraceGate)
            : new TurnTranscript(Workspace.Chat.GetArray("blocks"), Workspace.RoomGate);
        var completed = false;
        try
        {
            var delivery = RecordTurnInput(role, input, modelInput, inputRole, attachments, openUiAction, session, interaction, resume is not null,
                hiddenInput, transcript);
            if (request.Length > 0)
                Emit(new() { ["kind"] = "message_accepted", ["request"] = request, ["chat"] = Workspace.ChatId });
            var worldBefore = Workspace.State;
            var presetNameBefore = Workspace.Config.GetString("name", Workspace.PresetId);
            Task<string> ExecuteAgent() => RunConversationAgent(role, input, modelInput, advanceRequested, attachments, token,
                inputRole, hiddenInput, delivery);
            var answer = await (interaction is null ? ExecuteAgent() : interaction.Execute(ExecuteAgent));
            if (role == "preset" && !allowSilence && string.IsNullOrWhiteSpace(answer))
                throw new IOException("The model finished without a visible reply.");
            if (backgroundMail is not null && (role != "chat" || !Workspace.CopilotEnabled)) answer = "";
            if (!ReferenceEquals(worldBefore, Workspace.State))
                EmitWorldChanged(request, role);
            RecordAssistantMessage(role, answer, interaction);
            RecordReplyEnd(role, transcript.Start, answer, interaction?.Reply);
            if (interaction is not null) CommitInteractiveTurn(role, interaction, operation);
            Emit(new() { ["kind"] = "completed", ["agent"] = role, ["text"] = answer }, session.SessionInfo);
            if (role == "preset") await PublishPresetTurn(presetNameBefore);
            completed = true;
        }
        catch (Exception error) when (backgroundMail is not null)
        {
            FinishPendingTrace(token.IsCancellationRequested ? "Cancelled." : error.Message, role);
            throw;
        }
        finally
        {
            activity?.Report(Workspace, "", EnsembleConversation.EnvironmentAgent, "", running: false);
            EndInteractiveTurn(turn, session, interrupted: !completed && !token.IsCancellationRequested, backgroundMail: backgroundMail);
            if (interaction is not null) EmitRunRecovery(role);
        }
        if (backgroundMail is not null)
        {
            Workspace.Save();
            await Index(Workspace);
        }
    }

    private TurnInbox CreateTurnInbox(string role, InteractiveRun? interaction)
    {
        return new TurnInbox(Workspace.ChatId, role,
            message => role == "preset" ? null : "room-" + message.GetString(TurnInbox.QueuedBlockId),
            preset: Workspace.PresetId, queued: message => PreviewSteer(role, message), accepted: message =>
            {
                var kind = message.GetString("role", "user");
                RecordInput(role, message.GetString("text"), kind, message.GetArray("attachments"), false,
                    blockId: message.GetString(TurnInbox.QueuedBlockId), interjection: kind == "user");
            }, interactionId: interaction?.Id);
    }

    private Task<string> RunConversationAgent(string role, string input, string modelInput, bool advanceRequested,
        JsonArray attachments, CancellationToken token, string inputRole, bool hiddenInput, string? delivery) => role switch
    {
        "env" => environment!.Run(input, advanceRequested, token, attachments, inputRole, allowSilence: true,
            privateInput: hiddenInput, inputId: delivery),
        "preset" => presets!.Run(input, token, attachments, inputRole, privateInput: hiddenInput),
        _ => chat!.Run(modelInput, token, attachments, inputRole, privateInput: hiddenInput, inputId: delivery)
    };

    private void CommitInteractiveTurn(string role, InteractiveRun interaction, WorkspaceCommandQueue.Operation? operation)
    {
        if (role == "preset") SavePresetTrace();
        else Workspace.Save();
        // The command loop still indexes the change. The committed transcript need not be rewritten.
        operation?.MarkTranscriptSaved();
        interaction.Complete();
        if (role == "preset") QueuePresetNotifications(Workspace.PresetId);
        else Volatile.Read(ref roomAgentMail)?.Wake(role);
    }

    private async Task PublishPresetTurn(string previousName)
    {
        var name = Workspace.Config.GetString("name", Workspace.PresetId);
        if (name != previousName)
        {
            (await catalog).Preset(Workspace.PresetId, name);
            Emit(new() { ["kind"] = "library_changed", ["preset"] = Workspace.PresetId, ["presets_changed"] = true });
        }
        EmitConfig();
    }

    private string? RecordTurnInput(string role, string input, string modelInput, string inputRole, JsonArray attachments,
        JsonObject? openUiAction, AgentSession session, InteractiveRun? interaction, bool resuming, bool hiddenInput,
        TurnTranscript transcript)
    {
        string? delivery = interaction?.Delivery;
        if (!hiddenInput)
        {
            if (!resuming) interaction?.Begin();
            var block = interaction?.Id ?? JsonValues.NewId();
            if (!transcript.FindAcceptedInput(block))
            {
                RecordInput(role, input, inputRole, attachments, inputRole == "user", openUiAction, consumeDraft: inputRole == "user", blockId: block);
            }
            if (role is "chat" or "env" && interaction is null)
            {
                delivery = "room-" + block;
                session.QueueSteer(delivery, new() { ["role"] = inputRole, ["content"] = modelInput, ["attachments"] = attachments.DeepClone() });
            }
        }
        return delivery;
    }

    private async Task<JsonArray> PrepareAttachments(JsonArray files, JsonObject context, CancellationToken ct)
    {
        new MessageAttachments(attachmentRoot).ValidateAssets(files);
        if (files.OfType<JsonObject>().Any(item => item.GetString("type").Length > 0))
            files = await plugins.ProcessAttachments(files, context, ct);
        return files;
    }

    private void SubmitSteer(JsonObject command, string role, TurnInbox? target)
    {
        if (target is null || !ReferenceEquals(target, InteractiveInbox(role)) ||
            !target.TryPost(command.GetString("chat"), role, (JsonObject)command.DeepClone(),
                role == "chat" ? command.GetString("conversation") : ""))
            throw new InvalidOperationException("That conversation is no longer generating.");
        if (command.GetString("request") is { Length: > 0 } request)
            Emit(new() { ["kind"] = "steer_accepted", ["request"] = request });
    }

    private async Task SubmitSteerAttachments(JsonObject command, string role)
    {
        try
        {
            RequireAgent(command, role);
            var target = InteractiveInbox(role) ?? throw new InvalidOperationException("That conversation is no longer generating.");
            command["attachments"] = JsonValues.Clone(await PrepareAttachments(command.GetArray("attachments"), PluginEnvironment(role), lifetime.Token));
            SubmitSteer(command, role, target);
        }
        catch (Exception error)
        {
            Emit(new() { ["kind"] = "error", ["request"] = command.GetString("request"), ["message"] = error.Message });
        }
    }

    private void BeginInteractiveTurn(TurnInbox turn, bool editorTurn = false, bool userInitiated = true, RoomAgentMail? backgroundMail = null)
    {
        if (backgroundMail is null) Volatile.Write(ref inbox, turn);
        else backgroundMail.SetInbox(turn.Agent, turn);
        Emit(new() { ["kind"] = "generating", ["agent"] = turn.Agent, ["value"] = true, ["editor_turn"] = editorTurn,
            ["user_initiated"] = userInitiated });
    }

    private void EndInteractiveTurn(TurnInbox turn, AgentSession? session = null, bool interrupted = false, RoomAgentMail? backgroundMail = null)
    {
        try
        {
            if (session is null) turn.Complete();
            else session.CompleteInbox();
        }
        finally
        {
            if (backgroundMail is null) Volatile.Write(ref inbox, null);
            else backgroundMail.SetInbox(turn.Agent, null);
            Emit(new() { ["kind"] = "generating", ["agent"] = turn.Agent, ["value"] = false, ["interrupted"] = interrupted });
        }
    }


    private string PrepareModelInput(string role, string input, string inputRole, JsonArray attachments,
        JsonObject? openUiAction, InteractiveRun? resume)
    {
        if (role is not ("chat" or "env" or "preset"))
        {
            throw new ArgumentException("Unknown conversation agent.");
        }
        if (inputRole is not ("user" or "system") ||
            (string.IsNullOrWhiteSpace(input) && attachments.Count == 0))
            throw new ArgumentException("A message must contain text or supported attachments.");
        var modelInput = input;
        if (resume is not null) modelInput = resume.Plan.GetString("model_input", input);
        else if (openUiAction is not null)
        {
            var source = openUiAction.GetString("block");
            var data = openUiAction.GetObject("data");
            if (role != "chat" || inputRole != "user" || source.Length == 0 ||
                !Workspace.Chat.GetArray("blocks").Any(block => block.GetString("id") == source &&
                    block.GetString("open_ui").Length > 0))
                throw new ArgumentException("The interactive reply is no longer available.");
            var serialized = JsonValues.Serialize(data);
            if (serialized.Length > 16384) throw new ArgumentException("The interactive reply data is too large.");
            if (data.Count > 0)
                modelInput += "\n\nData from the user's interactive reply (JSON):\n" + serialized;
        }
        return modelInput;
    }

    private void RecordAssistantMessage(string role, string answer, InteractiveRun? interaction)
    {
        if (role != "preset" && !string.IsNullOrWhiteSpace(answer))
        {
            var reply = interaction?.Reply ?? JsonValues.NewId();
            var added = false;
            lock (Workspace.RoomGate)
            {
                var messages = Workspace.Chat.GetArray("messages");
                if (!messages.Any(row => row.GetString("id") == reply))
                {
                    messages.AddNode(new JsonObject { ["id"] = reply, ["role"] = "assistant", ["agent"] = role, ["content"] = answer });
                    added = true;
                }
            }
            if (added && role == "chat") Volatile.Read(ref copilot)?.Observe(Workspace.ChatId, new()
                { ["id"] = reply, ["role"] = "assistant", ["content"] = answer });
        }
    }
}
