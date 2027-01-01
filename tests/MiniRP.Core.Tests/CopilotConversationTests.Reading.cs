using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

public sealed partial class CopilotConversationTests
{
    [TestMethod]
    public async Task LongDirectCopilotRepliesKeepTheCompletePrivateHistory()
    {
        var root = NewRoot();
        var preset = WorkspaceIds.New();
        AtomicFile.Write(Path.Combine(root, "presets", preset + ".json"),
            """{"name":"Copilot fixture","agentic_search":false,"copilot":{"enabled":true}}""");
        await using var engine = new Engine(root, seedDefaultPreset: false);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "start_chat", ["preset"] = preset });
        var events = new List<JsonObject>();
        var opening = await NextModel(engine, scripts, events.Add);
        var room = events.Single(item => item.GetString("kind") == "loaded").GetObject("chat").GetString("id");
        Reply(engine, opening, "");
        engine.Dispatch(new() { ["op"] = "copilot_input", ["chat"] = room, ["preset"] = preset, ["text"] = "What did you find?" });
        var request = await NextPrivateRequest(engine, scripts, events, "What did you find?");
        StringAssert.Contains(request.GetString("body"), "What did you find?");
        var head = new string('A', 1198);
        var reply = head + "🧪 The lab is ready.";
        Reply(engine, request, reply);
        JsonObject finished;
        do { finished = await Until(engine, "copilot_state", scripts); }
        while (finished.GetBoolean("awaiting_status") || finished.GetString("status_id").Length == 0);
        Assert.AreEqual(head + "…", finished.GetString("status"));
        engine.Dispatch(new() { ["op"] = "copilot_history", ["chat"] = room, ["preset"] = preset });
        var history = (await Until(engine, "copilot_history", scripts)).GetArray("items");
        Assert.AreEqual(reply, history.Single(item => item.GetString("kind") == "copilot_status").GetString("text"));
    }

    [TestMethod]
    public async Task CopilotResponsePausesRoomPeersButLetsCopilotUseItsTools()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var player = new JsonObject { ["awaiting_status"] = true };
        world.Chat["_copilot"] = player;
        var pacing = world.Pacing;
        pacing.Activate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ordinaryModel = pacing.WaitForRoom(timeout.Token);
        var environmentTool = pacing.Execute(RoomPacing.Effect.None, () => Task.FromResult("searched"), timeout.Token);
        Assert.IsFalse(ordinaryModel.IsCompleted);
        Assert.IsFalse(environmentTool.IsCompleted);
        Assert.IsTrue(pacing.WaitForRoom(timeout.Token, copilotResponse: true).IsCompletedSuccessfully);
        Assert.AreEqual("sent", await pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("sent"), timeout.Token,
            copilotResponse: true));
        Assert.IsFalse(environmentTool.IsCompleted);
        lock (world.RoomGate)
        {
            player.Remove("awaiting_status");
            pacing.Changed();
        }
        await ordinaryModel;
        Assert.AreEqual("searched", await environmentTool);
    }

    [TestMethod]
    [DataRow(null, false)]
    [DataRow("compact", false)]
    [DataRow("full", true)]
    [DataRow("temporary", false)]
    [DataRow("detailed", true)]
    public async Task PreviousUpdateControlsRevealAndCancellation(string? legacyStyle, bool waits)
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var state = new JsonObject { ["awaiting_status"] = true, ["status"] = "Prior update",
            ["status_started_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["status_reveal_ms"] = 60_000 };
        if (legacyStyle is not null) state["status_style"] = legacyStyle;
        world.Chat["_copilot"] = state;
        var pacing = world.Pacing;
        pacing.Activate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<string> Update(string text, CancellationToken token) =>
            pacing.Execute(RoomPacing.Effect.Status, () =>
            {
                state["status"] = text;
                return Task.FromResult(text);
            }, token, copilotResponse: true);

        using var cancel = new CancellationTokenSource();
        if (!waits)
        {
            Assert.AreEqual("Next", await Update("Next", timeout.Token));
            return;
        }
        var cancelled = Update("Cancelled", cancel.Token);
        Assert.IsFalse(cancelled.IsCompleted);
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);
        Assert.AreEqual("Prior update", state.GetString("status"));

        var next = Update("Next", timeout.Token);
        Assert.IsFalse(next.IsCompleted);
        lock (world.RoomGate)
        {
            state["status_reveal_ms"] = 0;
            state["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds();
            pacing.Changed();
        }
        Assert.AreEqual("Next", await next);
        Assert.AreEqual("Final", await Update("Final", timeout.Token));
    }

    [TestMethod]
    public async Task FullReadingDelaysAutonomousStoryActionsButLetsCopilotCompleteTheActiveReply()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var response = new JsonObject { ["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds() };
        world.Chat["_copilot"] = response;
        var pacing = world.Pacing;
        pacing.Activate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Task<string> CopilotTool(string name, SkillBehavior behavior = default) => pacing.Execute(behavior.Effect, () => Task.FromResult(name), timeout.Token, copilotResponse: true);
        var autonomousPost = CopilotTool("chatSend", EnsembleChatsSkill.MethodChatSend.Behavior);
        var autonomousMove = CopilotTool("chatJoin", EnsembleChatsSkill.MethodChatJoin.Behavior);
        var questionAction = EnsembleChatsSkill.MethodAskQuestion.Bind<QuestionController>(
            (_, _) => throw new InvalidOperationException());
        var question = CopilotTool("askQuestion", questionAction.Behavior);
        Assert.IsFalse(autonomousPost.IsCompleted);
        Assert.IsFalse(autonomousMove.IsCompleted);
        Assert.IsFalse(question.IsCompleted);
        Assert.AreEqual("view_asset", await CopilotTool("view_asset"));

        lock (world.RoomGate)
        {
            response["awaiting_status"] = true;
            pacing.Changed();
        }
        Assert.AreEqual("chatSend", await autonomousPost);
        Assert.AreEqual("chatJoin", await autonomousMove);
        Assert.AreEqual("resumeRoom", await CopilotTool("resumeRoom", PlayerChatsSkill.MethodResumeRoom.Behavior));
        Assert.IsFalse(question.IsCompleted);

        lock (world.RoomGate)
        {
            response.Remove("awaiting_status");
            response.Remove("status_read_until_ms");
            pacing.Changed();
        }
        Assert.AreEqual("askQuestion", await question);
    }

    [TestMethod]
    public async Task ManualPauseAndCopilotReadingTimeBothHaveToReleaseRoomPeers()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var pacing = world.Pacing;
        pacing.Activate();
        var state = new JsonObject { ["status_read_until_ms"] = DateTimeOffset.UtcNow.AddSeconds(10).ToUnixTimeMilliseconds() };
        world.Chat["_copilot"] = state;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var peer = pacing.WaitForRoom(timeout.Token);
        Assert.IsTrue(pacing.WaitForRoom(timeout.Token, copilotResponse: true).IsCompletedSuccessfully);
        pacing.SetPlayerPaused(true);
        var copilot = pacing.WaitForRoom(timeout.Token, copilotResponse: true);
        Assert.IsFalse(copilot.IsCompleted);
        pacing.SetPlayerPaused(false);
        await copilot;
        Assert.IsFalse(peer.IsCompleted);

        pacing.SetPlayerPaused(true);
        lock (world.RoomGate)
        {
            state["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMilliseconds(200).ToUnixTimeMilliseconds();
            pacing.Changed();
        }
        pacing.SetPlayerPaused(false);
        await peer;
        Assert.IsFalse(pacing.IsPaused);
    }
}
