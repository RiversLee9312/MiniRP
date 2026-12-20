using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private readonly object roomReadingGate = new();
    private int readingSpeed = RoomPacing.DefaultReadingSpeed;
    private bool ensembleReadingAnimation = true;
    private const string EnvironmentPauseState = "_room/playback_paused";

    private void ChangeRoomReading(JsonObject input)
    {
        Workspace world;
        bool animationChanged;
        lock (roomReadingGate)
        {
            readingSpeed = Math.Clamp(input.GetInt32("characters_per_second", readingSpeed), 4, 80);
            ensembleReadingAnimation = input.GetBoolean("animation_enabled", ensembleReadingAnimation);
            world = Workspace;
            animationChanged = world.Pacing.ConfigureReading(readingSpeed, ensembleReadingAnimation);
        }
        if (!animationChanged) return;
        lock (world.RoomGate)
        {
            if (!ReferenceEquals(world, Workspace)) return;
            EmitEnvironmentQuestion();
        }
        Volatile.Read(ref copilot)?.RefreshReadingAnimation();
    }

    private void NotifyEnvironmentOfPause(Workspace world, bool paused)
    {
        if (!ReferenceEquals(world, Workspace) || world.ChatId.Length == 0) return;
        QueueRoomAgent("env", "room-pause-" + JsonValues.NewId(), new()
        {
            ["role"] = "system", ["_harness_hidden"] = true,
            ["content"] = (paused ? "Room playback paused." : "Room playback resumed.") +
                " This is a playback status update, not an in-story event. You can continue to manage the room."
        });
        sessions["env"].Db.Write(EnvironmentPauseState, paused ? "true" : "false", internalWrite: true);
    }

    private void RequireNoPendingRoomQuestion()
    {
        if (Workspace.Pacing.Question is not null)
            throw new InvalidOperationException("Answer the room question before taking another action.");
    }

    private AgentSkill EnvironmentQuestionSkill() => RoomDecisionsSkill.Bind(new EnvironmentDecisions(this), "env", required: true);

    private sealed class EnvironmentDecisions(Engine engine) : IRoomDecisions
    {
        public Task<DecisionReceipt> AskQuestion(RoomDecision input, CancellationToken token)
        {
            var world = engine.Workspace;
            lock (world.RoomGate)
            {
                token.ThrowIfCancellationRequested();
                _ = world.RequireEnvironmentChatIdentity();
                if (world.Pacing.Question is not null)
                    throw new InvalidOperationException("There is already a question waiting for the player.");
                var question = world.Pacing.CreateQuestion(input, engine.activeEnsembleChat);
                world.Chat["_room_question"] = question;
                world.Save();
                world.Pacing.Changed();
                engine.EmitEnvironmentQuestion();
                return Task.FromResult(new DecisionReceipt(true, question.GetString("id")));
            }
        }
    }

    private void EmitEnvironmentQuestion()
    {
        if (ensemble is null) return;
        Emit(new() { ["kind"] = "room_question", ["chat"] = Workspace.ChatId, ["preset"] = Workspace.PresetId,
            ["question"] = RoomPacing.PresentQuestion(Workspace.Pacing.EnvironmentQuestion), ["speaker"] = Workspace.EnvironmentChatIdentity });
    }

    private async Task AnswerEnvironmentWithAttachments(JsonObject command)
    {
        try
        {
            var world = Workspace;
            RequireActiveChat(command);
            RequirePreset(command);
            var files = await PrepareAttachments(command.GetArray("attachments"), PluginEnvironment("env"), lifetime.Token);
            AnswerEnvironmentQuestion(command, files, world);
        }
        catch (Exception error)
        {
            Emit(new() { ["kind"] = "error", ["request"] = command.GetString("request"), ["message"] = error.Message });
        }
    }

    private void AnswerEnvironmentQuestion(JsonObject command, JsonArray? files = null, Workspace? expected = null)
    {
        var world = Workspace;
        lock (world.RoomGate)
        {
            if (!ReferenceEquals(world, Workspace) || expected is not null && !ReferenceEquals(expected, world))
                throw new InvalidOperationException("The active room has changed.");
            RequireActiveChat(command);
            RequirePreset(command);
            var question = world.Pacing.EnvironmentQuestion;
            var id = command.GetString("question");
            if (id.Length == 0 || id != question.GetString("id"))
                throw new InvalidOperationException("The room question has changed.");
            var answer = RoomPacing.ReadAnswer(command, question);
            if (answer.Length > 16000 || answer.Length == 0 && files is not { Count: > 0 })
                throw new ArgumentException("Enter an answer of up to 16,000 characters or attach a file.");
            var input = new JsonObject { ["role"] = "user", ["_harness_hidden"] = true,
                ["content"] = "The player answered your story question.\n" + JsonValues.Serialize(new JsonObject
                { ["question"] = question.GetString("question"), ["answer"] = answer }) };
            if (files is { Count: > 0 }) input["attachments"] = files.DeepClone();
            QueueRoomAgent("env", "env-answer-" + id, input);
            Volatile.Read(ref roomActivity)?.MarkSceneProgress();
            world.Chat.Remove("_room_question");
            world.Save();
            world.Pacing.Changed();
            EmitEnvironmentQuestion();
            Emit(new() { ["kind"] = "room_question_answered", ["request"] = command.GetString("request"), ["chat"] = Workspace.ChatId });
        }
    }
}
