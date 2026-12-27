using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using MiniRP.Core;
using MiniRP.Protocol;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class BrowserTests
{
    [TestMethod]
    public async Task BrowserPreparationWaitsForTheResultAndRemainsCancellable()
    {
        var requests = new Queue<JsonObject>();
        var port = new HostPort(requests.Enqueue);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var args = new JsonObject { ["url"] = WebUrl.Parse("https://example.com")!.ToJson() };
        var browser = port.Browser("first", "browser_navigate", args, deadline.Token);
        var id = requests.Dequeue().GetString("id");
        port.Reply(new() { ["id"] = id, ["preparing"] = true });
        port.Reply(new() { ["id"] = id, ["result"] = new JsonObject { ["snapshot"] = "Fixture page" } });
        Assert.AreEqual("Fixture page", (await browser).GetString("snapshot"));
        Assert.AreEqual("cancel_io", requests.Dequeue().GetString("kind"));

        var waiting = port.Browser("second", "browser_navigate", args, deadline.Token);
        id = requests.Dequeue().GetString("id");
        port.Reply(new() { ["id"] = id, ["preparing"] = true });
        await deadline.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await waiting);
        Assert.AreEqual(id, requests.Dequeue().GetString("id"));
    }

    [TestMethod]
    public async Task BrowserRejectsUntypedNavigationBeforeDispatch()
    {
        var requests = new Queue<JsonObject>();
        var port = new HostPort(requests.Enqueue);
        var args = new JsonObject { ["url"] = "https://example.com/" };
        await Assert.ThrowsAsync<ArgumentException>(() => port.Browser("fixture", "browser_navigate", args, CancellationToken.None));
        Assert.IsEmpty(requests);
        await using var browser = new BrowserHost(TestWorkspace.Root);
        await Assert.ThrowsAsync<ArgumentException>(() => browser.Execute(Request("browser_navigate", args), CancellationToken.None));
    }

    [TestMethod]
    public async Task PlaywrightCapturesFullLongPageWithoutReplacingItWithSummary()
    {
        var root = TestWorkspace.Root;
        if (!File.Exists(Path.Combine(root, "node_modules", "@playwright", "mcp", "cli.js")))
        {
            Assert.Inconclusive("Run npm ci to enable the local browser integration test.");
        }
        using var listener = new HttpListener();
        listener.Prefixes.Add("http://localhost:18089/");
        listener.Start();
        var html = "<html><head><title>Full page</title></head><body><h1>Full article</h1><p>" + string.Concat(Enumerable.Repeat("完整正文 and preserved text. ", 8000)) + "</p><a href='/end'>END_OF_LONG_PAGE</a></body></html>";
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(70));
        var server = Task.Run(async () =>
        {
            while (!source.IsCancellationRequested)
            {
                var request = await listener.GetContextAsync().WaitAsync(source.Token);
                var data = Encoding.UTF8.GetBytes(html);
                request.Response.ContentType = "text/html; charset=utf-8";
                request.Response.ContentLength64 = data.Length;
                await request.Response.OutputStream.WriteAsync(data, source.Token);
                request.Response.Close();
            }
        }, source.Token);
        await using var browser = new BrowserHost(root);
        try
        {
            await browser.Execute(Request("browser_navigate", new()
            {
                ["url"] = WebUrl.Parse("http://localhost:18089/")!.ToJson()
            }), source.Token);
            var result = await browser.Execute(Request("capture_page", new()), source.Token);
            Assert.AreEqual("http://localhost:18089/", WebUrl.Read(result["url"])?.Href);
            Assert.IsGreaterThan(150000, result.GetString("content").Length);
            Assert.IsTrue(result.GetString("content").Contains(@"END\_OF\_LONG\_PAGE", StringComparison.Ordinal), "Full page end marker must survive Markdown conversion.");
            Assert.IsTrue(result.GetString("content").Contains("http://localhost:18089/end", StringComparison.Ordinal), "Relative links must be resolved.");
            Assert.AreEqual("complete", result.GetString("completeness"));
            Assert.IsTrue(result.GetObject("readiness").GetBoolean("stable"));
        }
        finally
        {
            await browser.Execute(Request("browser_close", new()), CancellationToken.None);
            source.Cancel();
            listener.Stop();
            try
            {
                await server;
            }
            catch (Exception error) when (error is OperationCanceledException or HttpListenerException) { }
        }
    }


    [TestMethod]
    public async Task LocalCaptureWaitsForLateHydrationPreservesSameOriginFramesAndReportsIncompleteStatus()
    {
        var root = TestWorkspace.Root;
        if (!File.Exists(Path.Combine(root, "node_modules", "@playwright", "mcp", "cli.js")))
        {
            Assert.Inconclusive("Run npm ci to enable the local browser integration test.");
        }
        var port = FreePort();
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        const string late = """
            <!doctype html><html><head><title>Late hydration</title></head><body><main>
            <h1>Late hydration fixture</h1><div id="app">HYDRATION_SHELL</div>
            <iframe src="/child" title="Same origin child"></iframe></main>
            <script>window.addEventListener('load', () => setTimeout(() => {
              document.getElementById('app').innerHTML = '<p>HYDRATEDBODYMARKER</p>';
            }, 1800));</script></body></html>
            """;
        var cross = """
            <!doctype html><html><head><title>Cross frame</title></head><body><main>
            <h1>Main body marker</h1><iframe src="http://localhost:PORT/child" title="Cross origin child"></iframe>
            </main></body></html>
            """.Replace("PORT", port.ToString());
        const string unstable = """
            <!doctype html><html><head><title>Unstable</title></head><body><main>
            <h1>Unstable fixture</h1><div id="tick">0</div></main>
            <script>let n = 0; setInterval(() => { document.getElementById('tick').textContent = String(++n); }, 150);</script>
            </body></html>
            """;
        const string child = """
            <!doctype html><html><head><title>Child</title></head><body>
            <p>SAMEORIGINFRAMEMARKER</p><p>CROSSORIGINFRAMEMARKER</p></body></html>
            """;
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var server = Task.Run(async () =>
        {
            while (!source.IsCancellationRequested)
            {
                var request = await listener.GetContextAsync().WaitAsync(source.Token);
                var body = request.Request.Url!.AbsolutePath switch
                {
                    "/late" => late,
                    "/cross" => cross,
                    "/child" => child,
                    "/unstable" => unstable,
                    _ => "<html><body>missing</body></html>"
                };
                var data = Encoding.UTF8.GetBytes(body);
                request.Response.ContentType = "text/html; charset=utf-8";
                request.Response.ContentLength64 = data.Length;
                await request.Response.OutputStream.WriteAsync(data, source.Token);
                request.Response.Close();
            }
        }, source.Token);
        await using var browser = new BrowserHost(root);
        var captures = new List<JsonObject>();
        HostPort? host = null;
        host = new HostPort(request =>
        {
            if (request.GetString("kind") != "browser_request") return;
            _ = Task.Run(async () =>
            {
                try
                {
                    var tool = request.GetString("tool");
                    var result = await browser.Execute(new JsonObject
                    {
                        ["job"] = request.GetString("job"),
                        ["tool"] = tool,
                        ["arguments"] = request.GetObject("arguments").DeepClone()
                    }, source.Token);
                    if (tool == "capture_page") lock (captures) captures.Add((JsonObject)result.DeepClone());
                    host!.Reply(new() { ["id"] = request.GetString("id"), ["result"] = result });
                }
                catch (Exception error)
                {
                    host!.Reply(new() { ["id"] = request.GetString("id"), ["error"] = error.Message });
                }
            }, source.Token);
        });
        var fetcher = new LocalPageFetcher(host);
        try
        {
            var hydrated = await fetcher.Fetch($"http://127.0.0.1:{port}/late", source.Token);
            StringAssert.Contains(hydrated.GetString("content"), "HYDRATEDBODYMARKER");
            StringAssert.Contains(hydrated.GetString("content"), "SAMEORIGINFRAMEMARKER");
            Assert.AreEqual("complete", hydrated.GetString("completeness"));

            var missingFrame = await fetcher.Fetch($"http://127.0.0.1:{port}/cross", source.Token);
            StringAssert.Contains(missingFrame.GetString("content"), "Main body marker");
            Assert.AreEqual("partial", missingFrame.GetString("completeness"));

            var unstablePage = await fetcher.Fetch($"http://127.0.0.1:{port}/unstable", source.Token);
            Assert.AreEqual("unknown", unstablePage.GetString("completeness"));

            lock (captures)
            {
                Assert.HasCount(3, captures);
                Assert.IsTrue(captures[0].GetObject("readiness").GetBoolean("stable"));
                Assert.IsFalse(captures[0].GetObject("readiness").GetBoolean("timed_out"));
                Assert.AreEqual("complete", captures[0].GetString("completeness"));
                Assert.IsTrue(captures[1].GetObject("readiness").GetBoolean("stable"));
                Assert.IsFalse(captures[1].GetObject("readiness").GetBoolean("timed_out"));
                Assert.IsNotEmpty(captures[1].GetArray("frame_errors"));
                Assert.AreEqual("partial", captures[1].GetString("completeness"));
                Assert.IsTrue(captures[2].GetObject("readiness").GetBoolean("timed_out"));
                Assert.IsFalse(captures[2].GetObject("readiness").GetBoolean("stable"));
                Assert.AreEqual("unknown", captures[2].GetString("completeness"));
            }
        }
        finally
        {
            source.Cancel();
            listener.Stop();
            try { await server; }
            catch (Exception error) when (error is OperationCanceledException or HttpListenerException or ObjectDisposedException) { }
        }
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static JsonObject Request(string tool, JsonObject arguments) => new()
    {
        ["job"] = "integration",
        ["tool"] = tool,
        ["arguments"] = arguments
    };
}
