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

[TestClass]
public sealed class RoomPacingFlowTests
{
    [TestMethod]
    public async Task DisablingEnsembleReadingAnimationReleasesReadingWaitsAndKeepsQuestionPauses()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["chat_mode"] = "ensemble";
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var pacing = world.Pacing;
        pacing.Activate();
        pacing.Watch("scene");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Assert.IsTrue(pacing.Reveal("scene", "A long scene message.", "old") > 0);
        var post = pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("posted"), timeout.Token);
        Assert.IsFalse(post.IsCompleted);

        var status = new JsonObject { ["status_style"] = "detailed", ["status"] = "Reading",
            ["status_reveal_ms"] = 60_000, ["status_started_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds() };
        world.Chat["_copilot"] = status;
        var reading = pacing.WaitForRoom(timeout.Token);
        Assert.IsFalse(reading.IsCompleted);
        Assert.IsTrue(pacing.ConfigureReading(24, false));
        Assert.AreEqual("posted", await post);
        await reading;
        Assert.IsFalse(pacing.IsPaused);
        Assert.AreEqual(0, pacing.Reveal("scene", "New message", "new"));
        Assert.AreEqual(0, pacing.AnimateMessage(new() { ["id"] = "old" }).GetInt32("reveal_ms"));
        Assert.AreEqual(0, status.GetInt32("status_reveal_ms"));
        Assert.AreEqual(0, pacing.RevealDuration("New status"));

        var input = new AskQuestionInput("Which route?", "visible", [new("north", "North"), new("south", "South")]);
        var question = QuestionRuntime.BuildRaw(world, input, "env", WorkspaceIds.New(), WorkspaceIds.New(),
            WorkspaceIds.New(), "scene", "Narrator");
        Assert.AreEqual(0, question.GetInt32("reveal_ms"));
        Assert.AreEqual(0, question.GetArray("options")[0].GetInt32("label_reveal_ms"));
        world.Chat[RoomQuestionRecord.Key] = question;
        var answer = pacing.WaitForRoom(timeout.Token);
        Assert.IsFalse(answer.IsCompleted, "A question still needs the player to answer it.");
        world.Chat.Remove(RoomQuestionRecord.Key);
        pacing.Changed();
        await answer;

        Assert.IsTrue(pacing.ConfigureReading(24, true));
        Assert.AreEqual(0, pacing.AnimateMessage(new() { ["id"] = "old" }).GetInt32("reveal_ms"));
        Assert.IsTrue(pacing.RevealDuration("New status") > 0);
        Assert.AreEqual(24, pacing.ReadingSpeed);
    }

    [TestMethod]
    [DataRow("A. 去看灯塔（走北边）\nB. 坐船回去\nC. 原地等候", "A 去灯塔", "B 坐船", "C 等候")]
    [DataRow("1、North\r\n2、East\r\n3、West", "North", "East", "West")]
    [DataRow("Ａ．甲\nＢ．乙\nＣ．丙", "甲", "乙", "丙")]
    public void RoomQuestionsShowChoicesOnlyOnceInNewAndRestoredRooms(string list, string a, string b, string c)
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        const string prompt = "请选择路线：";
        var input = new AskQuestionInput(prompt + "\n\n" + list, "visible", [new("a", a), new("b", b), new("c", c)]);
        foreach (var scene in new[] { "", WorkspaceIds.New() })
        {
            var created = QuestionRuntime.BuildRaw(world, input, "env", WorkspaceIds.New(), WorkspaceIds.New(),
                WorkspaceIds.New(), scene, "Narrator");
            Assert.AreEqual(prompt, created.GetString("question"));
            var old = new JsonObject
            {
                ["id"] = created.GetString("id"), ["question"] = input.Question, ["reveal_ms"] = 5000,
                ["options"] = new JsonArray(new JsonObject { ["label"] = a, ["description"] = "Details" },
                    new JsonObject { ["label"] = b }, new JsonObject { ["label"] = c })
            };
            var visible = RoomPacing.PresentQuestion(old)!;
            Assert.AreEqual(prompt, visible.GetString("question"));
            Assert.AreEqual(created.GetString("id"), visible.GetString("id"));
            Assert.AreEqual(input.Question, old.GetString("question"));
            Assert.IsTrue(visible.GetInt32("reveal_ms") < 5000);
            Assert.AreEqual("Details", visible.GetArray("options")[0].GetString("description"));
            Assert.AreEqual(b, visible.GetArray("options")[1].GetString("label"));
        }
    }

    [TestMethod]
    [DataRow("Clues:\nA. Wind\nB. Rain")]
    [DataRow("Route?\nA. North")]
    [DataRow("Route?\nB. East\nA. North")]
    [DataRow("Route?\nA. North\nB. East\nKeep quiet.")]
    [DataRow("A. North\nB. East")]
    [DataRow("Do you prefer A. North or B. East?")]
    public void RoomQuestionKeepsUnrelatedOrIncompleteLists(string text)
    {
        var question = new JsonObject { ["question"] = text, ["options"] = new JsonArray(
            new JsonObject { ["label"] = "North" }, new JsonObject { ["label"] = "East" }) };
        Assert.AreEqual(text, RoomPacing.PresentQuestion(question)!.GetString("question"));
        question["options"] = new JsonArray(new JsonObject { ["label"] = "A North" }, new JsonObject { ["label"] = "B East" });
        Assert.AreEqual(text, RoomPacing.PresentQuestion(question)!.GetString("question"));
    }

    [TestMethod]
    public async Task PendingRoomQuestionPausesAllAgentsUntilTheAnswer()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        var pacing = world.Pacing;
        pacing.Activate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        world.Chat["_room_question"] = new JsonObject { ["id"] = "question" };
        var model = pacing.WaitForRoom(timeout.Token);
        var readAsset = pacing.Execute(RoomPacing.Effect.None, () => Task.FromResult("asset read"), timeout.Token);
        var send = pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("sent"), timeout.Token);
        var copilotStarted = false;
        var copilot = pacing.WaitForRoom(timeout.Token, copilotResponse: true, onReleased: () => copilotStarted = true);
        Assert.IsTrue(pacing.WaitForRoom(timeout.Token, environment: true).IsCompletedSuccessfully);
        Assert.IsFalse(model.IsCompleted);
        Assert.IsFalse(readAsset.IsCompleted);
        Assert.IsFalse(send.IsCompleted);
        Assert.IsFalse(copilotStarted);
        lock (world.RoomGate)
        {
            world.Chat.Remove("_room_question");
            pacing.Changed();
        }
        await model;
        await copilot;
        Assert.IsTrue(copilotStarted);
        Assert.AreEqual("asset read", await readAsset);
        Assert.AreEqual("sent", await send);
    }

    [TestMethod]
    public async Task EnvironmentCanContinueAndObservesEffectivePauseAfterReadingExpires()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        world.Config["copilot"] = new JsonObject { ["enabled"] = true };
        var pacing = world.Pacing;
        pacing.Activate();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var updates = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        pacing.ObservePause(paused => updates.Writer.TryWrite(paused));
        try
        {
            pacing.SetPlayerPaused(true);
            Assert.IsTrue(await updates.Reader.ReadAsync(deadline.Token));
            var paused = Assert.ThrowsExactly<InterfaceError>(pacing.RequirePlayerInput);
            var failure = new EngineCommand(new() { ["op"] = "message" }).Failure(paused);
            Assert.AreEqual("core_error_room_paused", failure.GetString("message_key"));
            Assert.IsTrue(pacing.WaitForRoom(deadline.Token, environment: true).IsCompletedSuccessfully);
            Assert.AreEqual("continued", await pacing.Execute(RoomPacing.Effect.None, () => Task.FromResult("continued"), deadline.Token, environment: true));
            Assert.AreEqual("announced", await pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("announced"), deadline.Token, environment: true));
            lock (world.RoomGate)
            {
                world.Chat["_copilot"] = new JsonObject { ["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMilliseconds(300).ToUnixTimeMilliseconds() };
                pacing.Changed();
                pacing.SetPlayerPaused(false);
                pacing.RequirePlayerInput();
                Assert.IsFalse(updates.Reader.TryRead(out _));
            }
            Assert.IsFalse(await updates.Reader.ReadAsync(deadline.Token));
        }
        finally { pacing.StopObserving(); }
    }

    [TestMethod]
    public async Task WatchedTextQueuesOnlyChatPostsAndReleasesThemAfterRevealOrSceneChange()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        var pacing = world.Pacing;
        pacing.Activate();
        const string watched = "atrium";
        pacing.Watch(watched);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        pacing.ReadingSpeed = 4;
        Assert.AreEqual(4000, pacing.Reveal(watched, "Check this trail", "live-post"));
        var firstFrame = pacing.AnimateMessage(new() { ["id"] = "live-post" });
        Assert.AreEqual(4000, firstFrame.GetInt32("reveal_ms"));
        var send = pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("sent"), timeout.Token);
        var announce = pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("announced"), timeout.Token);
        Assert.IsFalse(send.IsCompleted);
        Assert.IsFalse(announce.IsCompleted);
        Assert.IsTrue(pacing.WaitForRoom(timeout.Token).IsCompletedSuccessfully);
        Assert.AreEqual("asset read", await pacing.Execute(RoomPacing.Effect.None, () => Task.FromResult("asset read"), timeout.Token));
        Assert.AreEqual("private message", await pacing.Execute(RoomPacing.Effect.Story, () => Task.FromResult("private message"), timeout.Token));

        using var cancelledSender = new CancellationTokenSource();
        var cancelled = pacing.Execute<string>(RoomPacing.Effect.Post, () => throw new AssertFailedException("The cancelled post ran."), cancelledSender.Token);
        cancelledSender.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);

        pacing.Watch("garden");
        Assert.AreEqual("sent", await send);
        Assert.AreEqual("announced", await announce);
        pacing.Watch(watched);
        var reloaded = pacing.AnimateMessage(new() { ["id"] = "live-post" });
        Assert.AreEqual(4000, reloaded.GetInt32("reveal_ms"));
        Assert.IsGreaterThanOrEqualTo(firstFrame.GetInt32("reveal_elapsed_ms"), reloaded.GetInt32("reveal_elapsed_ms"));
        var afterReload = pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("sent"), timeout.Token);
        Assert.IsFalse(afterReload.IsCompleted);
        pacing.Watch("garden");
        Assert.AreEqual("sent", await afterReload);
        pacing.Reveal(watched, "Off-screen messages do not pause the room.");
        pacing.Reveal("garden", "The player's message.", "player-post", pacePosts: false);
        Assert.IsGreaterThan(0, pacing.AnimateMessage(new() { ["id"] = "player-post" }).GetInt32("reveal_ms"));
        Assert.IsTrue(pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("sent"), timeout.Token).IsCompletedSuccessfully);
        pacing.ReadingSpeed = 20;
        Assert.AreEqual(200, pacing.Reveal("garden", "Look"));
        var afterReveal = pacing.Execute(RoomPacing.Effect.Post, () => Task.FromResult("sent"), timeout.Token);
        Assert.IsFalse(afterReveal.IsCompleted);
        Assert.AreEqual("sent", await afterReveal);
    }
}
