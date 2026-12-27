using System.Text.Json.Nodes;
using MiniRP.Desktop;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class OpenUiStreamTests
{
    [TestMethod]
    public void StreamsLongProgramAcrossCompleteDeltaFragments()
    {
        var events = new List<JsonObject>();
        var stream = new OpenUiStream("ChatAgent", "prose", events.Add);
        var program = "root = Col([Text(\"" + string.Concat(Enumerable.Repeat("长文本😀", 20000)) + "\")])\n";
        Assert.IsGreaterThan(64 * 1024, program.Length);
        stream.Append("Before\n```openui-lang collapsed\n");
        foreach (var chunk in Chunks(program, 7000)) stream.Append(chunk);
        stream.Append("```\nAfter");
        stream.Finish(false);

        var deltas = events.Where(item => item.GetString("kind") == "open_ui_delta").ToArray();
        Assert.IsGreaterThan(1, deltas.Length);
        Assert.AreEqual(program, string.Concat(deltas.Select(item => item.GetString("text"))));
        Assert.IsTrue(deltas[0].GetBoolean("open_ui_collapsed"));
        Assert.IsFalse(deltas.Skip(1).Any(item => item.ContainsKey("open_ui_collapsed")));
        var ends = events.Where(item => item.GetString("kind") == "open_ui_end").ToArray();
        Assert.HasCount(1, ends);
        Assert.AreEqual(deltas[0].GetString("block"), ends[0].GetString("block"));
        Assert.IsFalse(ends[0].GetBoolean("interrupted"));
        var prose = string.Concat(events.Where(item => item.GetString("kind") == "delta")
            .Select(item => item.GetString("text")));
        StringAssert.Contains(prose, "Before\n");
        StringAssert.EndsWith(prose, "After");
    }

    [TestMethod]
    public void InterruptedStreamMarksSurfaceInterruptedAndStopsStreaming()
    {
        var events = new List<JsonObject>();
        var stream = new OpenUiStream("ChatAgent", "prose", events.Add);
        stream.Append("```openui-lang\nroot = Text(\"partial");
        stream.Finish(true);

        var delta = events.Single(item => item.GetString("kind") == "open_ui_delta");
        var end = events.Single(item => item.GetString("kind") == "open_ui_end");
        Assert.AreEqual("root = Text(\"partial", delta.GetString("text"));
        Assert.AreEqual(delta.GetString("block"), end.GetString("block"));
        Assert.IsTrue(end.GetBoolean("interrupted"));
    }

    [TestMethod]
    public async Task EngineStreamsLongOpenUiProgramWithoutSilentTruncation()
    {
        var root = NewRoot();
        try
        {
            await using var engine = new Engine(root);
            using var scripts = new PluginScripts();
            var request = await StartOpenUiReply(engine, scripts);
            var program = "root = Col([Text(\"" + string.Concat(Enumerable.Repeat("长文本😀", 20000)) + "\")])\n";
            var content = "Before\n```openui-lang collapsed\n" + program + "```\nAfter";
            var events = new List<JsonObject>();
            var offset = 0;
            while (offset < content.Length)
            {
                var length = Math.Min(8192, content.Length - offset);
                if (offset + length < content.Length && char.IsHighSurrogate(content[offset + length - 1])) length--;
                ReplyDelta(engine, request, new() { ["content"] = content.Substring(offset, length) },
                    offset + length == content.Length);
                offset += length;
            }
            await Until(engine, "completed", scripts, events.Add);

            var deltas = events.Where(item => item.GetString("kind") == "open_ui_delta").ToArray();
            Assert.IsGreaterThan(1, deltas.Length);
            Assert.AreEqual(program, string.Concat(deltas.Select(item => item.GetString("text"))));
            Assert.IsTrue(deltas[0].GetBoolean("open_ui_collapsed"));
            var end = events.Single(item => item.GetString("kind") == "open_ui_end");
            Assert.IsFalse(end.GetBoolean("interrupted"));
            var surface = engine.Workspace.Chat.GetArray("blocks").Single(block => block.GetString("open_ui").Length > 0);
            Assert.AreEqual(program, surface.GetString("open_ui"));
            Assert.IsTrue(surface.GetBoolean("open_ui_collapsed"));
            Assert.IsFalse(surface.GetBoolean(RunTraceJournal.Streaming));
            var prose = engine.Workspace.Chat.GetArray("blocks")
                .Where(block => block.GetString("content").Length > 0).Select(block => block.GetString("content")).ToArray();
            Assert.IsTrue(prose.Any(text => text.Contains("Before", StringComparison.Ordinal)));
            Assert.IsTrue(prose.Any(text => text.Contains("After", StringComparison.Ordinal)));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task TruncatedModelReplyFailsExplicitlyAndLeavesUiConsistent()
    {
        var root = NewRoot();
        try
        {
            await using var engine = new Engine(root);
            using var scripts = new PluginScripts();
            var request = await StartOpenUiReply(engine, scripts);
            var partial = "root = Col([Text(\"" + new string('x', 1000);
            var events = new List<JsonObject>();
            ReplyDelta(engine, request, new() { ["content"] = "Intro\n```openui-lang\n" + partial }, false);
            ReplyDelta(engine, request, new() { ["content"] = "unfinished tail" }, true, "length");
            var failure = await Until(engine, "error", scripts, events.Add);
            StringAssert.Contains(failure.GetString("message"), "finish_reason=length");

            var delta = events.Single(item => item.GetString("kind") == "open_ui_delta");
            Assert.AreEqual(partial, delta.GetString("text"));
            var end = events.Single(item => item.GetString("kind") == "open_ui_end");
            Assert.AreEqual(delta.GetString("block"), end.GetString("block"));
            Assert.IsTrue(end.GetBoolean("interrupted"));
            Assert.IsTrue(events.IndexOf(delta) < events.IndexOf(end));
            var surface = engine.Workspace.Chat.GetArray("blocks").Single(block => block.GetString("open_ui").Length > 0);
            Assert.AreEqual(partial, surface.GetString("open_ui"));
            Assert.IsTrue(surface.GetBoolean("interrupted"));
            Assert.IsFalse(surface.GetBoolean(RunTraceJournal.Streaming));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static IEnumerable<string> Chunks(string text, int size)
    {
        for (var offset = 0; offset < text.Length;)
        {
            var length = Math.Min(size, text.Length - offset);
            if (offset + length < text.Length && char.IsHighSurrogate(text[offset + length - 1])) length--;
            yield return text.Substring(offset, length);
            offset += length;
        }
    }

    private static async Task<JsonObject> StartOpenUiReply(Engine engine, PluginScripts scripts)
    {
        engine.Dispatch(new()
        {
            ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = WebUrl.Parse("http://fixture.invalid/v1")!.ToJson(), ["model"] = "fixture" },
            ["settings"] = new JsonObject { ["android_open_ui"] = "Use the OpenUI test catalog." }
        });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Render a long card" });
        var first = await Until(engine, "http_request");
        ReplyDelta(engine, first, new() { ["tool_calls"] = new JsonArray(
            ExtensionTestFixtures.CodeCall("activateSkill", new() { ["names"] = new JsonArray("OpenUI") })) }, true);
        return await ExtensionTestFixtures.NextModel(engine, scripts);
    }

    private static void ReplyDelta(Engine engine, JsonObject request, JsonObject delta, bool done, string? finishReason = null)
    {
        var choice = new JsonObject { ["delta"] = delta };
        if (finishReason is not null) choice["finish_reason"] = finishReason;
        var chunk = new JsonObject { ["choices"] = new JsonArray(choice) };
        engine.Dispatch(new()
        {
            ["op"] = "io_reply", ["id"] = request.GetString("id"),
            ["data"] = "data: " + JsonValues.Serialize(chunk) + "\n\n", ["done"] = done
        });
    }
}
