using System.Text.Json.Nodes;

namespace MiniRP.Core.Tests;

public sealed partial class RunRecoveryTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task PresetRecoversReasoningAndCommittedEditAfterNetworkFailureAndReopen(bool append) =>
        RecoverPresetEdit(append, null);

    [TestMethod]
    [DataRow("stop")]
    [DataRow("length")]
    public Task PresetKeepsFailureAndCommittedEditAcrossRestartAfterBlankOrTruncatedReply(string finishReason) =>
        RecoverPresetEdit(false, finishReason);

    [TestMethod]
    public Task SwitchingPresetsDuringGenerationPreservesTheCommittedEdit() =>
        RecoverPresetEdit(false, null, switchPreset: true);

    private static async Task RecoverPresetEdit(bool append, string? finishReason, bool switchPreset = false)
    {
        const string input = "Set the fixture subtitle.";
        const string partial = "I saved the proposed subtitle and am checking it.";
        const string subtitle = "Recovery fixture";
        var directory = Directory.CreateTempSubdirectory("minirp-interrupted-preset-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
            var root = directory.FullName;
            string preset;
            string? failure = null;
            await using (var before = new Engine(root))
            {
                preset = before.Workspace.PresetId;
                Configure(before);
                before.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
                await Wait(before, "preset_opened", timeout.Token);
                before.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = input });
                using var scripts = new MiniRP.Desktop.PluginScripts();
                var request = await ExtensionTestFixtures.NextModel(before, scripts);
                var call = ExtensionTestFixtures.CodeCall("exec", PresetScript.Edit("doc.subtitle = input.text;", new() { ["text"] = subtitle }),
                    JsonValues.ParseObject(request.GetString("body")), "staged-edit");
                Reply(before, request, new() { ["tool_calls"] = new JsonArray(call) }, done: true);
                request = await ExtensionTestFixtures.NextModel(before, scripts);
                Reply(before, request, new() { ["reasoning_content"] = partial }, done: false);
                Assert.AreEqual(partial, (await Wait(before, "delta", timeout.Token)).GetString("text"));
                if (switchPreset)
                {
                    var target = before.Workspace.CreatePreset("Another preset");
                    before.Dispatch(new() { ["op"] = "home", ["preset"] = target, ["switch_from"] = preset });
                    Assert.AreEqual(target, (await Wait(before, "home", timeout.Token)).GetString("preset"));
                    Assert.AreNotEqual(subtitle, before.Workspace.Config.GetString("subtitle"));
                }
                else if (finishReason is null)
                {
                    before.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
                        ["error"] = "Fixture connection dropped.", ["network_error"] = true });
                    await Wait(before, "http_request", timeout.Token);
                    before.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
                    await Wait(before, "cancelled", timeout.Token);
                }
                else
                {
                    var choice = new JsonObject { ["finish_reason"] = finishReason,
                        ["delta"] = new JsonObject { ["content"] = finishReason == "length" ? "unfinished answer" : " \n\t " } };
                    var frame = new JsonObject { ["choices"] = new JsonArray(choice) };
                    before.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
                        ["data"] = "data: " + frame.ToJsonString() + "\n\ndata: [DONE]\n\n", ["done"] = true });
                    failure = (await Wait(before, "error", timeout.Token)).GetString("message");
                    StringAssert.Contains(failure, finishReason == "length" ? "finish_reason=length" : "without a visible reply");
                }
            }

            var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));
            using (var inbox = new MemoryDb(database))
                AgentSession.StoreSteer(inbox, "fixture-callback", new() { ["role"] = "user", ["_harness_hidden"] = true,
                    ["content"] = "A notification received while the run was interrupted." });
            await using var after = new Engine(root);
            Configure(after);
            if (after.Workspace.PresetId != preset)
            {
                after.Dispatch(new() { ["op"] = "home", ["preset"] = preset });
                await Wait(after, "home", timeout.Token);
            }
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            JsonObject? reopened = null;
            JsonObject? recovery = null;
            while (reopened == null || recovery == null)
            {
                foreach (var item in after.Poll().OfType<JsonObject>())
                {
                    if (item.GetString("kind") == "preset_opened") reopened = item;
                    if (item.GetString("kind") == "run_recovery" && item.GetString("agent") == "preset" &&
                        item.GetBoolean("available")) recovery = item;
                }
                if (reopened == null || recovery == null) await Task.Delay(5, timeout.Token);
            }
            if (failure != null)
            {
                var diagnostic = recovery.GetObject("failure");
                Assert.AreEqual(failure, diagnostic.GetString("message"));
                Assert.IsTrue(diagnostic.GetBoolean("model_turn"));
                if (finishReason == "stop") Assert.AreEqual("core_error_empty_reply", diagnostic.GetString("message_key"));
            }
            Assert.IsTrue(reopened.GetArray("blocks").Any(item => item.GetString("reasoning") == partial));
            Assert.AreEqual(subtitle, reopened.GetObject("config").GetString("subtitle"));
            using (var db = MemoryDb.ReadOnly(database))
            {
                Assert.IsNotNull(db.Get(InteractiveRun.Pending));
                if (finishReason is not null)
                {
                    var row = db.Query("SELECT content FROM entries WHERE key GLOB ? ORDER BY rowid DESC LIMIT 1",
                        AgentRun.Measurements + "*").Single();
                    var measurement = JsonValues.ParseObject(row["content"]);
                    Assert.AreEqual(finishReason, measurement.GetString("finish_reason"));
                }
            }
            after.Dispatch(new() { ["op"] = append ? "message" : "resume_run", ["agent"] = "preset",
                ["text"] = "Keep the proposed subtitle.", ["preset"] = preset });
            var resumed = await Wait(after, "http_request", timeout.Token);
            var history = JsonValues.ParseObject(resumed.GetString("body")).GetArray("messages");
            Assert.HasCount(1, history.Where(item => item.GetString("content") == input).ToArray());
            Assert.HasCount(1, history.Where(item => item.GetString("tool_call_id") == "staged-edit").ToArray());
            Assert.IsTrue(history.Any(item => item.GetString("content").StartsWith("Continue the interrupted task", StringComparison.Ordinal)));
            var callback = history.ToList().FindIndex(item => item.GetString("content") == "A notification received while the run was interrupted.");
            Assert.IsTrue(callback >= 0);
            if (append)
            {
                Assert.AreEqual(1, history.Count(item => item.GetString("content") == "Keep the proposed subtitle."));
                Assert.IsTrue(history.ToList().FindIndex(item => item.GetString("content") == "Keep the proposed subtitle.") > callback);
            }
            Reply(after, resumed, new() { ["content"] = "The edit is complete." }, done: true);
            await Wait(after, "completed", timeout.Token);
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            reopened = await Wait(after, "preset_opened", timeout.Token);
            Assert.AreEqual(subtitle, reopened.GetObject("config").GetString("subtitle"));
            Assert.HasCount(1, reopened.GetArray("blocks").Where(item => item.GetString("content") == input).ToArray());
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task AcceptedPausedPresetInputIsShownAndDeliveredAfterRestart()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            string preset, id = WorkspaceIds.New();
            await using (var before = new Engine(directory.FullName))
            {
                Configure(before);
                preset = before.Workspace.PresetId;
                before.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
                await Wait(before, "preset_opened", timeout.Token);
                before.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Original" });
                await Wait(before, "http_request", timeout.Token);
                before.Dispatch(new() { ["op"] = "cancel", ["agent"] = "preset" });
                await Wait(before, "cancelled", timeout.Token);
                using var db = new MemoryDb(SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(directory.FullName, preset)));
                var plan = JsonValues.ParseObject(db.Get(InteractiveRun.Pending)!);
                var delivery = new JsonObject { ["role"] = "user", ["content"] = "Follow-up", [InteractiveRun.MessageKey] = plan.GetString("id") };
                plan["accepted_input"] = new JsonObject { ["block"] = new JsonObject { ["id"] = id, ["kind"] = "user",
                    ["agent"] = "preset", ["content"] = "Follow-up" }, ["message"] = new JsonObject { ["role"] = "user", ["content"] = "Follow-up" },
                    ["consume_draft"] = true, ["delivery"] = delivery.DeepClone() };
                SessionNotifications.StoreAccepted(db, "room-" + id, delivery, plan.ToJsonString());
            }
            await using var after = new Engine(directory.FullName);
            Configure(after);
            after.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
            var opened = await Wait(after, "preset_opened", timeout.Token);
            Assert.AreEqual(1, opened.GetArray("blocks").Count(item => item.GetString("id") == id));
            after.Dispatch(new() { ["op"] = "resume_run", ["agent"] = "preset", ["preset"] = preset });
            var request = await Wait(after, "http_request", timeout.Token);
            var messages = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            Assert.AreEqual(1, messages.Count(item => item.GetString("content") == "Original"));
            Assert.AreEqual(1, messages.Count(item => item.GetString("content") == "Follow-up"));
            Reply(after, request, new() { ["content"] = "Finished" }, done: true);
            await Wait(after, "completed", timeout.Token);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public void PausedEditsDoNotOverwriteIndependentNestedChangesOrResurrectDeletedKeys()
    {
        var initial = JsonValues.ParseObject("""
            {"appearance":{"theme_color":"old","avatars":{"one":"before","two":"before"},"gone":null},"unchanged":true}
            """);
        var staged = JsonValues.ParseObject("""
            {"appearance":{"theme_color":"new","avatars":{"one":"before","two":"after"},"added":null},"unchanged":true}
            """);
        var current = JsonValues.ParseObject("""
            {"appearance":{"theme_color":"old","avatars":{"one":"concurrent"},"gone":null,"background_url":"asset"}}
            """);
        var expected = JsonValues.ParseObject("""
            {"appearance":{"theme_color":"new","avatars":{"one":"concurrent","two":"after"},"added":null,"background_url":"asset"}}
            """);
        var merged = LegacyTurnEdits.Rebase(current, initial, staged);
        Assert.IsTrue(JsonNode.DeepEquals(expected, merged));
        Assert.IsTrue(JsonNode.DeepEquals(merged, LegacyTurnEdits.Rebase(merged, initial, staged)));
        merged["appearance"]!["avatars"]!["one"] = "detached";
        Assert.AreEqual("concurrent", current["appearance"]!["avatars"]!.GetString("one"));
        Assert.AreEqual("before", staged["appearance"]!["avatars"]!.GetString("one"));
    }

    [TestMethod]
    public void StalePlanCannotReplaceAnUnfinishedTurnOrAttachItsFailure()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            using var session = TestAgentSession.Open("preset", Path.Combine(directory.FullName, "session.sqlite"), model, _ => { });
            InteractiveRun Plan(string text) => InteractiveRun.Create(session, text, text, "user", new(), false, true, null);
            var first = Plan("first");
            var second = Plan("second");
            first.Begin();
            first.Begin();
            Assert.ThrowsExactly<InvalidOperationException>(second.Begin);
            second.RecordFailure(new IOException("late failure"));
            var pending = InteractiveRun.Read(session)!;
            Assert.AreEqual(first.Id, pending.Id);
            Assert.IsNull(pending.Plan["failure"]);
            first.Complete();
            first.RecordFailure(new IOException("after completion"));
            Assert.IsNull(InteractiveRun.Read(session));
        }
        finally { directory.Delete(true); }
    }

    [TestMethod]
    public void LegacyAbandonedStageIsIsolatedWithoutDiscardingTheOriginalEdit()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "session.sqlite");
            const string stages = InteractiveRun.Pending + "/stage/";
            const string archived = AgentRun.Prefix + "legacy-stages/";
            const string edit = """{"staged":{"name":"unsaved"}}""";
            using (var db = new MemoryDb(path))
            {
                db.WriteInternal((InteractiveRun.Pending, """{"id":"active"}"""),
                    (stages + "active", "{}"), (stages + "abandoned", edit), ("_inbox/accepted", "1"));
            }
            var model = new ModelClient(new HostPort(_ => { }), () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            for (var i = 0; i < 2; i++)
            {
                using var session = TestAgentSession.Open("preset", path, model, _ => { });
                Assert.IsNull(session.Db.Get(stages + "abandoned"));
                Assert.AreEqual(edit, session.Db.Get(archived + "abandoned"));
                Assert.AreEqual("{}", session.Db.Get(stages + "active"));
                Assert.AreEqual("1", session.Db.Get("_inbox/accepted"));
            }
            using var original = new MemoryDb(path);
            original.WriteInternal((InteractiveRun.Pending, "invalid"));
            InteractiveRun.ArchiveAbandonedStages(original);
            Assert.AreEqual("{}", original.Get(stages + "active"));
            original.WriteInternal((InteractiveRun.Pending, null));
            InteractiveRun.ArchiveAbandonedStages(original);
            Assert.IsNull(original.Get(stages + "active"));
            Assert.AreEqual("{}", original.Get(archived + "active"));
        }
        finally { directory.Delete(true); }
    }
}
