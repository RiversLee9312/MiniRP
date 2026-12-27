using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginToolFinishedHookTests
{
    [TestMethod]
    public async Task ToolFinishedHookGetsCompleteActionValueAndModelGetsOnlyProjectedExecOutput()
    {
        var root = NewRoot();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root);
            Configure(engine);
            var expected = string.Concat(Enumerable.Repeat("界😀ab-", 6000)) + "ACTION-MIDDLE-MARKER-😀" + string.Concat(Enumerable.Repeat("界😀cd-", 6000));
            var report = PackService(root, "report", signer,
                "write(): Promise<string>", "write", """
                {"id":"report","packageName":"test.report","name":"Report","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"write":"write"}},
                 "skills":[{"name":"Reports","description":"Return a complete fixture report.","access":{"agents":["chat"]}}]}
                """, $$"""
                globalThis.handlers = { async write() {
                    return {{JsonValues.Serialize(JsonValue.Create(expected))}};
                } };
                """);
            var allowed = Observer(root, signer, "allowed", true);
            var denied = Observer(root, signer, "denied", false);
            foreach (var archive in new[] { report, allowed, denied })
            {
                engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
                await Until(engine, "plugin", scripts);
            }
            engine.Dispatch(new() { ["op"] = "message", ["text"] = "Run the fixture report." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill",
                new() { ["name"] = "minirp://skills/test.report/Reports" });
            ReplyTool(engine, await NextModel(engine, scripts), CodeMode.Name, new()
            {
                ["code"] = """
                    const client = await api.Skills.open({type:"skill",href:"minirp://skills/test.report/Reports"});
                    const result = await client.write();
                    console.log("CONSOLE-ONLY-MARKER-" + "界😀".repeat(1200));
                    return result;
                    """
            });
            var next = await NextModel(engine, scripts);
            var request = JsonValues.ParseObject(next.GetString("body"));
            var tool = request.GetArray("messages").Last(message => message.GetString("role") == "tool");
            var content = tool.GetString("content");
            Assert.IsFalse(content.Contains("ACTION-MIDDLE-MARKER", StringComparison.Ordinal), content);
            Assert.IsTrue(content.Length < expected.Length, content);
            var projected = JsonValues.ParseObject(content);
            Assert.IsTrue(projected.ContainsKey("assetUrl"), content);
            Assert.IsTrue(projected.ContainsKey("preview"), content);
            Assert.AreEqual(expected.Length, projected.GetInt32("totalChars"));

            var preset = engine.Workspace.PresetId;
            var allowedProbe = new PluginLibraryProbe(root, "test.allowed", signer, preset);
            var deniedProbe = new PluginLibraryProbe(root, "test.denied", signer, preset);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            async Task<JsonArray> Events(PluginLibraryProbe probe)
            {
                while (true)
                {
                    var saved = probe.Get("events");
                    if (saved is not null && JsonNode.Parse(saved) is JsonArray { Count: >= 2 } events) return events;
                    foreach (var item in engine.Poll().OfType<JsonObject>()) Process(engine, item, scripts, timeout.Token);
                    await Task.Delay(8, timeout.Token);
                }
            }
            var authorized = await Events(allowedProbe);
            var unauthorized = await Events(deniedProbe);
            // activateSkill and the nested report Action finish; exec itself has no Hook event.
            Assert.HasCount(2, authorized);
            Assert.HasCount(2, unauthorized);
            var received = authorized.OfType<JsonObject>().Select(item => item.GetString("text"))
                .Where(text => text.Contains("ACTION-MIDDLE-MARKER", StringComparison.Ordinal)).ToArray();
            Assert.HasCount(1, received);
            Assert.AreEqual(expected, received[0]);
            Assert.IsFalse(authorized.OfType<JsonObject>().Any(item =>
                item.GetString("text").Contains("CONSOLE-ONLY-MARKER", StringComparison.Ordinal)));
            foreach (var item in unauthorized.OfType<JsonObject>())
            {
                Assert.AreEqual("tool.finished", item.GetString("name"));
                Assert.IsFalse(item.ContainsKey("text"));
            }
            Assert.IsFalse(deniedProbe.Get("events")!.Contains("ACTION-MIDDLE-MARKER", StringComparison.Ordinal));
            Reply(engine, next, "Report verified.");
            await Until(engine, "completed", scripts);
        }
        finally { Directory.Delete(root, true); }
    }

    private static string Observer(string root, System.Security.Cryptography.X509Certificates.X509Certificate2 signer,
        string id, bool read)
    {
        var permissions = read ? "\"permissions\":[\"harness.read\"]," : "";
        return PackService(root, id, signer, "observe(input: {name: string; text?: string}): Promise<void>", "observe",
            $$$$"""
            {"id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","name":"Observer","apiVersion":2,"entry":"index.js",
             {{{{permissions}}}}
             "actions":{"subscriptions":{
               "minirp://hooks/minirp.app/tool-finished":{
                 "service":"minirp://actions/test.{{{{id}}}}/fixture","method":"observe"}}},
             "skills":[{"name":"Listener","description":"Observe finished tools.","access":{"plugins":["same-signer"]}}]}
            """, PluginLibraryProbe.Source + """
            let events = [];
            globalThis.handlers = { async observe(event, api) {
                events.push(event.arguments);
                await fixtureRecord(api, {scope:"preset",key:"events",content:JSON.stringify(events)});
            } };
            """);
    }
}
