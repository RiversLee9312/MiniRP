using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

public sealed partial class ConversationFlowTests
{
    [TestMethod]
    public async Task TranscriptExportKeepsOnlyTheSelectedPaneAndRefusesActiveTurns()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        var chat = engine.Workspace.ChatId;
        await Run(engine, new() { ["op"] = "rename", ["name"] = "Transcript fixture" });
        await Run(engine, new() { ["op"] = "message", ["text"] = "第一行\nSecond line" },
            "checkpoint_note", "activate_assets", "fixture_asset", "Chat answer");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "env", ["text"] = "World question" }, "World answer");
        await Run(engine, new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Preset question" }, "Preset answer");

        var normal = await Export("chat");
        Assert.AreEqual("transcript", normal[0].GetString("type"));
        Assert.AreEqual(chat, normal[0].GetString("chat"));
        Assert.AreEqual("第一行\nSecond line", normal[1].GetString("content"));
        Assert.AreEqual("user", normal[1].GetString("role"));
        Assert.IsTrue(normal.Any(row => row.GetString("type") == "tool"));
        Assert.IsFalse(normal.Any(row => row.GetString("content") is "World answer" or "Preset answer"));
        Assert.AreEqual("World answer", (await Export("env")).Last().GetString("content"));
        Assert.AreEqual("Preset answer", (await Export("preset")).Last().GetString("content"));

        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Leave the turn active" });
        await Wait(engine, "generating");
        var blocked = Path.Combine(root, "blocked.jsonl");
        Assert.ThrowsExactly<InvalidOperationException>(() => engine.Dispatch(Request("chat", blocked)));
        Assert.IsFalse(File.Exists(blocked));
        engine.Dispatch(new() { ["op"] = "cancel" });
        await Wait(engine, "cancelled");

        JsonObject Request(string role, string path) => new()
        {
            ["op"] = "archive_export", ["type"] = "transcript", ["agent"] = role,
            ["preset"] = preset, ["chat"] = chat, ["path"] = path,
        };
        async Task<JsonObject[]> Export(string role)
        {
            var path = Path.Combine(root, role + ".jsonl");
            engine.Dispatch(Request(role, path));
            await Wait(engine, "archive_exported");
            return File.ReadAllLines(path).Select(JsonValues.ParseObject).ToArray();
        }
    }

    [TestMethod]
    public async Task QuoteOnlyMessageReachesTheModelAndRestoresTheAttachmentInABranch()
    {
        await using var engine = new Engine(NewRoot());
        Configure(engine);
        var preset = engine.Workspace.PresetId;
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = preset });
        var chat = engine.Workspace.ChatId;
        var quote = new JsonObject
        {
            ["id"] = WorkspaceIds.New(),
            ["kind"] = "quote",
            ["text"] = "第一行\r\nSecond line"
        };
        var turn = await Run(engine, new()
        {
            ["op"] = "message", ["text"] = "", ["attachments"] = new JsonArray(quote.DeepClone())
        }, "Reply to the excerpt");
        var accepted = turn.Single(item => item.GetString("kind") == "user");
        Assert.AreEqual("", accepted.GetString("text"));
        Assert.IsTrue(JsonNode.DeepEquals(quote, accepted.GetArray("attachments").Single()));
        var request = JsonValues.ParseObject(turn.First(item => item.GetString("kind") == "http_request").GetString("body"));
        Assert.AreEqual("Quoted passage (reference):\n> 第一行\n> Second line",
            request.GetArray("messages").Last().GetString("content"));

        var path = Path.Combine(engine.Workspace.Root, "quote-transcript.jsonl");
        engine.Dispatch(new() { ["op"] = "archive_export", ["type"] = "transcript", ["agent"] = "chat",
            ["preset"] = preset, ["chat"] = chat, ["path"] = path });
        await Wait(engine, "archive_exported");
        var exported = File.ReadLines(path).Select(JsonValues.ParseObject).Single(row => row.GetString("role") == "user");
        Assert.IsTrue(JsonNode.DeepEquals(quote, exported.GetArray("attachments").Single()));

        var branch = (await Run(engine, new() { ["op"] = "branch", ["chat"] = chat,
            ["block"] = accepted.GetString("block"), ["mode"] = "edit" })).Single(IsLoaded);
        var draft = branch.GetObject("draft");
        Assert.AreEqual("", draft.GetString("text"));
        Assert.IsTrue(JsonNode.DeepEquals(quote, draft.GetArray("attachments").Single()));
    }

    [TestMethod]
    public async Task GeminiReceivesVideoReferenceWithoutUploadingBytes()
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        Configure(engine, "gemini");
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var attachments = Path.Combine(root, "attachments");
        Directory.CreateDirectory(attachments);
        File.WriteAllBytes(Path.Combine(attachments, "movie"), [1, 2, 3, 4]);
        var result = await Run(engine, new()
        {
            ["op"] = "message",
            ["text"] = "Describe this clip",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = "movie", ["name"] = "clip.mp4", ["mime"] = "video/mp4" })
        }, "Clip reply");
        var outbound = result.First(item => item.GetString("kind") == "http_request");
        Assert.AreEqual("http://fixture.invalid/v1/models/chat-fixture:streamGenerateContent?alt=sse", SkillUrlValue.Read(outbound["url"], "web"));
        var request = JsonValues.ParseObject(outbound.GetString("body"));
        var parts = request.GetArray("contents").Last().GetArray("parts");
        Assert.IsFalse(parts.Any(part => part?["inlineData"] is not null));
        StringAssert.Contains(parts[0].GetString("text"), "minirp://assets/minirp.attachments/movie");
        Assert.IsFalse(JsonValues.Serialize(engine.Workspace.Chat).Contains("AQIDBA==", StringComparison.Ordinal));
        Assert.AreEqual("movie", engine.Workspace.Chat.GetArray("messages")[0].GetArray("attachments")[0].GetString("id"));
    }

    [TestMethod]
    [DataRow("preset")]
    [DataRow("env")]
    [DataRow("chat")]
    public async Task TextOnlyResponsesAgentsReceiveJpegAsAnAssetReference(string agent)
    {
        var root = NewRoot();
        await using var engine = new Engine(root);
        const string endpoint = "https://opencode.ai/inference/go/openai/v1";
        var provider = new JsonObject
        {
            ["url"] = WebUrl.Parse(endpoint)!.ToJson(), ["protocol"] = "responses", ["model"] = "glm-5.3",
            ["input_modalities"] = new JsonArray("text"), ["reasoning_effort"] = "max"
        };
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = provider.DeepClone(),
            ["agents"] = new JsonObject { ["preset"] = provider.DeepClone(),
                ["env"] = provider.DeepClone() } });
        await Run(engine, new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
        var directory = Directory.CreateDirectory(Path.Combine(root, "attachments"));
        var id = WorkspaceIds.New();
        File.WriteAllBytes(Path.Combine(directory.FullName, id), [0xff, 0xd8, 0xff, 0xd9]);
        var events = await Run(engine, new() { ["op"] = "message", ["agent"] = agent, ["text"] = "Read this picture",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = id, ["name"] = "fixture.jpg", ["mime"] = "image/jpeg" }) },
            agent == "chat" ? ["Picture referenced.", "quiet_env"] : ["Picture referenced."]);
        var outbound = events.Single(item => item.GetString("kind") == "http_request" && SkillUrlValue.Read(item["url"], "web") == endpoint + "/responses" &&
            !ExtensionTestFixtures.IsBackgroundEnvRequest(item));
        var body = JsonValues.ParseObject(outbound.GetString("body"));
        var user = body.GetArray("input").Last(item => item.GetString("role") == "user").GetString("content");
        StringAssert.Contains(user, "Read this picture");
        StringAssert.Contains(user, MessageAttachments.AssetPrefix + id);
        StringAssert.Contains(user, "fixture.jpg");
        Assert.IsFalse(outbound.GetString("body").Contains("data:image/", StringComparison.Ordinal));
        if (agent == "chat")
        {
            var notification = events.Single(ExtensionTestFixtures.IsFirstConversationUpdate);
            var environmentBody = notification.GetString("body");
            StringAssert.Contains(environmentBody, "Read this picture");
            Assert.IsFalse(environmentBody.Contains("data:image/", StringComparison.Ordinal));
            Assert.IsFalse(environmentBody.Contains("\"input_image\"", StringComparison.Ordinal));
            Assert.IsFalse(environmentBody.Contains(Convert.ToBase64String([0xff, 0xd8, 0xff, 0xd9]), StringComparison.Ordinal));
        }
        Assert.IsTrue(events.Any(item => item.GetString("kind") == "completed" && item.GetString("text") == "Picture referenced."));
    }
}
