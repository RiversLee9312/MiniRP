using MiniRP.Desktop;
using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class WorkspaceAgentTests
{
    [TestMethod]
    public async Task CompactionArchivesFullHistoryAndRetainsAnActiveRequest()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var model = Fixture(round => new JsonObject { ["content"] = round == 0 ? "Preserved key: note/task. Continue the request." : "Done." },
            requests.Add, new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture", BackgroundCompaction: false));
        using var session = TestAgentSession.Open("chat", Path.Combine(world.ChatRoot, "compact-test.sqlite"), model, _ => { });
        var original = new string('x', 330000);
        const string recent = "Recent but already covered by the checkpoint.";
        session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original },
            new JsonObject { ["role"] = "assistant", ["content"] = recent }));
        await session.Run("Test", "Continue", CancellationToken.None);
        var archives = session.Db.ListEntries(new() { ["prefix"] = "_archive/history/" }).GetArray("entries");
        Assert.AreEqual(1, archives.Count);
        var archived = JsonValues.ParseObject(session.Db.Get(archives[0].GetString("key"))!).GetArray("history");
        CollectionAssert.AreEqual(new[] { original, recent, "Continue" }, archived.Select(item => item.GetString("content")).ToArray());
        CollectionAssert.AreEqual(new[] { "Continue", "Done." }, session.History.Select(item => item.GetString("content")).ToArray());
        var outgoing = requests.Last().GetArray("messages");
        CollectionAssert.AreEqual(new[] { "system", "system", "user", "user" }, outgoing.Select(item => item.GetString("role")).ToArray());
        Assert.AreEqual("Continue", outgoing[3].GetString("content"));
        StringAssert.Contains(CheckpointData(outgoing), "Preserved key: note/task.");
        Assert.AreEqual(ContextCheckpoint.ReadbackReminder, outgoing[1].GetString("content"));
        Assert.IsTrue(session.Summary.Contains("note/task", StringComparison.Ordinal));
    }

    private static bool IsCheckpointRequest(JsonArray messages) => messages.Skip(1).Any(message =>
        message.GetString("role") == "system" &&
        message.GetString("content").StartsWith("Write a continuation checkpoint", StringComparison.Ordinal));

    private static string CheckpointData(JsonArray messages) => messages.Single(message =>
        message.GetString("role") == "user" && message.GetString("content").StartsWith(ContextCheckpoint.SummaryLabel, StringComparison.Ordinal))
        .GetString("content");

    private static int ReadbackReminders(JsonArray messages) => messages.Count(message =>
        message.GetString("role") == "system" && message.GetString("content") == ContextCheckpoint.ReadbackReminder);

    private static string IndexRow(string key, string when) => JsonValues.Serialize(new JsonObject { ["key"] = key, ["when"] = when });

    [TestMethod]
    [DataRow("notes/inspection-label", "Label J19 is bolted to the brass rack. Deliver it to the upper plumb gallery.", 9)]
    [DataRow("notes/bridge-route", "Reach the inspection box by the west steps of the bridge.", 1)]
    public async Task PostCheckpointAgentCanReadItsOwnIndexedNoteWithoutSeeingAnotherRolesMemory(string key, string fact, int revision)
    {
        const string otherKey = "notes/other-character";
        const string otherFact = "Other character's private amber-latch canary.";
        const string probe = "Where do I go to complete the inspection handoff?";
        var world = NewWorld();
        var path = Path.Combine(world.ChatRoot, "role-a", "chat.sqlite");
        var otherPath = Path.Combine(world.ChatRoot, "role-b", "chat.sqlite");
        var requests = new List<JsonObject>();
        var events = new List<JsonObject>();
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 20000, MaxOutput: 1500, CompactAt: 5600, BackgroundCompaction: false);

        using (var other = TestAgentSession.Open("chat", otherPath, Fixture(_ => new() { ["content"] = "Recorded." }), _ => { }))
        {
            other.Db.Write(otherKey, otherFact);
            other.Receive("private-original", otherFact);
        }
        using (var original = TestAgentSession.Open("chat", path, Fixture(_ =>
        {
            var messages = requests[^1].GetArray("messages");
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Continuing the scene." };
            var candidates = messages.Single(message => message.GetString("content").StartsWith(ContextCheckpoint.CandidateLabel, StringComparison.Ordinal));
            Assert.AreEqual("user", candidates.GetString("role"));
            CollectionAssert.AreEqual(new[] { key }, JsonNode.Parse(candidates.GetString("content")[ContextCheckpoint.CandidateLabel.Length..])!
                .AsArray().Select(item => item!.GetValue<string>()).ToArray());
            Assert.DoesNotContain(otherFact, JsonValues.Serialize(messages));
            return new() { ["content"] = "An inspection is pending.\r\n## Memory DB index\r\n" + string.Join('\n',
                IndexRow(key, "Read for the exact pending handoff details."), IndexRow(key, "Duplicate label."),
                IndexRow(otherKey, "Other character's private label."), IndexRow("notes/zero", "Empty write."),
                IndexRow("notes/whitespace", "Whitespace-only note."), IndexRow("notes/unknown", "Invented label."),
                IndexRow("_history/imported", "Internal state."), "{\"when\":\"Malformed entry without a key\"}",
                "{\"when\":\"Invalid surrogate\",\"key\":\"\\uD800\"}") };
        }, requests.Add, provider), events.Add))
        {
            for (var current = 0; current < revision; current++) original.Db.Write(key, fact, current);
            original.Db.Write("notes/zero", "");
            original.Db.Write("notes/whitespace", "\t\u2003\n");
            original.Receive("inspection-original", fact);
            var beforePath = Path.Combine(world.ChatRoot, "before-probe.sqlite");
            original.Db.SnapshotSession(beforePath);
            using (var before = TestAgentSession.Open("chat", beforePath, Fixture(_ => new()
            {
                ["content"] = requests[^1].GetArray("messages").Single(message => message.GetString("content") == fact).GetString("content")
            }, requests.Add, provider), _ => { }))
                Assert.AreEqual(fact, (await before.Run("Track the inspection.", probe, CancellationToken.None)).GetString("content"));

            original.Insert(new string('x', 26000), "assistant");
            await original.Run("Track the inspection.", "Move the story forward.", CancellationToken.None);
            Assert.HasCount(1, events.Where(item => item.GetString("kind") == "compacted").ToArray());
            Assert.DoesNotContain(fact, original.Summary);
            Assert.Contains(IndexRow(key, "Read for the exact pending handoff details."), original.Summary);
            foreach (var rejected in new[] { otherKey, "notes/zero", "notes/whitespace", "notes/unknown", "_history/imported", "Duplicate label" })
                Assert.DoesNotContain(rejected, original.Summary);
        }

        requests.Clear();
        events.Clear();
        using var reopened = TestAgentSession.Open("chat", path, Fixture(round => round switch
        {
            0 => Assistant(ReadNote( new() { ["key"] = key }), ReadNote( new() { ["key"] = otherKey }),
                SearchLibrary( new() { ["source"] = "history", ["query"] = "amber-latch" })),
            1 => new() { ["content"] = requests[^1].GetArray("messages").Where(message => message.GetString("role") == "tool")
                .Select(message => JsonValues.ParseObject(message.GetString("content"))).Single(item => item.GetString("key") == key).GetString("content") },
            _ => new() { ["content"] = "Hello." }
        }, requests.Add, provider), events.Add);
        Assert.AreEqual(fact, (await reopened.Run("Track the inspection.", probe, CancellationToken.None)).GetString("content"));
        var first = requests[0].GetArray("messages");
        Assert.AreEqual(1, ReadbackReminders(first));
        Assert.DoesNotContain(fact, JsonValues.Serialize(first));
        Assert.DoesNotContain(otherFact, JsonValues.Serialize(requests[1]));
        StringAssert.Contains(CheckpointData(first), key);
        var reads = requests[1].GetArray("messages").Where(item => item.GetString("role") == "tool").ToArray();
        Assert.IsTrue(reads.Any(item => item.GetString("content").Contains(fact, StringComparison.Ordinal)));
        Assert.IsTrue(reads.Any(item => item.GetString("content").Contains("entry not found", StringComparison.Ordinal)));

        events.Clear();
        reopened.Db.DeleteEntry(key, revision);
        Assert.AreEqual("Hello.", (await reopened.Run("Track the inspection.", "Say hello.", CancellationToken.None)).GetString("content"));
        Assert.HasCount(3, requests);
        var routine = requests[2].GetArray("messages");
        Assert.AreEqual(1, ReadbackReminders(routine));
        Assert.DoesNotContain("Memory DB index", CheckpointData(routine));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "tool_start"));
    }

    [TestMethod]
    [DataRow(6, true)]
    [DataRow(36, false)]
    public async Task CheckpointToolReadsCanContinueWhileTheyFitTheWindow(int readRounds, bool fillsWindow)
    {
        var requests = new List<JsonObject>();
        var calls = 0;
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 24000, MaxOutput: 12000, CompactAt: 8000, BackgroundCompaction: false);
        var model = Fixture(_ =>
        {
            var body = requests[^1];
            var messages = body.GetArray("messages");
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Normal answer." };
            CollectionAssert.AreEquivalent(new[] { "exec", "reset" }, body.GetArray("tools")
                .Select(tool => tool.GetObject("function").GetString("name")).ToArray());
            var exec = body.GetArray("tools").Select(tool => tool.GetObject("function"))
                .Single(tool => tool.GetString("name") == CodeMode.Name);
            CollectionAssert.AreEqual(new[] { "code" }, exec.GetObject("parameters").GetObject("properties")
                .Select(property => property.Key).ToArray());
            CollectionAssert.AreEquivalent(Array.Empty<string>(),
                ExtensionTestFixtures.CodeCatalog(body).GetArray(AgentLibrary.Name).Select(item => JsonValues.GetText(item)).ToArray());
            Assert.IsLessThanOrEqualTo(provider.ContextWindow, ContextBudget.Estimate(body) + body.GetInt32("max_tokens"));
            const string finishInstruction = "Write the final checkpoint";
            if (!fillsWindow || calls < readRounds)
                Assert.DoesNotContain(finishInstruction, messages[^1].GetString("content"));
            var results = messages.Where(message => message.GetString("role") == "tool" &&
                message.GetString("name") != AgentSkill.Turn.Activate).ToArray();
            if (calls == 1)
            {
                Assert.HasCount(4, results);
                Assert.AreEqual(2400, JsonValues.ParseObject(results[0].GetString("content")).GetString("content").Length);
                var listing = results[1].GetString("content");
                var entries = JsonValues.ParseObject(listing)["entries"];
                Assert.IsInstanceOfType<JsonArray>(entries, listing);
                CollectionAssert.AreEquivalent(Enumerable.Range(0, 9).Select(index => $"note/{index:D2}").ToArray(),
                    ((JsonArray)entries).Select(entry => entry.GetString("key")).ToArray());
            }
            if (calls == readRounds)
            {
                if (fillsWindow)
                {
                    StringAssert.Contains(results[^1].GetString("content"), "Result shortened");
                    StringAssert.Contains(messages[^1].GetString("content"), finishInstruction);
                }
                Assert.HasCount(readRounds + 3, results);
                return new() { ["content"] = "The green lantern was recorded." };
            }

            return calls++ switch
            {
                0 => Assistant(ReadNote( new() { ["key"] = "note/00", ["length"] = 2400 }),
                    // A checkpoint must return its read even if a model sends the normal exec soft-wait hint.
                    ListNotes(new() { ["prefix"] = "note/", ["limit"] = 9 }, fillsWindow ? CodeMode.MinTimeoutSeconds : null),
                    ReadNote( new() { ["key"] = "note/01" }), ReadNote( new() { ["key"] = "note/02" })),
                5 when fillsWindow => Assistant(ReadNote( new() { ["key"] = "large", ["length"] = 64000 })),
                _ => Assistant(ReadNote( new() { ["key"] = "note/01" }))
            };
        }, requests.Add, provider);
        using var session = TestAgentSession.Open("preset", Path.Combine(NewWorld().ChatRoot, "checkpoint-window.sqlite"), model, _ => { });
        session.Restore(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = new string('x', 27000) }));
        for (var i = 0; i < 9; i++) session.Db.Write($"note/{i:D2}", i == 0 ? new string('n', 2400) : "Short note");
        session.Db.Write("large", new string('光', 32000));
        var reply = await session.Run("Preset task", "Continue", CancellationToken.None);
        Assert.AreEqual("Normal answer.", reply.GetString("content"));
        Assert.AreEqual(readRounds, calls);
        StringAssert.Contains(session.Summary, "green lantern");
    }

    [TestMethod]
    public async Task LegacyInvalidCheckpointsRecoverAndRepeatedInvalidOutputLeavesHistoryIntact()
    {
        var path = Path.Combine(NewWorld().ChatRoot, "checkpoint-recovery.sqlite");
        var latest = "_archive/history/fixture-new";
        var earlier = "_archive/history/fixture-old";
        var original = new string('q', 15600);
        using (var db = new MemoryDb(path))
        {
            db.WriteInternal((earlier, """{"previous_summary":"The lantern is green."}"""),
                (latest, JsonValues.Serialize(new JsonObject { ["previous_summary"] = ContextCheckpoint.WithArchive("<tool_call>", earlier) })),
                ("_context/summary", ContextCheckpoint.WithArchive("<｜DSML｜ calls>", latest)),
                ("_context/history", JsonValues.Serialize(new JsonArray(new JsonObject { ["role"] = "user", ["content"] = original }))));
        }
        var requests = new List<JsonObject>();
        var attempts = 0;
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 18000, MaxOutput: 8000, CompactAt: 4000, BackgroundCompaction: false);
        var model = Fixture(_ =>
        {
            var messages = requests[^1].GetArray("messages");
            var summary = CheckpointData(messages);
            StringAssert.Contains(summary, "The lantern is green.");
            StringAssert.Contains(summary, latest);
            Assert.DoesNotContain("DSML", summary);
            Assert.AreEqual(IsCheckpointRequest(messages) ? 0 : 1, ReadbackReminders(messages));
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Normal answer." };
            attempts++;
            return new() { ["content"] = attempts == 1 ? "<｜DSML｜ calls>" : "A partial checkpoint." };
        }, requests.Add, provider, finishReason: round => round == 1 ? "length" : "stop");
        using var session = TestAgentSession.Open("preset", path, model, _ => { });
        await session.Run("Preset task", "Continue", CancellationToken.None);
        await session.Run("Preset task", new string('y', 3000), CancellationToken.None);
        Assert.AreEqual(2, attempts);
        Assert.HasCount(4, requests);
        StringAssert.Contains(requests[1].GetArray("messages").Last(message => message.GetString("role") == "system").GetString("content"),
            "The previous attempt did not complete.");
        StringAssert.Contains(session.Summary, "The lantern is green.");
        Assert.IsTrue(session.History.Any(message => message.GetString("content") == original));
    }

    [TestMethod]
    public async Task CheckpointForkKeepsTheModelPrefixAndReadsMemoryWithoutExecutingParentTools()
    {
        var world = NewWorld();
        var requests = new List<JsonObject>();
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "session-model",
            ContextWindow: 18000, MaxOutput: 1000, CompactAt: 5200, BackgroundCompaction: false);
        var checkpointTurns = 0;
        var fixture = Fixture(_ =>
        {
            var messages = requests[^1].GetArray("messages");
            if (!IsCheckpointRequest(messages)) return new() { ["content"] = "Normal reply." };
            if (checkpointTurns++ == 0)
                return Assistant(ReadNote( new() { ["key"] = "note/current" }),
                    WriteNote( new() { ["key"] = "note/forbidden", ["content"] = "must not persist" }),
                    Call("exec", new() { ["code"] = "return await api.Ripgrep.replace({asset:await api.Storage.getLibraryAssetURL('memory', {}),pattern:'confirmed',replacement:'modified'});" }));
            var outputs = messages.Where(message => message.GetString("role") == "tool" &&
                message.GetString("name") != AgentSkill.Turn.Activate).ToArray();
            StringAssert.Contains(outputs[0].GetString("content"), "confirmed project state");
            Assert.IsFalse(ExtensionTestFixtures.OffersInBody(requests[^1], "dbWrite"));
            StringAssert.Contains(outputs[1].GetString("content"), "api.Library.modify is not a function");
            StringAssert.Contains(outputs[2].GetString("content"), "access_denied");
            return new() { ["content"] = "Use note/current for the confirmed project state." };
        }, requests.Add, provider);
        using var session = TestAgentSession.Open("preset", Path.Combine(world.ChatRoot, "checkpoint-branch.sqlite"), fixture, _ => { });
        session.Db.Write("note/current", "confirmed project state");
        var skill = new AgentSkill("FixtureTask", "Execute work.", new JsonArray(Tools.Define("modifyWorld", "Change state.")),
            (_, _, _) => throw new AssertFailedException("Checkpoint executed a parent tool."), Required: true);
        var original = "Original instructions from the user. " + new string('x', 11500);
        await session.Run("Preset task.", original, skill, CancellationToken.None);
        session.Db.Write("_context/db-watches", "{\"note/current\":0}", internalWrite: true);
        await session.Run("Preset task.", "Continue. " + new string('y', 4800), skill, CancellationToken.None);

        Assert.AreEqual(2, checkpointTurns);
        var initial = requests[0].GetArray("messages");
        var branch = requests[1].GetArray("messages");
        CollectionAssert.AreEqual(initial.Select(JsonValues.Serialize).ToArray(), branch.Take(initial.Count).Select(JsonValues.Serialize).ToArray());
        Assert.IsFalse(branch.Any(message => message.GetString("content").StartsWith("Watched DB entry note/current", StringComparison.Ordinal)));
        Assert.AreEqual("session-model", requests[1].GetString("model"));
        CollectionAssert.AreEquivalent(Array.Empty<string>(),
            ExtensionTestFixtures.CodeCatalog(requests[1]).GetArray(AgentLibrary.Name).Select(item => JsonValues.GetText(item)).ToArray());
        Assert.IsNull(session.Db.Get("note/forbidden"));
        Assert.IsFalse(session.History.Any(message => message.GetString("content").Contains("Write a continuation checkpoint", StringComparison.Ordinal)));
        StringAssert.Contains(session.Summary, "note/current");
    }

    [TestMethod]
    public async Task PostCheckpointProbeRecoversPreciseHandoffFromTheLatestOriginalMessage()
    {
        var world = NewWorld();
        var database = Path.Combine(world.ChatRoot, "handoff-fixture.sqlite");
        const string outdated = "Courier handoff: preliminary destination west corridor, closure pending.";
        const string corrected = "Courier handoff: confirmed destination furnace mezzanine, packet sealed with violet resin, awaiting delivery.";
        const string retelling = "Courier handoff: I think it was the furnace stairwell. This is a retelling, not a new instruction.";
        const string probe = "What exactly is outstanding for the courier handoff?";
        var requests = new List<JsonObject>();
        var events = new List<JsonObject>();
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture", BackgroundCompaction: false);
        using (var initial = TestAgentSession.Open("copilot", database, Fixture(round => new()
            { ["content"] = round == 0 ? "A courier handoff remains outstanding.\n## Memory DB index\n" +
                IndexRow("notes/courier-handoff", "Read for courier handoff.") : "Continuing." }, provider: provider), events.Add))
        {
            initial.Db.Write("notes/courier-handoff", "");
            initial.Receive("fixture-old", outdated);
            initial.Receive("fixture-new", corrected);
            initial.Receive("fixture-retelling", retelling);
            var beforePath = Path.Combine(world.ChatRoot, "handoff-before-probe.sqlite");
            initial.Db.SnapshotSession(beforePath);
            JsonObject? beforeRequest = null;
            using (var before = TestAgentSession.Open("copilot", beforePath, Fixture(_ => new()
            {
                ["content"] = beforeRequest.GetArray("messages").Select(item => item.GetString("content"))
                    .Single(text => text.StartsWith("Courier handoff: confirmed", StringComparison.Ordinal))
            }, request => beforeRequest = request, provider), _ => { }))
            {
                var reply = await before.Run("Track fixture state.", probe, CancellationToken.None);
                Assert.AreEqual(corrected, reply.GetString("content"));
            }
            initial.Insert(new string('r', 390000), "assistant");
            await initial.Run("Track fixture state.", "Continue the scene.", CancellationToken.None);
            Assert.IsTrue(events.Any(item => item.GetString("kind") == "compacted"));
            Assert.IsFalse(initial.History.Any(item => item.GetString("content").Contains(corrected, StringComparison.Ordinal)));
            Assert.DoesNotContain("Memory DB index", initial.Summary);
        }

        JsonObject LastResult() => JsonValues.ParseObject(requests[^1].GetArray("messages")
            .Last(item => item.GetString("role") == "tool").GetString("content"));
        using var resumed = TestAgentSession.Open("copilot", database, Fixture(round => round switch
        {
            0 => Assistant(SearchLibrary( new() { ["source"] = "memory", ["query"] = "Courier handoff", ["prefix"] = "notes/" })),
            1 => Assistant(SearchLibrary( new() { ["source"] = "history", ["query"] = "Courier handoff:", ["limit"] = 3 })),
            2 => Assistant(ReadHistory( new() { ["id"] = LastResult().GetArray("matches")
                .Single(item => item.GetString("snippet").Contains("confirmed", StringComparison.Ordinal)).GetString("id") })),
            _ => new JsonObject { ["content"] = LastResult().GetString("content") }
        }, requests.Add, provider), events.Add);
        Assert.AreEqual(corrected, (await resumed.Run("Track fixture state.", probe, CancellationToken.None)).GetString("content"));
        Assert.AreEqual(1, ReadbackReminders(requests[0].GetArray("messages")));
        Assert.DoesNotContain("furnace mezzanine", JsonValues.Serialize(requests[0]));
        Assert.DoesNotContain("violet resin", JsonValues.Serialize(requests[0]));
        var outputs = requests[^1].GetArray("messages").Where(e => e.GetString("role") == "tool").ToArray();
        Assert.HasCount(0, JsonValues.ParseObject(outputs[^3].GetString("content")).GetArray("matches"));
        var hits = JsonValues.ParseObject(outputs[^2].GetString("content")).GetArray("matches");
        Assert.IsTrue(hits.Any(hit => hit.GetString("snippet").Contains(retelling, StringComparison.Ordinal)));
        Assert.IsTrue(hits.Any(hit => hit.GetString("snippet").Contains(corrected, StringComparison.Ordinal)));
        Assert.IsTrue(hits.Any(hit => hit.GetString("snippet").Contains(outdated, StringComparison.Ordinal)));
        Assert.AreEqual(corrected, LastResult().GetString("content"));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task AnExpandingCheckpointLeavesTheOriginalPromptIntact(bool background)
    {
        using var db = new MemoryDb(":memory:");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<JsonObject>();
        using var compactor = new ContextCompactor(db, "preset", (_, _) => throw new AssertFailedException("History was archived."), events.Add);
        var provider = new Provider("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture",
            ContextWindow: 2_048, CompactAtPercent: 60, BackgroundCompaction: background, BackgroundCompactAtPercent: 50);
        var model = new ModelClient(new HostPort(_ => { }), () => provider);
        var budget = new ContextBudget(provider);
        var stored = new JsonObject { ["role"] = "user", ["content"] = new string('x', 1250) };
        var input = new JsonObject { ["role"] = "user", ["content"] = "Continue." };
        var history = new JsonArray(stored, input);
        var verbose = new string('y', 1350);
        int Cost(JsonObject message) => message.GetString("content").Length;
        Task<string> Compact(bool prepareOnly = false) => compactor.Compact(model, history, "", "", budget,
            (items, summary, _) => items.OfType<JsonObject>().Sum(Cost) + summary.Length,
            background ? [] : [input], _ => true, (_, _) => Assert.Fail("An expanding checkpoint was applied."),
            (items, _) => items, (_, _, _) => Task.FromResult(verbose), timeout.Token, prepareOnly);

        if (background)
        {
            await Compact(prepareOnly: true);
            while (db.Get("_context/prepared-compaction") is null) await Task.Delay(10, timeout.Token);
        }

        Assert.AreEqual("", await Compact());
        Assert.AreEqual(2, history.Count);
        Assert.AreSame(stored, history[0]);
        Assert.IsTrue(events.Single(item => item.GetString("kind") == "context_trace" && !item.GetBoolean("running"))
            .GetBoolean("compaction_failed"));
        if (background) Assert.AreEqual("{}", db.Get("_context/prepared-compaction"));
    }
}
