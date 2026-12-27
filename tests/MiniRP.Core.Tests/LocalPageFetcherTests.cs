using System.Text.Json.Nodes;
using MiniRP.Core;
using MiniRP.Protocol;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class LocalPageFetcherTests
{
    [TestMethod]
    public void LegacyBrowserTraceAliasesRemainDisplayable()
    {
        foreach (var (legacy, current) in new[] { ("capture_page", "capturePage"), ("finish_search", "finishSearch"),
            ("submit_page", "submitPage"), ("browser_navigate", "browserNavigate"), ("submit_search_results", "submitSearchResults") })
        {
            Assert.AreEqual(current, BuiltInSkillIds.Tool(legacy));
            Assert.IsNotNull(BuiltInToolCards.Title(legacy, "zh-Hans"));
            Assert.AreEqual(BuiltInToolCards.Title(current, "en"), BuiltInToolCards.Title(legacy, "en"));
        }
        Assert.AreEqual("Search", BuiltInSkillIds.Current("SearchFull"));
        Assert.AreEqual("Search", BuiltInSkillIds.Current("search-full"));
        Assert.AreEqual("Search", BuiltInSkillIds.Current("Search"));
        Assert.AreEqual("search", BuiltInSkillIds.Tool("realSearch"));
        Assert.AreEqual("openUrl", BuiltInSkillIds.Tool("realFetch"));
    }

    [TestMethod]
    public async Task LocalBrowserFetchCapturesFullMarkdownWithoutAModel()
    {
        var content = "Navigation\n" + new string('x', 170000) + "END";
        var requests = new List<JsonObject>();
        HostPort? port = null;
        port = new(request =>
        {
            requests.Add(request);
            if (request.GetString("kind") != "browser_request") return;
            var capture = request.GetString("tool") == "capture_page";
            port!.Reply(new()
            {
                ["id"] = request.GetString("id"),
                ["result"] = capture
                    ? new JsonObject { ["title"] = "Page", ["url"] = WebUrl.Parse("https://example.com/article")!.ToJson(),
                        ["content"] = content, ["frame_errors"] = new JsonArray(), ["completeness"] = "complete",
                        ["readiness"] = new JsonObject { ["stable"] = true, ["timed_out"] = false } }
                    : new JsonObject { ["snapshot"] = "page" }
            });
        });
        var browser = new LocalPageFetcher(port);
        var page = await browser.Fetch("https://example.com/article", CancellationToken.None);
        Assert.AreEqual("https://example.com/article", SkillUrlValue.Read(page["url"], "web"));
        Assert.AreEqual(170014, page.GetString("content").Length);
        Assert.IsTrue(page.GetString("content").EndsWith("END", StringComparison.Ordinal));
        Assert.AreEqual("complete", page.GetString("completeness"));
        var browserEvents = requests.Where(request => request.GetString("kind") == "browser_request").ToArray();
        Assert.IsTrue(requests.All(request => request.GetString("kind") is "browser_request" or "cancel_io"));
        CollectionAssert.AreEqual(new[] { "browser_navigate", "capture_page", "browser_close" },
            browserEvents.Select(request => request.GetString("tool")).ToArray());
        Assert.AreEqual(1, browserEvents.Select(request => request.GetString("job")).Distinct().Count());
    }

    [TestMethod]
    [DataRow("partial")]
    [DataRow("unknown")]
    public async Task LocalBrowserFetchPreservesStructuredIncompleteCaptureStatus(string completeness)
    {
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "browser_request") return;
            var capture = request.GetString("tool") == "capture_page";
            var result = capture
                ? completeness == "partial"
                    ? new JsonObject { ["title"] = "Page", ["url"] = WebUrl.Parse("https://example.com/article")!.ToJson(),
                        ["content"] = "# Main body", ["frame_errors"] = new JsonArray(new JsonObject { ["url"] = "https://other.invalid/frame" }),
                        ["completeness"] = "partial",
                        ["readiness"] = new JsonObject { ["stable"] = true, ["timed_out"] = false } }
                    : new JsonObject { ["title"] = "Page", ["url"] = WebUrl.Parse("https://example.com/article")!.ToJson(),
                        ["content"] = "# Partial shell", ["frame_errors"] = new JsonArray(),
                        ["completeness"] = "unknown",
                        ["readiness"] = new JsonObject { ["stable"] = false, ["timed_out"] = true } }
                : new JsonObject { ["snapshot"] = "page" };
            port!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = result });
        });
        var page = await new LocalPageFetcher(port).Fetch("https://example.com/article", CancellationToken.None);
        Assert.AreEqual(completeness, page.GetString("completeness"));
    }

    [TestMethod]
    public async Task LocalBrowserFetchWithoutReadinessIsNotClaimedComplete()
    {
        HostPort? port = null;
        port = new(request =>
        {
            if (request.GetString("kind") != "browser_request") return;
            var capture = request.GetString("tool") == "capture_page";
            port!.Reply(new()
            {
                ["id"] = request.GetString("id"),
                ["result"] = capture
                    ? new JsonObject { ["title"] = "Page", ["url"] = WebUrl.Parse("https://example.com/article")!.ToJson(),
                        ["content"] = "# Shell", ["frame_errors"] = new JsonArray() }
                    : new JsonObject { ["snapshot"] = "page" }
            });
        });
        var page = await new LocalPageFetcher(port).Fetch("https://example.com/article", CancellationToken.None);
        Assert.AreEqual("unknown", page.GetString("completeness"));
    }
}
