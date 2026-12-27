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
        Volatile.Read(ref copilot)?.RefreshQuestion();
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
        if (Workspace.Pacing.HasUnfinishedQuestion)
            throw new InvalidOperationException("Answer the room question before taking another action.");
    }

    private void EmitEnvironmentQuestion()
    {
        if (ensemble is null) return;
        var question = Workspace.Pacing.PlayerQuestionBody("env");
        var speaker = Workspace.Pacing.CurrentQuestion is { Source: "env", Speaker.Length: > 0 } record
            ? record.Speaker : Workspace.EnvironmentChatIdentity;
        Emit(new() { ["kind"] = "room_question", ["chat"] = Workspace.ChatId, ["preset"] = Workspace.PresetId,
            ["question"] = RoomPacing.PresentQuestion(question), ["speaker"] = speaker });
    }
}
