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

    private async Task<bool> RedirectToPresetSetup(string preset, JsonObject command)
    {
        if (!Workspace.PresetSetupPending(preset) && !Workspace.NeedsUpgrade(preset)) return false;
        await OpenPresetHome(preset, command);
        return true;
    }

    private async Task RunMessage(string role, string input, bool advanceRequested, JsonArray attachments, CancellationToken token,
        string inputRole = "user", string request = "", JsonObject? openUiAction = null, bool editorTurn = false,
        bool hiddenInput = false, bool allowSilence = false, RoomAgentMail? backgroundMail = null,
        InteractiveRun? resume = null, bool upgrade = false, Action<string>? onReplayInput = null)
    {
        var gate = (backgroundMail ?? Volatile.Read(ref roomAgentMail))?.Turn(role);
        if (gate is not null) await gate.WaitAsync(token);
        try
        {
            ReconcilePausedInput(role);
            if (backgroundMail is not null)
            {
                var session = sessions[role];
                if (InteractiveRun.IsPending(session)) return;
                session.ReadAgentHooks();
                if (!session.PendingSteers().Any()) return;
            }
            else if (resume is null && !hiddenInput && InteractiveRun.Read(sessions[role]) is { } paused)
            {
                if (paused.ReadFinal() is null)
                {
                    if (role == "preset" && paused.Plan.GetBoolean("retry_branch"))
                        await PublishPendingPresetRetry(paused, token);
                    var prepared = PrepareModelInput(role, input, inputRole, attachments, openUiAction, null);
                    var files = await PrepareAttachments(attachments, PluginEnvironment(role), token);
                    token.ThrowIfCancellationRequested();
                    var id = JsonValues.NewId();
                    RecordInput(role, input, inputRole, files, inputRole == "user", openUiAction,
                        consumeDraft: inputRole == "user" && !upgrade, blockId: id, paused: true, onReplayInput: onReplayInput,
                        beforePublish: (block, message) =>
                        {
                            if (upgrade || paused.Plan.GetBoolean("hidden")) paused.Plan["user_continued"] = true;
                            if (upgrade) paused.Plan["preset_upgrade"] = true;
                            paused.Plan["accepted_input"] = new JsonObject
                            {
                                ["block"] = block.DeepClone(), ["message"] = message.DeepClone(),
                                ["consume_draft"] = inputRole == "user" && !upgrade,
                                ["delivery"] = new JsonObject { ["role"] = inputRole, ["content"] = prepared,
                                    ["attachments"] = files.DeepClone(), [InteractiveRun.MessageKey] = paused.Id }
                            };
                            SessionNotifications.StoreAccepted(sessions[role].Db, "room-" + id,
                                paused.Plan.GetObject("accepted_input").GetObject("delivery"), paused.Plan.ToJsonString());
                        });
                    ReconcilePausedInput(role);
                    paused.Plan.Remove("accepted_input");
                    await ContinueInteractiveTurn(role, paused, token, request);
                    return;
                }
                // Finish publishing the previous reply before accepting another message.
                await ContinueInteractiveTurn(role, paused, token, "");
            }
            if (resume != null) await ContinueInteractiveTurn(role, resume, token, request);
            else await RunMessageCore(role, input, advanceRequested, attachments, token, inputRole, request, openUiAction,
                editorTurn, hiddenInput, allowSilence, backgroundMail, null, upgrade, onReplayInput);
        }
        finally
        {
            gate?.Release();
            if (role == "env" && backgroundMail is null && !token.IsCancellationRequested)
                Volatile.Read(ref roomActivity)?.CheckIdle();
        }
    }

    // The plan is saved after the pre-input snapshot and before either the
    // transcript or Inbox is published. Replaying this intent repairs a crash
    // at any of those boundaries without recording or delivering twice.
    private void ReconcilePausedInput(string role)
    {
        if (!sessions.TryGetValue(role, out var session) || InteractiveRun.Read(session) is not { } run ||
            run.Plan["accepted_input"] is not JsonObject accepted) return;
        var block = accepted.GetObject("block");
        var message = accepted.GetObject("message");
        var id = block.GetString("id");
        if (id.Length == 0 || accepted["delivery"] is not JsonObject delivery)
            throw new InvalidDataException("Invalid accepted input in the interrupted turn.");
        AgentSession.StoreSteer(session.Db, "room-" + id, delivery);
        lock (Workspace.RoomGate)
        {
            if (role == "preset")
            {
                lock (presetTraceGate)
                {
                    var conversation = presetConversation ?? throw new InvalidOperationException("The preset conversation is unavailable.");
                    if (!conversation.Blocks.Any(item => item.GetString("id") == id))
                    {
                        conversation.Blocks.AddNode(block.DeepClone());
                        conversation.Save();
                    }
                    if (accepted.GetBoolean("consume_draft")) conversation.ConsumeDraft();
                }
            }
            else
            {
                var blocks = Workspace.Chat.GetArray("blocks");
                if (!blocks.Any(item => item.GetString("id") == id))
                {
                    Workspace.Chat["blocks"] ??= new JsonArray();
                    Workspace.Chat["messages"] ??= new JsonArray();
                    Workspace.Chat.GetArray("blocks").AddNode(block.DeepClone());
                    Workspace.Chat.GetArray("messages").AddNode(message.DeepClone());
                }
                if (accepted.GetBoolean("consume_draft") && Workspace.Chat["draft"].GetString("agent", "chat") == role)
                    Workspace.Chat.Remove("draft");
                Workspace.Save();
            }
        }
        run.Plan.Remove("accepted_input");
        run.Begin();
    }

    private async Task ContinueInteractiveTurn(string role, InteractiveRun run, CancellationToken token, string request)
    {
        var plan = run.Plan;
        await PrepareRetryAttachments(role, run, token);
        var link = role == "preset" && plan.GetBoolean("retry_branch") ? await PresetRetryLink() : null;
        await RunMessageCore(role, plan.GetString("text"), plan.GetBoolean("advance"), plan.GetArray("attachments"),
            token, plan.GetString("role"), request, plan["open_ui_action"] as JsonObject, plan.GetBoolean("editor_turn"),
            plan.GetBoolean("hidden"), false, null, run, onReplayInput: link);
    }

    private async Task PublishPendingPresetRetry(InteractiveRun run, CancellationToken token)
    {
        await PrepareRetryAttachments("preset", run, token);
        var link = await PresetRetryLink();
        var plan = run.Plan;
        var transcript = new TurnTranscript(presetConversation!.Blocks, presetTraceGate);
        RecordTurnInput("preset", plan.GetString("text"), plan.GetString("model_input"), plan.GetString("role"),
            plan.GetArray("attachments"), plan["open_ui_action"] as JsonObject, sessions["preset"], run,
            resuming: true, hiddenInput: false, transcript, link);
    }

    private async Task PrepareRetryAttachments(string role, InteractiveRun run, CancellationToken token)
    {
        var plan = run.Plan;
        if (!plan.GetBoolean("prepare_retry_attachments")) return;
        try
        {
            var prepared = await PrepareAttachments(plan.GetArray("attachments"), PluginEnvironment(role), token);
            token.ThrowIfCancellationRequested();
            plan["attachments"] = prepared.DeepClone();
            plan.Remove("prepare_retry_attachments");
            run.Begin();
        }
        catch (Exception error)
        {
            run.RecordFailure(error);
            EmitRunRecovery(role);
            throw;
        }
    }

    private async Task<Action<string>?> PresetRetryLink()
    {
        var parent = Workspace.Config.GetString("parent_preset");
        var original = Workspace.Config.GetString("parent_message");
        if (!WorkspaceIds.IsValid(parent) || original.Length == 0) return null;
        var index = await catalog;
        var preset = Workspace.PresetId;
        return input =>
        {
            index.LinkRetry(new("", parent, "preset", "", original), preset, input);
            Emit(new() { ["kind"] = "library_changed", ["preset"] = preset, ["presets_changed"] = true });
        };
    }

    private async Task RunMessageCore(string role, string input, bool advanceRequested, JsonArray attachments, CancellationToken token,
        string inputRole, string request, JsonObject? openUiAction, bool editorTurn, bool hiddenInput,
        bool allowSilence, RoomAgentMail? backgroundMail, InteractiveRun? resume, bool upgrade = false, Action<string>? onReplayInput = null)
    {
        var modelInput = PrepareModelInput(role, input, inputRole, attachments, openUiAction, resume);
        if (resume is null) attachments = await PrepareAttachments(attachments, PluginEnvironment(role), token);
        var session = sessions[role];
        var interaction = resume;
        if (interaction is null && (!hiddenInput || role == "preset") && backgroundMail is null)
        {
            interaction = InteractiveRun.Create(session, input, modelInput, inputRole, attachments, advanceRequested, editorTurn, openUiAction);
            if (upgrade) interaction.Plan["preset_upgrade"] = true;
            if (hiddenInput) interaction.Plan["hidden"] = true;
            if (onReplayInput is not null) interaction.Plan["retry_branch"] = true;
        }
        var operation = interaction is null ? null : commands.Active;
        var turn = CreateTurnInbox(role, interaction);
        session.Inbox = turn;
        BeginInteractiveTurn(turn, editorTurn, backgroundMail);
        var activity = role == "env" ? Volatile.Read(ref roomActivity) : null;
        activity?.Report(Workspace, "", EnsembleConversation.EnvironmentAgent, "", running: true);
        var transcript = role == "preset" ? new TurnTranscript(presetConversation!.Blocks, presetTraceGate)
            : new TurnTranscript(Workspace.Chat.GetArray("blocks"), Workspace.RoomGate);
        var notifyEnvironment = false;
        try
        {
            var delivery = RecordTurnInput(role, input, modelInput, inputRole, attachments, openUiAction, session, interaction, resume is not null,
                hiddenInput, transcript, onReplayInput);
            if (request.Length > 0)
                Emit(new() { ["kind"] = "message_accepted", ["request"] = request, ["chat"] = Workspace.ChatId });
            var worldBefore = Workspace.State;
            var presetNameBefore = Workspace.Config.GetString("name", Workspace.PresetId);
            Task<string> ExecuteAgent() => RunConversationAgent(role, input, modelInput, advanceRequested, attachments, token,
                inputRole, hiddenInput, delivery);
            var answer = await (interaction is null ? ExecuteAgent() : interaction.Execute(ExecuteAgent));
            if (role == "preset" && !allowSilence && string.IsNullOrWhiteSpace(answer))
                throw new IOException("The model finished without a visible reply.");
            if (backgroundMail is not null && roomMailTurn.Value?.PublicChatReply != true) answer = "";
            if (!ReferenceEquals(worldBefore, Workspace.State))
                EmitWorldChanged(request, role);
            RecordAssistantMessage(role, answer, interaction);
            RecordReplyEnd(role, transcript.Start, answer, interaction?.Reply);
            if (interaction is not null) CommitInteractiveTurn(role, interaction, operation);
            var publicConversation = backgroundMail is null ? !hiddenInput && inputRole == "user"
                : roomMailTurn.Value?.PublicChatReply == true;
            notifyEnvironment = role == "chat" && publicConversation &&
                onReplayInput is null && interaction?.Plan.GetBoolean("retry_branch") != true && !string.IsNullOrWhiteSpace(answer);
            Emit(new() { ["kind"] = "completed", ["agent"] = role, ["text"] = answer }, session.SessionInfo);
            if (role == "preset")
            {
                // A failed compatibility check must leave the editor ready for a repair
                // message, not a saved final that fails verification forever on resume.
                if (interaction?.Plan.GetBoolean("preset_upgrade") == true && Workspace.UpgradeRequired)
                {
                    try { await Workspace.VerifyUpgrade(plugins, token); }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        Emit(new() { ["kind"] = "error", ["message"] = error.Message,
                            ["message_key"] = "preset_upgrade_detail" });
                    }
                }
                await PublishPresetTurn(presetNameBefore);
            }
        }
        catch (Exception error) when (interaction != null && error is not OperationCanceledException)
        {
            interaction.RecordFailure(error);
            throw;
        }
        catch (Exception error) when (backgroundMail is not null)
        {
            FinishPendingTrace(token.IsCancellationRequested ? "Cancelled." : error.Message, role);
            throw;
        }
        finally
        {
            activity?.Report(Workspace, "", EnsembleConversation.EnvironmentAgent, "", running: false);
            EndInteractiveTurn(turn, session, backgroundMail);
            if (interaction is not null) EmitRunRecovery(role);
        }
        if (backgroundMail is not null)
        {
            Workspace.Save();
            await Index(Workspace);
        }
        if (notifyEnvironment && !token.IsCancellationRequested)
        {
            try { NotifyEnvironmentOfConversationStart(); }
            catch (Exception error) when (error is IOException or InvalidOperationException or System.Text.Json.JsonException)
            {
                Emit(new() { ["kind"] = "error", ["agent"] = "env", ["model_turn"] = true, ["message"] = error.Message });
            }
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

    private void NotifyEnvironmentOfConversationStart()
    {
        var room = Workspace;
        lock (room.RoomGate)
        {
            if (ensemble is not null || ConversationTitle.Name(room.RoomInfo).Length != 0 ||
                Volatile.Read(ref routing).For("env") is not { Url.Length: > 0, Model.Length: > 0 } ||
                !sessions.TryGetValue("env", out var session)) return;
            var id = SessionNotifications.ConversationStartedId(room.ChatId);
            if (SessionNotifications.Knows(session.Db, id)) return;
            QueueRoomAgent("env", id, new()
            {
                ["role"] = "system", ["_harness_hidden"] = true, ["_notification_type"] = "conversation_started",
                ["content"] = "The first conversation turn in this room has completed. Review the current conversation context. No player response is expected for this notification."
            });
        }
    }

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
        await EmitConfig();
    }

    private string? RecordTurnInput(string role, string input, string modelInput, string inputRole, JsonArray attachments,
        JsonObject? openUiAction, AgentSession session, InteractiveRun? interaction, bool resuming, bool hiddenInput,
        TurnTranscript transcript, Action<string>? onReplayInput)
    {
        string? delivery = interaction?.Delivery;
        if (!resuming) interaction?.Begin();
        if (!hiddenInput)
        {
            var block = interaction?.Id ?? JsonValues.NewId();
            if (transcript.FindAcceptedInput(block))
            {
                onReplayInput?.Invoke(block);
            }
            else
            {
                RecordInput(role, input, inputRole, attachments, inputRole == "user", openUiAction,
                    consumeDraft: inputRole == "user" && interaction?.Plan.GetBoolean("preset_upgrade") != true, blockId: block, onReplayInput: onReplayInput);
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

    private void BeginInteractiveTurn(TurnInbox turn, bool editorTurn, RoomAgentMail? backgroundMail)
    {
        if (backgroundMail is null) Volatile.Write(ref inbox, turn);
        else backgroundMail.SetInbox(turn.Agent, turn);
        Emit(new() { ["kind"] = "generating", ["agent"] = turn.Agent, ["value"] = true, ["editor_turn"] = editorTurn });
    }

    private void EndInteractiveTurn(TurnInbox turn, AgentSession session, RoomAgentMail? backgroundMail)
    {
        try
        {
            session.CompleteInbox();
        }
        finally
        {
            if (backgroundMail is null) Volatile.Write(ref inbox, null);
            else backgroundMail.SetInbox(turn.Agent, null);
            Emit(new() { ["kind"] = "generating", ["agent"] = turn.Agent, ["value"] = false });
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
