using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class AgentToolTraceTests
{
    [TestMethod]
    [DataRow("preset.library")]
    [DataRow("private-trace-fixture.txt")]
    public async Task CodeModeHostToolsEmitOnePairedTraceAndStayPrivateAcrossReopen(string fixturePath)
    {
        var root = NewRoot();
        try
        {
            string preset;
            var events = new List<JsonObject>();
            await using (var engine = new Engine(root))
            using (var scripts = new PluginScripts())
            {
                Configure(engine);
                preset = engine.Workspace.PresetId;
                engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["preset"] = preset, ["text"] = "Inspect tools." });
                var first = await NextModel(engine, scripts);
                var pathLiteral = JsonValue.Create(fixturePath)!.ToJsonString();
                ReplyTool(engine, first, CodeMode.Name, new() { ["code"] = $$"""
                    const container = await api.Storage.getContainerAssetURL("session", {});
                    const path = await api.ContainerFS.getFile(container, {{pathLiteral}}, {create:true, mime:"text/plain"});
                    const stat = await api.ContainerFS.stat(path);
                    if (stat.path !== {{pathLiteral}}) throw Error("Unexpected session filename");
                    const file = await api.ContainerFS.open(path, ["read","write"]);
                    await api.Assets.write(file, await api.Text.encode("CODE_MODE_CODEC_NOISE"));
                    await api.ContainerFS.close(file);
                    const memory = await api.Storage.getLibraryAssetURL("memory", {});
                    {
                        await using read = await api.Library.read(memory);
                        (await Selector.where(Selector.key().eq("missing")).select(read.tables.notes).result())[0];
                        await read.finish();
                    }
                    {
                        await using write = await api.Library.modify(memory);
                        await Transform.insert({content:"PRIVATE_RECORD_SECRET"}, "trace-private").apply(write.tables["notes"]);
                        await api.Storage.getContainerAssetURL("session", {});
                        await write.finish();
                    }
                    try {
                        await using write = await api.Library.modify(memory);
                        await Transform.insert({value:"PRIVATE_RECORD_SECRET"}, "must-rollback").apply(write.tables["notes"]);
                        await write.finish();
                    } catch {}
                    const found = await api.Ripgrep.search({asset:memory, pattern:"PRIVATE_SEARCH_PATTERN", limit:1});
                    console.log("CODE_MODE_CONSOLE_NOISE");
                    return {total: found.total, root: typeof container};
                    """ });
                var next = await NextModel(engine, scripts, events.Add);
                StringAssert.Contains(ResponseText(next), "\"total\"");
                Reply(engine, next, "Done.");
                await Until(engine, "completed", scripts, events.Add);
            }

            var starts = events.Where(item => item.GetString("kind") == "tool_start").ToArray();
            var ends = events.Where(item => item.GetString("kind") == "tool_end").ToArray();
            string[] names = ["exec", "getFile", "stat", "open", "close", "getLibraryAssetURL", "read", "openWrite", "search"];
            foreach (var name in names)
            {
                var start = starts.Single(item => item.GetString("name") == name);
                var end = ends.Single(item => item.GetString("name") == name);
                Assert.AreEqual(start.GetString("block"), end.GetString("block"), name);
                Assert.IsTrue(WorkspaceIds.IsValid(start.GetString("block")), name);
                if (name is "getFile" or "stat")
                {
                    Assert.AreEqual("{}", start.GetString("arguments"), name);
                    Assert.AreEqual("""{"status":"completed"}""", end.GetString("text"), name);
                }
            }
            foreach (var hidden in new[] { "encode", "decode", "pull", "writeChunk", "writeCommit", "writeStart" })
                Assert.IsFalse(starts.Any(item => item.GetString("name") == hidden), hidden);
            Assert.AreEqual(starts.Length, ends.Length);
            Assert.IsTrue(starts.All(item => ends.Any(end => end.GetString("block") == item.GetString("block"))));
            Assert.HasCount(2, starts.Where(item => item.GetString("name") == "getContainerAssetURL"));
            CollectionAssert.AreEquivalent(new[] { "completed", "failed" }, ends.Where(item => item.GetString("name") == "modify")
                .Select(item => JsonValues.ParseObject(item.GetString("text")).GetString("status")).ToArray());
            foreach (var item in starts.Concat(ends))
            {
                Assert.IsFalse(item.ContainsKey(ToolTrace.Source));
                Assert.IsFalse(item.ContainsKey(ToolTrace.ResultPlain));
                Assert.IsFalse(item.ContainsKey(ToolPresentation.ReferenceKey(ToolPresentation.Arguments)));
                Assert.IsFalse(item.ContainsKey(ToolPresentation.ReferenceKey(ToolPresentation.Result)));
                Assert.IsFalse(item.ContainsKey("_measurement"));
                Assert.IsFalse(item.ToJsonString().Contains("PRIVATE_RECORD_SECRET", StringComparison.Ordinal));
                Assert.IsFalse(item.ToJsonString().Contains("PRIVATE_SEARCH_PATTERN", StringComparison.Ordinal));
                Assert.IsFalse(item.ToJsonString().Contains("CODE_MODE_CONSOLE_NOISE", StringComparison.Ordinal));
                Assert.IsFalse(item.ToJsonString().Contains(fixturePath, StringComparison.Ordinal));
            }

            await using (var reopened = new Engine(root))
            using (var scripts = new PluginScripts())
            {
                Configure(reopened);
                reopened.Dispatch(new() { ["op"] = "open_preset", ["preset"] = preset });
                var opened = await Until(reopened, "preset_opened", scripts);
                var blocks = opened.GetArray("blocks").OfType<JsonObject>().ToArray();
                foreach (var name in names)
                {
                    var block = blocks.Single(item => item.GetString("tool") == name);
                    Assert.IsFalse(block.GetBoolean("running"), name);
                    Assert.IsFalse(block.ContainsKey(ToolTrace.Source), name);
                    Assert.IsFalse(block.ToJsonString().Contains("PRIVATE_RECORD_SECRET", StringComparison.Ordinal));
                    Assert.IsFalse(block.ToJsonString().Contains(fixturePath, StringComparison.Ordinal));
                }
                CollectionAssert.AreEquivalent(new[] { "completed", "failed" }, blocks.Where(item => item.GetString("tool") == "modify")
                    .Select(item => JsonValues.ParseObject(item.GetString("result")).GetString("status")).ToArray());
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static string ResponseText(JsonObject request)
    {
        var body = JsonValues.ParseObject(request.GetString("body"));
        return body.GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content");
    }

    [TestMethod]
    public async Task RepeatedModelToolCallIdsStillProduceDistinctTraceBlocks()
    {
        var events = new List<JsonObject>();
        var attempts = 0;
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            var arguments = JsonValues.Serialize(new JsonObject { ["names"] = new JsonArray(FixtureSkillUrl("Fixture")) });
            var delta = ++attempts <= 2
                ? new JsonObject { ["tool_calls"] = new JsonArray(new JsonObject { ["index"] = 0, ["id"] = "call_1",
                    ["function"] = new JsonObject { ["name"] = AgentSkill.Turn.Activate, ["arguments"] = arguments } }) }
                : new JsonObject { ["content"] = "Done." };
            var reply = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(reply) + "\n\n", ["done"] = true });
        });
        var skill = new AgentSkill("Fixture", "Fixture.", new JsonArray(Tools.Define("step", "Step.")),
            (_, _, _) => Task.FromResult<JsonNode?>(null), Required: true);
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai",
            ProviderEndpoint.Parse("http://fixture.invalid/v1")!, "", "fixture"));
        using var session = TestAgentSession.Open("temporary", ":memory:", model, events.Add, () => [skill]);
        Assert.AreEqual("Done.", (await session.Run("Instructions.", "Start.", CancellationToken.None)).GetString("content"));
        var starts = events.Where(item => item.GetString("kind") == "tool_start" &&
            item.GetString("name") == AgentSkill.Turn.Activate).ToArray();
        Assert.HasCount(2, starts);
        Assert.AreNotEqual(starts[0].GetString("block"), starts[1].GetString("block"));
        Assert.IsTrue(starts.All(item => WorkspaceIds.IsValid(item.GetString("block"))));
        Assert.IsTrue(starts.All(item => item.GetString("block") != "call_1"));
        Assert.IsTrue(starts.All(item => events.Any(end => end.GetString("kind") == "tool_end" &&
            end.GetString("block") == item.GetString("block"))));
    }

    [TestMethod]
    public void WorkerTracesStayInPresetActivityForEveryDelegatingRole()
    {
        var legacy = new JsonObject { ["id"] = "legacy", ["agent"] = "PluginAgent", ["plugin_run"] = "run",
            ["plugin_agent"] = "worker", ["plugin_status"] = "finished" };
        Assert.AreEqual("preset", TranscriptProjection.TranscriptPane(legacy));
        Assert.AreEqual("plugin:worker", TranscriptProjection.Subagent(legacy));
        foreach (var parent in new[] { "ChatAgent", "EnvAgent", "PresetAgent" })
        {
            var block = new JsonObject { ["id"] = "worker-tool", ["agent"] = "TemporaryAgent", ["tool"] = "search",
                ["plugin_run"] = "run", ["plugin_agent"] = "worker", ["parent_agent"] = parent };
            Assert.AreEqual("preset", TranscriptProjection.TranscriptPane(block), parent);
            Assert.AreEqual("plugin:worker", TranscriptProjection.Subagent(block), parent);
        }
    }

    [TestMethod]
    public void ReplayKeepsAnEndWithoutStartAndDoesNotReopenItWhenStartArrivesLate()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var journal = new RunTraceJournal(Path.Combine(root.FullName, RunTraceJournal.FileName), root.FullName);
            var blocks = new JsonArray();
            var indexed = new Dictionary<string, JsonObject>();
            var block = WorkspaceIds.New();
            foreach (var kind in new[] { "tool_end", "tool_start" })
            {
                Assert.IsTrue(TranscriptTrace.Record(new()
                {
                    ["kind"] = kind, ["block"] = block, ["agent"] = "PresetAgent", ["name"] = "read",
                    [kind == "tool_end" ? "text" : "arguments"] = "{}"
                }, indexed, blocks, journal));
            }
            for (var attempt = 0; attempt < 2; attempt++)
            {
                journal.Restore(blocks);
                Assert.HasCount(1, blocks);
                Assert.IsFalse(blocks[0].GetBoolean("running"));
                Assert.AreEqual("{}", blocks[0].GetString("result"));
                if (attempt == 0) blocks = new JsonArray();
            }
        }
        finally { root.Delete(true); }
    }
}
