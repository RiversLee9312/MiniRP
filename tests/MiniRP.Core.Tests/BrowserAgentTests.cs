using System.Text.Json.Nodes;
using MiniRP.Core;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class BrowserAgentTests
{
    [TestMethod]
    public void BrowserContractsDistinguishMissingFieldsFromMalformedInputAndKeepTraceAliases()
    {
        Assert.IsNull(BrowserSkill.MethodBrowserWait.ReadInput(new()).Seconds);
        Assert.AreEqual(3, BrowserSkill.MethodBrowserWait.ReadInput(new() { ["seconds"] = 3 }).Seconds);
        Assert.ThrowsExactly<ToolFailure>(() => BrowserSkill.MethodBrowserWait.ReadInput(new() { ["seconds"] = 1.5 }));
        Assert.ThrowsExactly<ToolFailure>(() => BrowserSkill.MethodBrowserClick.ReadInput(new()));
        Assert.ThrowsExactly<ToolFailure>(() => BrowserSkill.MethodBrowserType.ReadInput(
            new() { ["ref"] = "a", ["text"] = "abc", ["submit"] = 1 }));
        Assert.AreEqual(false, BrowserSkill.MethodBrowserType.ReadInput(
            new() { ["ref"] = "a", ["text"] = "abc", ["submit"] = false }).Submit);
        Assert.ThrowsExactly<ToolFailure>(() => BrowserSearchWorkflowSkill.MethodFinishSearch.ReadInput(
            new() { ["results"] = new JsonArray(new JsonObject { ["url"] = "https://example.com" }) }));
        Assert.ThrowsExactly<ToolFailure>(() => BrowserFetchWorkflowSkill.MethodFinishFetch.ReadInput(
            new() { ["content_key"] = "legacy" }));
        Assert.IsNull(SearchWorkflowSkill.MethodSubmitSearchResults.ReadInput(new()).Refs);
        Assert.IsEmpty(SearchWorkflowSkill.MethodSubmitSearchResults.ReadInput(new() { ["refs"] = new JsonArray() }).Refs!);
        Assert.ThrowsExactly<ToolFailure>(() => SearchWorkflowSkill.MethodSubmitSearchResults.ReadInput(
            new() { ["refs"] = new JsonArray(1) }));
        foreach (var (legacy, current) in new[] { ("capture_page", "capturePage"), ("finish_search", "finishSearch"),
            ("submit_page", "submitPage"), ("browser_navigate", "browserNavigate") })
        {
            Assert.AreEqual(current, BuiltInSkillIds.Tool(legacy));
            Assert.IsNotNull(BuiltInToolCards.Title(legacy, "zh-Hans"));
            Assert.AreEqual(BuiltInToolCards.Title(current, "en"), BuiltInToolCards.Title(legacy, "en"));
        }
    }

    [TestMethod]
    public async Task BrowserAgentCanPreciselyEditMarkdownAndReturnFullBody()
    {
        var round = 0;
        var content = "Navigation\n" + new string('x', 170000) + "END";
        using var scripts = new MiniRP.Desktop.PluginScripts();
        HostPort? port = null;
        port = new(request =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, request)) return;
            if (request.GetString("kind") == "cancel_io")
            {
                return;
            }

            if (request.GetString("kind") == "browser_request")
            {
                var capture = request.GetString("tool") == "capture_page";
                port!.Reply(new()
                {
                    ["id"] = request.GetString("id"),
                    ["result"] = capture
                    ? new JsonObject { ["title"] = "Page", ["url"] = WebUrl.Parse("https://example.com")!.ToJson(), ["content"] = content }
                    : new JsonObject { ["snapshot"] = "page" }
                });
                return;
            }
            var (name, args) = round++ switch
            {
                0 => ("browserNavigate", new JsonObject { ["url"] = WebUrl.Parse("https://example.com")!.ToJson() }),
                1 => ("capturePage", new JsonObject()),
                2 => ("exec", new JsonObject { ["code"] = "const u=await api.Storage.getLibrary('memory'); await using d=await api.Library.transform(u); const x=await d.get('notes','page/markdown'); x.content=x.content.replace('Navigation\\n',''); await d.put('notes',x,'page/markdown'); await d.finish();" }),
                _ => ("finishFetch", new JsonObject { ["contentKey"] = "page/markdown", ["summary"] = "Summary", ["complete"] = true })
            };
            var call = ExtensionTestFixtures.CodeCall(name, args, JsonValues.ParseObject(request.GetString("body")));
            var message = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["tool_calls"] = new JsonArray(call) } }) };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["data"] = "data: " + JsonValues.Serialize(message) + "\n\n", ["done"] = true });
        });
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "test", "model"));
        var root = Path.Combine(Path.GetTempPath(), "minirp-fetch-" + Guid.NewGuid().ToString("N"));
        var fetch = new BrowserAgent(port, job => TestAgentSession.Open("fetch",
            Path.Combine(root, "fetch", job + ".sqlite"), model, _ => { }));
        var page = await fetch.Fetch("https://example.com", CancellationToken.None);
        Assert.AreEqual("https://example.com/", SkillUrlValue.Read(page["url"], "web"));
        Assert.AreEqual(170003, page.GetString("content").Length);
        Assert.IsTrue(page.GetString("content").EndsWith("END", StringComparison.Ordinal));
        Assert.AreEqual("Summary", page.GetString("summary"));
        Assert.AreEqual(4, round);
    }
}
