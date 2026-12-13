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
public sealed class PluginAssetPresentationTests
{
    [TestMethod]
    public async Task LongSkillActionOutputStaysInV8UntilExecReturnsIt()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = PackService(root, "report", signer,
            "write(): Promise<{inlineCorrect:boolean,legacyAsset:boolean,output:string}>", "write", """
            {"id":"report","packageName":"test.longreport","name":"Report","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"write":"write"}},
             "skills":[{"name":"reports","description":"Generate reports.","access":{"agents":["chat"]}}]}
            """, """
            globalThis.handlers = { async write(_, api) {
              const boundary = "😀".repeat(8192);
              const inline = await api.actions.publishOutput({text: boundary});
              const published = await api.actions.publishOutput({text: boundary + "\nlegacy line", name: "report.txt"});
              return { inlineCorrect: inline.output === boundary, legacyAsset: typeof published.asset_url === "string",
                output: boundary + "\nfinal report line" };
            } };
            """);
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Generate a report." });
        ReplyTool(engine, await NextModel(engine, scripts), "activate_skill", new() { ["name"] = "report-reports" });
        ReplyTool(engine, await NextModel(engine, scripts), "exec", new()
        {
            ["code"] = """
                const result = await skills["report-reports"].write();
                return { inlineCorrect: result.inlineCorrect, legacyAsset: result.legacyAsset, complete: result.output?.endsWith("\nfinal report line"),
                    wrapped: Object.hasOwn(result, "asset_url") };
                """
        });
        var next = await NextModel(engine, scripts);
        static JsonObject Result(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content"));
        var projected = Result(next);
        Assert.IsTrue(projected.GetBoolean("inlineCorrect"), projected.ToJsonString());
        Assert.IsTrue(projected.GetBoolean("legacyAsset"), projected.ToJsonString());
        Assert.IsTrue(projected.GetBoolean("complete"), projected.ToJsonString());
        Assert.IsFalse(projected.GetBoolean("wrapped"));
        Assert.IsFalse(projected.ContainsKey("asset_url"));
        ReplyTool(engine, next, "exec", new()
        {
            ["code"] = """return (await skills["report-reports"].write()).output;"""
        });
        next = await NextModel(engine, scripts);
        var published = Result(next);
        Assert.IsFalse(published.ContainsKey("output"));
        var url = published.GetString("asset_url");
        Assert.IsTrue(AgentAssetStorage.IsUrl(url));
        ReplyTool(engine, next, "activate_skill", new() { ["name"] = "view_asset" });
        ReplyTool(engine, await NextModel(engine, scripts), "grep", new() { ["url"] = url, ["pattern"] = "final report line" });
        next = await NextModel(engine, scripts);
        Assert.AreEqual(1, Result(next).GetInt32("match_count"), Result(next).ToJsonString());
        ReplyTool(engine, next, "exec", new() { ["code"] = "return { output: '界'.repeat(1048576) };" });
        next = await NextModel(engine, scripts);
        Assert.IsTrue(AgentAssetStorage.IsUrl(Result(next).GetString("asset_url")), "A full shell-sized object must reach the Asset formatter.");
        Reply(engine, next, "Report read.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task PublishedAssetLinksKeepTheirRevisionAndAreScopedToTheReply()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Make a downloadable file." });
        ReplyTool(engine, await NextModel(engine, scripts), "activate_skill", new() { ["name"] = "asset_storage" });
        ReplyTool(engine, await NextModel(engine, scripts), "create_asset", new() { ["name"] = "report.txt", ["text"] = "original" });
        var next = await NextModel(engine, scripts);
        var created = JsonValues.ParseObject(JsonValues.ParseObject(next.GetString("body")).GetArray("messages")
            .Last(message => message.GetString("role") == "tool").GetString("content"));
        var url = created.GetString("url");
        Assert.IsTrue(AgentAssetStorage.IsUrl(url), created.ToJsonString());
        Reply(engine, next, "[Download report](" + url + ")");
        await Until(engine, "completed", scripts);

