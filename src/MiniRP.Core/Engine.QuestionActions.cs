using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private async Task<SkillTask<QuestionController>> AskQuestionAsAgent(string source, AgentSession session,
        AskQuestionInput input, CancellationToken token, string? conversation = null)
    {
        token.ThrowIfCancellationRequested();
        var world = session.Pacing?.Workspace ?? throw new InvalidOperationException("The active room has changed.");
        if (source == "copilot") Volatile.Read(ref copilot)?.PrepareQuestionAsk();
        var handle = await world.Pacing.Execute(RoomPacing.Effect.Question, () =>
        {
            if (!ReferenceEquals(world, Workspace))
                throw new InvalidOperationException("The active room has changed.");
            var player = source == "copilot" ? Volatile.Read(ref copilot) : null;
            if (source == "copilot")
            {
                if (player is null || !ReferenceEquals(player.Session, session))
                    throw new InvalidOperationException("The active Copilot session has changed.");
                player.PrepareQuestionAsk();
            }
            var speaker = source == "env" ? world.RequireEnvironmentChatIdentity() : "";
            var controller = QuestionRuntime.Ask(world, session, input, source, conversation ?? activeEnsembleChat, speaker);
            return Task.FromResult(controller);
        }, token, session.CanRunDuringCopilotResponse, session.RunsWhileRoomPaused,
            session.PacingRole, session.PacingSessionId);
        return QuestionRuntime.Wire(handle);
    }

    private void OnQuestionChanged(Workspace world, QuestionChange change)
    {
        if (!ReferenceEquals(world, Workspace)) return;
        var previous = change.Previous;
        var current = change.Current;
        var player = Volatile.Read(ref copilot);
        var shownBefore = previous is { AwaitingAnswer: true } ? previous.Source : "";
        var shownNow = current.AwaitingAnswer ? current.Source : "";
        if (shownBefore == "env" || shownNow == "env") EmitEnvironmentQuestion();
        if (shownBefore == "copilot" || shownNow == "copilot") player?.RefreshQuestion();
        if (previous?.Active == true && !current.Active)
        {
            player?.Wake();
            Volatile.Read(ref roomAgentMail)?.WakeAll();
            Volatile.Read(ref roomActivity)?.WakeAll(checkIdle: false);
        }
    }

    private bool IsQuestionAnswerInput(JsonObject command) =>
        command.GetString("question").Length > 0;

    private void DispatchRoomAnswer(JsonObject command)
    {
        var world = Workspace;
        var questionId = WorkspaceIds.Require(command.GetString("question"));
        var optionId = ReadAnswerString(command, "optionId");
        var text = ReadAnswerString(command, "text");
        var legacyCommand = command.GetString("op") == "copilot_input";
        WorkspaceIds.Require(command.GetString("chat"));
        if (!legacyCommand) WorkspaceIds.Require(command.GetString("preset"));
        int? optionIndex = null;
        if (command.TryGetPropertyValue("option", out var option))
        {
            // Saved clients used a numeric index before options had stable IDs.
            if (option is not JsonValue value || !value.TryGetValue<int>(out var index) || optionId is not null)
                throw new ArgumentException("Choose one option from this question.");
            optionIndex = index;
        }
        if (optionId is { Length: 0 } || (optionId is not null || optionIndex.HasValue) && !string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("Provide either an option or a custom answer.");
        if (command.TryGetPropertyValue("attachments", out var attachments) && attachments is not JsonArray)
            throw new ArgumentException("Provide attachments as an array.");
        var record = VerifyRoomAnswer(world, command, questionId, legacyCommand, optionIndex.HasValue);
        var files = command.GetArray("attachments");
        if (optionId is not null && !record.Options.Any(option => option.GetString("id") == optionId) ||
            optionIndex is int indexValue && (indexValue < 0 || indexValue >= record.Options.Count))
            throw new ArgumentException("Choose an option from this question.");
        if (optionId is null && optionIndex is null && (text?.Trim().Length > 16000 ||
            string.IsNullOrWhiteSpace(text) && files.Count == 0))
            throw new ArgumentException("Enter an answer of up to 16,000 characters or attach a file.");
        if (files.Count == 0)
            ApplyRoomAnswer(world, command, questionId, optionId, optionIndex, text, null);
        else
            _ = AnswerRoomQuestionWithAttachments(world, record, command, optionId, optionIndex, text, files);
    }

    private static string? ReadAnswerString(JsonObject command, string name)
    {
        if (!command.TryGetPropertyValue(name, out var node)) return null;
        if (node is JsonValue value && value.TryGetValue<string>(out var text)) return text;
        throw new ArgumentException($"Provide {name} as text.");
    }

    private async Task AnswerRoomQuestionWithAttachments(Workspace world, RoomQuestionRecord record,
        JsonObject command, string? optionId, int? optionIndex, string? text, JsonArray attachments)
    {
        try
        {
            var context = record.Source == "copilot" && Volatile.Read(ref copilot) is { } player
                ? player.QuestionAttachmentContext() : PluginEnvironment(record.Source);
            context["locale"] = pluginCommands.LocaleFor(command);
            var files = await PrepareAttachments(attachments, context, lifetime.Token);
            lifetime.Token.ThrowIfCancellationRequested();
            ApplyRoomAnswer(world, command, record.Id, optionId, optionIndex, text, files);
        }
        catch (Exception error)
        {
            Emit(new() { ["kind"] = "error", ["request"] = command.GetString("request"), ["message"] = error.Message });
        }
    }

    private RoomQuestionRecord VerifyRoomAnswer(Workspace world, JsonObject command, string questionId,
        bool legacyCommand, bool usesOptionIndex)
    {
        lock (world.RoomGate)
        {
            if (!ReferenceEquals(world, Workspace)) throw new InvalidOperationException("The active room has changed.");
            RequireActiveChat(command);
            RequirePreset(command);
            world.Pacing.RequirePlayerInput();
            var record = world.Pacing.FindQuestion(questionId)
                ?? throw new InvalidOperationException("The room question has changed.");
            if (!record.AwaitingAnswer)
                throw new InvalidOperationException(record.Status == "answered"
                    ? "The room question has already been answered."
                    : "The room question is no longer active.");
            if (legacyCommand && (!record.Legacy || record.Source != "copilot") || usesOptionIndex && !record.Legacy)
                throw new ArgumentException("Submit the answer with answer_room_question and use the option ID.");
            return record;
        }
    }

    private void ApplyRoomAnswer(Workspace world, JsonObject command, string questionId, string? optionId,
        int? optionIndex, string? text, JsonArray? files)
    {
        QuestionAnswerOutcome outcome;
        lock (world.RoomGate)
        {
            outcome = world.Pacing.AnswerQuestionRecord(questionId, optionId, optionIndex, text, files,
                () => VerifyRoomAnswer(world, command, questionId, command.GetString("op") == "copilot_input", optionIndex.HasValue));
            Volatile.Read(ref roomActivity)?.MarkSceneProgress();
            if (outcome.Record.Legacy)
            {
                try
                {
                    if (outcome.Record.Source == "env")
                        DeliverLegacyEnvironmentAnswer(outcome, files);
                    else
                        Volatile.Read(ref copilot)?.AcceptLegacyQuestionAnswer(outcome, files, command);
                }
                finally { QuestionRuntime.FinishLegacyAnswer(world, outcome); }
            }
        }
        if (command.GetString("op") != "copilot_input")
            Emit(new()
            {
                ["kind"] = "room_question_answered", ["request"] = command.GetString("request"),
                ["chat"] = world.ChatId, ["preset"] = world.PresetId, ["question"] = outcome.Record.Id
            });
    }

    private void DeliverLegacyEnvironmentAnswer(QuestionAnswerOutcome outcome, JsonArray? files)
    {
        var answer = outcome.Decision switch
        {
            ProvidedDecision provided => provided.Text,
            CustomDecision custom => custom.Text,
            _ => ""
        };
        var input = new JsonObject
        {
            ["role"] = "user", ["_harness_hidden"] = true,
            ["content"] = "The player answered your story question.\n" + JsonValues.Serialize(new JsonObject
            {
                ["question"] = outcome.Previous.Question, ["answer"] = answer
            })
        };
        if (files is { Count: > 0 }) input["attachments"] = files.DeepClone();
        QueueRoomAgent("env", "env-answer-" + outcome.Record.Id, input);
    }
}
