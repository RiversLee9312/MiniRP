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
    public async Task PendingRoomQuestionPausesAllAgentsUntilTheAnswer()
    {
        var world = new Workspace(NewRoot(), seedDefaultPreset: false);
        var pacing = world.Pacing;
        pacing.Activate();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        world.Chat["_room_question"] = new JsonObject { ["id"] = "question" };
        var model = pacing.WaitForRoom(timeout.Token);
        var readAsset = pacing.Execute("view_asset", () => Task.FromResult("asset read"), timeout.Token);
        var send = pacing.Execute("chat_send", () => Task.FromResult("sent"), timeout.Token);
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
            Assert.IsTrue(pacing.WaitForRoom(deadline.Token, environment: true).IsCompletedSuccessfully);
            Assert.AreEqual("continued", await pacing.Execute("view_asset", () => Task.FromResult("continued"), deadline.Token, environment: true));
            Assert.AreEqual("announced", await pacing.Execute("chat_send", () => Task.FromResult("announced"), deadline.Token, environment: true));
            lock (world.RoomGate)
            {
                world.Chat["_copilot"] = new JsonObject { ["status_read_until_ms"] = DateTimeOffset.UtcNow.AddMilliseconds(300).ToUnixTimeMilliseconds() };
                pacing.Changed();
                pacing.SetPlayerPaused(false);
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
        var send = pacing.Execute("chat_send", () => Task.FromResult("sent"), timeout.Token);
        var announce = pacing.Execute("chat_send", () => Task.FromResult("announced"), timeout.Token);
        Assert.IsFalse(send.IsCompleted);
        Assert.IsFalse(announce.IsCompleted);
        Assert.IsTrue(pacing.WaitForRoom(timeout.Token).IsCompletedSuccessfully);
        Assert.AreEqual("asset read", await pacing.Execute("view_asset", () => Task.FromResult("asset read"), timeout.Token));
        Assert.AreEqual("private message", await pacing.Execute("send_message", () => Task.FromResult("private message"), timeout.Token));

        using var cancelledSender = new CancellationTokenSource();
        var cancelled = pacing.Execute<string>("chat_send", () => throw new AssertFailedException("The cancelled post ran."), cancelledSender.Token);
        cancelledSender.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancelled);

        pacing.Watch("garden");
        Assert.AreEqual("sent", await send);
        Assert.AreEqual("announced", await announce);
        pacing.Watch(watched);
        var reloaded = pacing.AnimateMessage(new() { ["id"] = "live-post" });
        Assert.AreEqual(4000, reloaded.GetInt32("reveal_ms"));
        Assert.IsGreaterThanOrEqualTo(firstFrame.GetInt32("reveal_elapsed_ms"), reloaded.GetInt32("reveal_elapsed_ms"));
        var afterReload = pacing.Execute("chat_send", () => Task.FromResult("sent"), timeout.Token);
        Assert.IsFalse(afterReload.IsCompleted);
        pacing.Watch("garden");
        Assert.AreEqual("sent", await afterReload);
        pacing.Reveal(watched, "Off-screen messages do not pause the room.");
        pacing.Reveal("garden", "The player's message.", "player-post", pacePosts: false);
        Assert.IsGreaterThan(0, pacing.AnimateMessage(new() { ["id"] = "player-post" }).GetInt32("reveal_ms"));
        Assert.IsTrue(pacing.Execute("chat_send", () => Task.FromResult("sent"), timeout.Token).IsCompletedSuccessfully);
        pacing.ReadingSpeed = 20;
        Assert.AreEqual(200, pacing.Reveal("garden", "Look"));
        var afterReveal = pacing.Execute("chat_send", () => Task.FromResult("sent"), timeout.Token);
        Assert.IsFalse(afterReveal.IsCompleted);
        Assert.AreEqual("sent", await afterReveal);
    }
}