        var preset = engine.Workspace.PresetId;
        var room = engine.Workspace.ChatId;
        var block = engine.Workspace.Chat.GetArray("blocks").Single(item => item.GetString("content") == "[Download report](" + url + ")");
        var blockId = block.GetString("id");
        async Task CheckDownload()
        {
            engine.Dispatch(new() { ["op"] = "display_asset_open", ["preset"] = preset, ["room"] = room,
                ["block"] = blockId, ["url"] = url });
            var asset = (await Until(engine, "asset_result", scripts)).GetObject("result");
            Assert.AreEqual("report.txt", asset.GetString("name"));
            Assert.AreEqual("text/plain", asset.GetString("mimeType"));
            var handle = asset.GetString("handle");
            engine.Dispatch(new() { ["op"] = "asset_pull", ["handle"] = handle });
            var chunk = (await Until(engine, "asset_result", scripts)).GetObject("result");
            CollectionAssert.AreEqual("original"u8.ToArray(), engine.Port.TakeBinary(chunk.GetString("transfer")));
            engine.Dispatch(new() { ["op"] = "asset_close", ["handle"] = handle });
            await Until(engine, "asset_result", scripts);
        }
        await CheckDownload();

        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Update that file and remove it from the working set." });
        ReplyTool(engine, await NextModel(engine, scripts), "activate_skill", new() { ["name"] = "edit_asset" });
        ReplyTool(engine, await NextModel(engine, scripts), "text_edit", new()
            { ["url"] = url, ["old_string"] = "original", ["new_string"] = "revised" });
        var edited = await NextModel(engine, scripts);
        StringAssert.Contains(edited.GetString("body"), "changes");
        ReplyTool(engine, edited, "delete_asset", new() { ["url"] = url });
        Reply(engine, await NextModel(engine, scripts), "Removed from my files.");
        await Until(engine, "completed", scripts);
        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset, ["id"] = room });
        await Until(engine, "loaded", scripts);
        await CheckDownload();

        engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = preset });
        await Until(engine, "loaded", scripts);
        engine.Dispatch(new() { ["op"] = "display_asset_open", ["preset"] = preset, ["room"] = engine.Workspace.ChatId,
            ["block"] = blockId, ["url"] = url });
        var denied = await Until(engine, "error", scripts);
        StringAssert.Contains(denied.GetString("message"), "unavailable in the displayed reply");
    }

    [TestMethod]
    public async Task PluginAttachmentUsesItsHandlerAndStoresThumbnailWithoutFeedingItToModel()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        using var certificate = Certificate();
        Configure(engine);
        var plugin = Pack(root, "attachment", certificate, """
                {"id":"attachment","packageName":"test.attachment","name":"Attachment fixture","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"convert":"convert","preview":"preview"}},
                 "assets":[{"id":"preview","type":"dynamic","mimeType":"image/png","accessibility":"private","handler":"minirp://actions/test.attachment/hooks/preview"}],
                 "attachments":[{"id":"text","name":"Converted PDF","mimeTypes":["application/pdf"],"handler":"minirp://actions/test.attachment/hooks/convert","thumbnail":"preview"}]}
                """, """
                globalThis.handlers = {
                  async convert(event, api) {
                    const source = await api.attachments.open({id:event.attachment.id});
                    const { value } = await source.body.getReader().read();
                    return {text:"Parsed " + String.fromCharCode(...value)};
                  },
                  preview() { return new Uint8Array([137,80,78,71,13,10,26,10]); }
                };
                """);
        var files = Path.Combine(root, "attachments");
        Directory.CreateDirectory(files);
        File.WriteAllText(Path.Combine(files, "abc"), "ABC");
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = plugin });
        await Until(engine, "plugin", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Read this", ["attachments"] = new JsonArray(new JsonObject
            { ["id"] = "abc", ["name"] = "file.pdf", ["mime"] = "application/pdf", ["plugin"] = "attachment", ["type"] = "text" }) });
        var request = await NextModel(engine, scripts);
        StringAssert.Contains(request.GetString("body"), "minirp://assets/minirp.attachments/abc");
        Assert.IsFalse(request.GetString("body").Contains("Parsed ABC", StringComparison.Ordinal));
        Assert.IsFalse(request.GetString("body").Contains("data:application/pdf;base64", StringComparison.Ordinal));
        Assert.IsFalse(request.GetString("body").Contains("thumbnail_url", StringComparison.Ordinal));
        ReplyTool(engine, request, "activate_skill", new() { ["name"] = "view_asset" });
        ReplyTool(engine, await NextModel(engine, scripts), "grep",
            new() { ["url"] = "minirp://assets/minirp.attachments/abc", ["pattern"] = "^Parsed" });
        var converted = await NextModel(engine, scripts);
        StringAssert.Contains(converted.GetString("body"), "Parsed ABC");
        var attachment = engine.Workspace.Chat.GetArray("blocks").First().GetArray("attachments").First();
        Assert.AreEqual("minirp://assets/test.attachment/preview?attachment=abc", attachment.GetString("thumbnail_url"));
        Assert.IsFalse(attachment!.AsObject().ContainsKey("thumbnail"));
        engine.Dispatch(new() { ["op"] = "asset_open", ["url"] = attachment.GetString("thumbnail_url"), ["attachment"] = attachment.DeepClone() });
        var stream = (await Until(engine, "asset_result", scripts)).GetObject("result").GetString("handle");
        engine.Dispatch(new() { ["op"] = "asset_pull", ["handle"] = stream });
        var chunk = (await Until(engine, "asset_result", scripts)).GetObject("result").GetString("transfer");
        CollectionAssert.AreEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, engine.Port.TakeBinary(chunk));
        engine.Dispatch(new() { ["op"] = "asset_close", ["handle"] = stream });
        Reply(engine, converted, "Converted text read.");
    }

    [TestMethod]
    public async Task OpenUiStreamsSeparatelyAndActionsContinueWithStructuredUserData()
    {
        await using var engine = new Engine(NewRoot());
        engine.Dispatch(new() { ["op"] = "configure",
            ["provider"] = new JsonObject { ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture" },
            ["settings"] = new JsonObject { ["android_open_ui"] = "Use the OpenUI test catalog." } });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Make a calculator" });
        var first = await Until(engine, "http_request");
        StringAssert.Contains(first.GetString("body"), "interactive-ui");
        using var scripts = new PluginScripts();
        var tool = CodeCall("activate_skill", new() { ["names"] = new JsonArray("interactive-ui") });
        ReplyDelta(first, new() { ["tool_calls"] = new JsonArray(tool) }, done: true);
        var second = await NextModel(engine, scripts);
        Assert.IsFalse(second.GetString("body").Contains("OpenUI test catalog", StringComparison.Ordinal));
        ReplyDelta(second, new() { ["tool_calls"] = new JsonArray(CodeCall("exec", new() { ["code"] = """
            const {documentation: url} = await inspect_skill("interactive-ui");
            const {results} = await skills.library.transaction({url,store:"documentation",operations:[{op:"get",key:"root"}]});
            return results[0].instructions;
            """ })) }, done: true);
        second = await NextModel(engine, scripts);
        StringAssert.Contains(second.GetString("body"), "OpenUI test catalog");

        ReplyDelta(second, new() { ["content"] = "Before\n````markdown\n```openui-lang\nliteral\n```\n````\n``" });
        ReplyDelta(second, new() { ["content"] = "`openui-lang collapsed\nroot = Col([title])\n" });
        var fragment = await Until(engine, "open_ui_delta");
        Assert.AreEqual("root = Col([title])\n", fragment.GetString("text"));
        ReplyDelta(second, new() { ["content"] = "title = Title(\"Estimate\")\n``" });
        ReplyDelta(second, new() { ["content"] = "`\nBetween\n```openui-lang\nroot = Col([])\n```\nAfter" }, done: true);
        await Until(engine, "completed");

        var blocks = engine.Workspace.Chat.GetArray("blocks");
        var surfaces = blocks.Where(block => block.GetString("open_ui").Length > 0).ToArray();
        Assert.AreEqual(2, surfaces.Length);
        var surface = surfaces[0];
        Assert.IsFalse(surfaces[1].GetBoolean("open_ui_collapsed"));
        Assert.IsTrue(surface.GetBoolean("open_ui_collapsed"));
        Assert.AreEqual("root = Col([title])\ntitle = Title(\"Estimate\")\n", surface.GetString("open_ui"));
        StringAssert.Contains(blocks.First(block => block.GetString("content").StartsWith("Before")).GetString("content"),
            "```openui-lang\nliteral");
        Assert.IsTrue(blocks.Any(block => block.GetString("content") == "After"));
        engine.Dispatch(new() { ["op"] = "message", ["chat"] = engine.Workspace.ChatId,
            ["text"] = "Use my estimate",
            ["open_ui_action"] = new JsonObject { ["block"] = fragment.GetString("block"),
                ["data"] = new JsonObject { ["days"] = 3 } } });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        JsonObject? followUp = null;
        while (followUp is null)
        {
            var events = engine.Poll().OfType<JsonObject>().ToArray();
            foreach (var item in events)
            {
                if (item.GetString("kind") == "error") Assert.Fail(item.GetString("message"));
                if (item.GetString("kind") == "http_request" && item.GetString("body").Contains("Use my estimate"))
                    followUp = item;
            }
            if (followUp is null) await Task.Delay(8, deadline.Token);
        }
        var message = JsonValues.ParseObject(followUp.GetString("body")).GetArray("messages").Last();
        Assert.AreEqual("user", message.GetString("role"));
        StringAssert.Contains(message.GetString("content"), "\"days\":3");
        Assert.IsTrue(engine.Workspace.Chat.GetArray("blocks").Any(block => block.GetString("content") == "Use my estimate"));
        Reply(engine, followUp, "Confirmed");
        await Until(engine, "completed");

        void ReplyDelta(JsonObject request, JsonObject delta, bool done = false)
        {
            var chunk = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"),
                ["data"] = "data: " + JsonValues.Serialize(chunk) + "\n\n", ["done"] = done });
        }
    }
}
