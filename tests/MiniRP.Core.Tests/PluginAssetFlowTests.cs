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
public sealed class PluginAssetFlowTests
{
    [TestMethod]
    [DataRow("deepseek")]
    [DataRow("mwmbl")]
    [DataRow("empty-api")]
    [DataRow("browser-cn")]
    [DataRow("browser-us")]
    public async Task BaseSearchCachesTheEditedResultAsset(string source)
    {
        const string url = "https://fixture.invalid/result";
        var configuredSearch = source is "deepseek" or "browser-us";
        var browserFallback = source.StartsWith("browser-", StringComparison.Ordinal);
        await using var engine = new Engine(NewRoot());
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "configure", ["provider"] = new JsonObject
        {
            ["url"] = "http://fixture.invalid/v1", ["model"] = "fixture"
        }, ["settings"] = new JsonObject { ["search_key"] = configuredSearch ? "test" : "",
            ["search_url"] = "http://web.fixture.invalid", ["search_region"] = source == "browser-cn" ? "CN" : "US" } });
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Find the source." });

        static string LastPayload(JsonObject message)
        {
            var text = message.GetString("content");
            if (text.StartsWith("Background tool completed.", StringComparison.Ordinal))
                return JsonValues.ParseObject(text[(text.IndexOf('\n') + 1)..]).GetString("result");
            return message.GetString("role") == "tool" ? text : "";
        }

        static JsonObject LastResult(JsonObject request) => JsonValues.ParseObject(JsonValues.ParseObject(request.GetString("body"))
            .GetArray("messages").OfType<JsonObject>().Select(LastPayload).Last(text => text.Length > 0));

        // Depending on host speed the outer SearchAgent request may report
        // pending while the nested BrowserAgent is still being driven. Keep
        // pumping both and verify the same result on the completion turn.
        var waiting = new Queue<JsonObject>();
        async Task<JsonObject> NextStep(Action<JsonObject>? observe = null)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            while (waiting.Count == 0)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    observe?.Invoke(item);
                    if (item.GetString("kind") != "http_request")
                    {
                        Process(engine, item, scripts, timeout.Token);
                        continue;
                    }
                    var body = item.GetString("body");
                    if (IsBackgroundEnvRequest(item) ||
                        (body.Contains("pending", StringComparison.Ordinal) && body.Contains(AgentRun.HookPrefix, StringComparison.Ordinal) &&
                        JsonValues.ParseObject(body).GetArray("messages").OfType<JsonObject>().Select(LastPayload)
                            .LastOrDefault(t => t.Length > 0) is { } last && last.StartsWith('{') &&
                        JsonValues.ParseObject(last).GetString("status") == "pending"))
                        Reply(engine, item, "");
                    else waiting.Enqueue(item);
                }
                if (waiting.Count == 0) await Task.Delay(8, timeout.Token);
            }
            return waiting.Dequeue();
        }

        var first = await NextStep();
        Assert.IsTrue(Offers(first, "search"));
        Assert.IsFalse(Offers(first, "real_search"));
        ReplyTool(engine, first, "search", new() { ["query"] = "fixture terms" });
        ReplyTool(engine, await NextStep(), "real_search", new() { ["query"] = "fixture terms", ["limit"] = 55, ["browser_fallback"] = browserFallback });
        var request = await NextStep();
        if (configuredSearch)
        {
            Assert.AreEqual("http://web.fixture.invalid/v1/tools/search", request.GetString("url"));
            Assert.AreEqual(50, JsonValues.ParseObject(request.GetString("body")).GetInt32("count"));
            if (browserFallback)
            {
                engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["status"] = 429, ["done"] = true });
                request = await NextStep();
            }
        }
        if (source != "deepseek")
        {
            Assert.AreEqual("https://api.mwmbl.org/api/v2/search/?q=fixture%20terms", request.GetString("url"));
            Assert.AreEqual("GET", request.GetString("method"));
            Assert.IsFalse(request.GetObject("headers").ContainsKey("Authorization"));
        }
        JsonObject Result(string snippetField) => new() { ["results"] = new JsonArray(new JsonObject
            { ["url"] = url, ["title"] = "Fixture result", [snippetField] = "Original snippet" }) };

        engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = request.GetString("id"), ["done"] = true,
            ["data"] = browserFallback || source == "empty-api" ? """{"results":[]}""" : JsonValues.Serialize(Result(configuredSearch ? "snippet" : "content")) });
        if (source == "empty-api")
        {
            var refinement = await NextModel(engine, scripts, item => Assert.AreNotEqual("browser_request", item.GetString("kind")));
            Assert.IsTrue(Offers(refinement, "submit_search_results"));
            Assert.AreEqual(0, LastResult(refinement).GetArray("results").Count);
            return;
        }
        var browserUrls = new List<string>();
        var closedJobs = new HashSet<string>();
        void ObserveBrowser(JsonObject item)
        {
            if (item.GetString("kind") != "browser_request") return;
            var tool = item.GetString("tool");
            if (tool == "browser_navigate") browserUrls.Add(item.GetObject("arguments").GetString("url"));
            if (tool == "browser_close") Assert.IsTrue(closedJobs.Add(item.GetString("job")));
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = item.GetString("id"),
                ["result"] = new JsonObject { ["snapshot"] = "Fixture search results" } });
        }
        string[] engines = source == "browser-cn"
            ? ["https://www.baidu.com/s?wd=", "https://cn.bing.com/search?q="]
            : ["https://www.google.com/search?q=", "https://duckduckgo.com/?q=", "https://www.bing.com/search?q="];
        for (var i = 0; browserFallback && i < engines.Length; i++)
        {
            var fetch = await NextStep(ObserveBrowser);
            StringAssert.Contains(fetch.GetString("body"), engines[i] + "fixture%20terms");
            foreach (var tool in new[] { "search", "open_url", "real_search", "real_fetch", "virtual_search",
                "cache_search_results", "cache_page", "capture_page", "finish_search", "fail_request" })
                Assert.IsTrue(Offers(fetch, tool), tool);
            Assert.IsFalse(Offers(fetch, "finish_fetch"));
            Assert.IsFalse(Offers(fetch, "submit_search_results"));
            if (i == 0)
            {
                ReplyTool(engine, fetch, "real_search", new() { ["query"] = "nested search fixture" });
                var nested = await NextStep(ObserveBrowser);
                if (configuredSearch)
                {
                    StringAssert.EndsWith(nested.GetString("url"), "/v1/tools/search");
                    engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = nested.GetString("id"), ["status"] = 429, ["done"] = true });
                    nested = await NextStep(ObserveBrowser);
                }
                StringAssert.EndsWith(nested.GetString("url"), "?q=nested%20search%20fixture");
                engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = nested.GetString("id"), ["done"] = true,
                    ["data"] = """{"results":[]}""" });
                fetch = await NextStep(ObserveBrowser);
                Assert.AreEqual(0, LastResult(fetch).GetArray("results").Count);
            }
            ReplyTool(engine, fetch, "browser_navigate", new() { ["url"] = engines[i] + "fixture%20terms" });
            var snapshot = await NextStep(ObserveBrowser);
            ReplyTool(engine, snapshot, i == engines.Length - 1 ? "finish_search" : "fail_request",
                i == engines.Length - 1 ? Result("snippet") : new() { ["message"] = "Search page unavailable." });
        }
        var search = await NextStep(ObserveBrowser);
        if (browserFallback)
        {
            CollectionAssert.AreEqual(engines.Select(engineUrl => engineUrl + "fixture%20terms").ToArray(), browserUrls);
            Assert.AreEqual(engines.Length, closedJobs.Count);
        }
        var item = LastResult(search).GetArray("results").Single();
        var asset = item.GetString("asset_url");
        Assert.IsTrue(ResearchAssets.IsUrl(asset));
        ReplyTool(engine, search, "activate_skill", new() { ["name"] = "edit_asset" });
        ReplyTool(engine, await NextStep(), "text_edit", new()
        {
            ["url"] = asset, ["old_string"] = "Original snippet", ["new_string"] = "Edited snippet"
        });
        var cache = await NextStep();
        Assert.AreEqual(1, LastResult(cache).GetInt32("changes"), JsonValues.Serialize(LastResult(cache)));
        ReplyTool(engine, cache, "cache_search_results", new() { ["refs"] = new JsonArray(item.GetString("ref")) });
        ReplyTool(engine, await NextStep(), "virtual_search", new() { ["query"] = "Edited snippet" });
        var submit = await NextStep();
        var recalled = LastResult(submit).GetArray("results").Single();
        Assert.AreEqual(asset, recalled.GetString("asset_url"));
        ReplyTool(engine, submit, "submit_search_results", new() { ["refs"] = new JsonArray(recalled.GetString("ref")) });
        var chat = await NextStep();
        var returned = LastResult(chat);
        Assert.HasCount(1, returned.GetArray("results"), JsonValues.Serialize(returned));
        Assert.AreEqual("Edited snippet", returned.GetArray("results").Single().GetString("snippet"));
        Reply(engine, chat, "Found it.");
        await Until(engine, "completed", scripts);
        Assert.AreEqual(asset, JsonValues.GetText(engine.Workspace.State.GetObject("search_cache").GetArray("fixture terms").Single()));
    }

    [TestMethod]
    public async Task AgentCanReadPrivateAssetReturnedByASkillInItsSession()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = PackService(root, "report", signer,
            "notes_url(): Promise<string[]>", "open", """
            {"id":"report","packageName":"example.report","name":"Report","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"open":"open"}},
             "assets":[{"id":"notes","type":"file","path":"notes.txt","mimeType":"text/plain","accessibility":"private"}],
             "skills":[{"name":"notes","description":"Read notes.","access":{"agents":["chat"]},"assetResults":["notes_url"]}]}
            """, """
            globalThis.handlers = { async open(_, {assets, storage, containerFS: fs}) {
                const file = await fs.getFile(await storage.plugin(), "report", {create:true});
                const url = await fs.open(file, ["read", "write", "ownership"]);
                await assets.write(url, new Uint8Array([111, 107]));
                return [assets.url('notes'), url, url];
            }};
            """,
            source => File.WriteAllText(Path.Combine(source, "notes.txt"), "alpha beta"));
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Read notes." });

        const string url = "minirp://assets/example.report/notes";
        var query = new JsonObject { ["url"] = url, ["pattern"] = "b[a-z]+" };
        var round = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>())
            {
                if (item.GetString("kind") == "completed") return;
                if (item.GetString("kind") != "http_request")
                {
                    Process(engine, item, scripts, timeout.Token);
                    continue;
                }
                var messages = JsonValues.ParseObject(item.GetString("body")).GetArray("messages");
                var result = messages.LastOrDefault(message => message.GetString("role") == "tool").GetString("content");
                switch (round++)
                {
                    case 0: ReplyTool(engine, item, "activate_skill", new() { ["name"] = "view_asset" }); break;
                    case 1: ReplyTool(engine, item, "grep", query); break;
                    case 2:
                        StringAssert.Contains(result, "supplied in this session");
                        ReplyTool(engine, item, "activate_skill", new() { ["name"] = "report-notes" });
                        break;
                    case 3: ReplyTool(engine, item, "notes_url", new()); break;
                    case 4:
                        var urls = JsonNode.Parse(result)!.AsArray();
                        Assert.AreEqual(url, JsonValues.GetText(urls[0]));
                        var snapshot = JsonValues.GetText(urls[1]);
                        Assert.IsTrue(AgentAssetStorage.IsUrl(snapshot));
                        Assert.AreEqual(snapshot, JsonValues.GetText(urls[2]));
                        ReplyTool(engine, item, "grep", new() { ["url"] = snapshot, ["pattern"] = "ok" });
                        break;
                    case 5:
                        Assert.AreEqual("ok", JsonValues.ParseObject(result).GetArray("lines").Single().GetString("text"));
                        ReplyTool(engine, item, "grep", query);
                        break;
                    case 6:
                        var row = JsonValues.ParseObject(result).GetArray("lines").Single();
                        Assert.AreEqual("alpha beta", row.GetString("text"));
                        Assert.AreEqual(7, row.GetInt32("column"));
                        Reply(engine, item, "Notes read.");
                        break;
                    default: Assert.Fail("Unexpected model request."); break;
                }
            }
            await Task.Delay(8, timeout.Token);
        }
    }

    [TestMethod]
    public async Task AssetArgumentsGrantOnlyTheInvocationAndToolsCanReturnTheSameUrl()
    {
        var root = NewRoot();
        using var signer = Certificate();
        const string url = "minirp://assets/minirp.attachments/shared";
        var archive = PackService(root, "asset-probe", signer,
            "echo(args: {input?: {url:string}}): Promise<string>", "echo", """
            {"id":"asset-probe","packageName":"test.assetprobe","name":"Asset fixture","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"echo":"echo"}},
             "skills":[{"name":"forward","description":"Forward a resource.","access":{"agents":["chat"]},"assetResults":["echo"]}]}
            """, """
            let previous;
            globalThis.handlers = { async echo(event, api) {
                const url = event.arguments.input?.url ?? previous;
                const asset = await api.assets.read(url);
                const decoded = await api.text.decode(asset.bytes);
                const encoding = { encoding: "utf-16le" };
                const unicode = await api.text.decode(await api.text.encode(decoded + " 🟢", encoding), encoding);
                if (asset.mimeType !== "text/plain" || unicode !== "fixture 🟢")
                    throw new Error("Incorrect supplied file");
                previous = url;
                return url;
            } };
            """);
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllText(Path.Combine(root, "attachments", "shared"), "fixture");
        File.WriteAllText(Path.Combine(root, "attachments", "outside"), "fixture");
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
        await Until(engine, "plugin", scripts);
        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Forward the file.",
            ["attachments"] = new JsonArray(new JsonObject { ["id"] = "shared", ["name"] = "fixture.txt", ["mime"] = "text/plain" }) });

        async Task<JsonObject> Next() => await NextModel(engine, scripts);
        static string Result(JsonObject request) => JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
            .Last(message => message.GetString("role") == "tool").GetString("content");
        var request = await Next();
        StringAssert.Contains(request.GetString("body"), url);
        ReplyTool(engine, request, "activate_skill", new() { ["name"] = "asset-probe-forward" });
        ReplyTool(engine, await Next(), "echo", new() { ["input"] = new JsonObject { ["url"] = url } });
        request = await Next();
        Assert.AreEqual(url, Result(request));
        ReplyTool(engine, request, "echo", new());
        request = await Next();
        StringAssert.Contains(Result(request), "not supplied to the handler");
        ReplyTool(engine, request, "echo",
            new() { ["input"] = new JsonObject { ["url"] = "minirp://assets/minirp.attachments/outside" } });
        request = await Next();
        StringAssert.Contains(Result(request), "not supplied to the handler");
        Reply(engine, request, "Asset URL round trip verified.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task PluginsExchangeAnAssetThroughTheSameActionUsedByAnAgentTool()
    {
        var root = NewRoot();
        using var signer = Certificate();
        const string action = "minirp://actions/test.routecheck/hooks/execute";
        var archive = PackService(root, "route-check", signer,
            "execute(input: {message?: string}): Promise<string>", "execute", """
            {"id":"route-check","packageName":"test.routecheck","name":"Route check","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"execute":"execute"}},
             "skills":[{"name":"routing","description":"Verify handler permissions.","access":{"agents":["chat"],"plugins":["same-signer"]}}]}
            """, PluginLibraryProbe.Source + """
            globalThis.handlers = {
                async execute(event, api) {
                    if (event.name === "actions.call" && event.arguments?.message) {
                        const data = await api.assets.read(event.arguments.message);
                        const content = await api.text.decode(data.bytes);
                        await fixtureRecord(api, {scope: "preset", key: "action-message", content: `${event.sender}/${content}`});
                    }
                    return event.name;
                }
            };
            """);
        var caller = Pack(root, "route-caller", signer, """
            {"id":"route-caller","packageName":"test.routecaller","name":"Route caller","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"send":"send"}},"hooks":{"plugin.command":"minirp://actions/test.routecaller/hooks/send"},
             "assets":[{"id":"message","type":"file","path":"message.txt","mimeType":"text/plain","accessibility":"public"}]}
            """, """
            globalThis.handlers = { async send(_, api) {
                return await api.actions.stub("minirp://actions/test.routecheck/fixture").execute({message: api.assets.url("message")});
            } };
            """, folder => File.WriteAllText(Path.Combine(folder, "message.txt"), "shared asset"));
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        Configure(engine);
        foreach (var package in new[] { archive, caller })
        {
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = package });
            await Until(engine, "plugin", scripts);
        }
        engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "route-caller" });
        var preset = engine.Workspace.PresetId;
        var stored = new PluginLibraryProbe(root, "test.routecheck", signer, preset);
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            while (true)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>())
                {
                    Assert.IsFalse(item.GetString("kind") is "tool_start" or "tool_end");
                    Process(engine, item, scripts, timeout.Token);
                }
                if (stored.Get("action-message") is { } received)
                {
                    Assert.AreEqual("test.routecaller/shared asset", received);
                    break;
                }
                await Task.Delay(8, timeout.Token);
            }
        }

        await using (var draft = new PluginRuntime(Path.Combine(root, "debug-runtime"), engine.Port, _ => { },
            (_, _, _, _, _) => throw new InvalidOperationException()))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => draft.Debug(archive, Path.Combine(root, "preview"), preset,
                action, new() { ["name"] = "skill.tool" }, timeout.Token));
            var debugging = draft.Debug(archive, Path.Combine(root, "preview"), preset, action, new(), timeout.Token);
            while (!debugging.IsCompleted)
            {
                foreach (var item in engine.Poll().OfType<JsonObject>()) Process(engine, item, scripts, timeout.Token);
                await Task.Delay(8, timeout.Token);
            }
            Assert.AreEqual("actions.invoke", JsonValues.GetText(await debugging));
        }

        engine.Dispatch(new() { ["op"] = "message", ["text"] = "Check the registered routes." });
        JsonNode? Result(JsonObject request) => JsonValues.ParseObject(request.GetString("body")).GetArray("messages")
            .Last(message => message.GetString("role") == "tool");
        ReplyTool(engine, await NextModel(engine, scripts), "activate_skill", new() { ["name"] = "route-check-routing" });
        ReplyTool(engine, await NextModel(engine, scripts), "execute", new());
        var allowed = await NextModel(engine, scripts);
        Assert.AreEqual("actions.call", Result(allowed).GetString("content"));
        Reply(engine, allowed, "Routing verified.");
        await Until(engine, "completed", scripts);
    }

    [TestMethod]
    public async Task SignedPluginsExchangeAssetUrlsAndStreamBytesWithSignerAccess()
    {
        var root = NewRoot();
        using var signer = Certificate();
        using var stranger = Certificate();
        await using var engine = new Engine(root);
        using var scripts = new PluginScripts();
        var source = Pack(root, "publisher", signer, """
            {"id":"publisher","packageName":"test.publisher","name":"Publisher","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"announce":"announce","generate":"generate"},"events":["ready"]},
             "hooks":{"plugin.command":"minirp://actions/test.publisher/hooks/announce"},
             "assets":[
                {"id":"secret","type":"file","path":"large.bin","mimeType":"application/octet-stream","accessibility":"private"},
                {"id":"shared","type":"file","path":"large.bin","mimeType":"application/octet-stream","accessibility":"protected"},
                {"id":"generated","type":"dynamic","handler":"minirp://actions/test.publisher/hooks/generate","mimeType":"application/octet-stream","accessibility":"public"}]}
            """, """
            globalThis.handlers = {
              async announce(_, api) {
                await api.hooks.source("minirp://actions/test.publisher/notices").ready.emit({
                  assets:{secret:api.assets.url("secret"),shared:api.assets.url("shared"),generated:api.assets.url("generated")}});
              },
              generate() {
                let count = 0;
                return new ReadableStream({pull(controller) {
                  if (count === 3) { controller.close(); return; }
                  const source = new Uint8Array(80002);
                  source.fill(++count);
                  controller.enqueue(source.subarray(1, 80001));
                }});
              }
            };
            """, path =>
            {
                ExportHook(path, "ready", "*");
                File.WriteAllBytes(Path.Combine(path, "large.bin"), Enumerable.Repeat((byte)42, 700_007).ToArray());
            });
        await Install(source);
        foreach (var (id, certificate) in new[] { ("peer", signer), ("stranger", stranger) })
        {
            var receiver = PackService(root, id, certificate,
                "consume(input: {assets: {secret: string; shared: string; generated: string}}): Promise<void>", "consume", $$$$"""
                {"id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","name":"Receiver","apiVersion":2,"entry":"index.js",
                 "actions":{"subscriptions":{"minirp://actions/test.publisher/events/ready":{"service":"minirp://actions/test.{{{{id}}}}/fixture","method":"consume"}}},
                 "skills":[{"name":"receiver","description":"Consume shared asset updates.","access":{"plugins":["same-signer"]}}]}
                """, PluginLibraryProbe.Source + """
                globalThis.handlers = {
                  async consume(event, api) {
                    const results = [];
                    for (const url of Object.values(event.arguments.assets)) {
                      try {
                        const source = await api.assets.open(url);
                        const reader = source.body.getReader({mode:"byob"});
                        let length = 0, sum = 0;
                        for (;;) {
                          const {done,value} = await reader.read(new Uint8Array(27001));
                          if (done) break;
                          length += value.byteLength;
                          for (const byte of value) sum += byte;
                        }
                        results.push(length + ":" + sum);
                      } catch (error) {
                        results.push(error.message === "The asset is private to its package or signer."
                          ? "denied" : "error:" + error.message);
                      }
                    }
                    await fixtureRecord(api, {scope:"chat",key:"result",content:results.join("|")});
                  }
                };
                """);
            await Install(receiver);
        }
        engine.Dispatch(new() { ["op"] = "system_message", ["text"] = "Create fixture context" });
        await Until(engine, "system", scripts);
        engine.Dispatch(new() { ["op"] = "plugin_command", ["id"] = "publisher" });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var chat = engine.Workspace.ChatId;
        var peer = new PluginLibraryProbe(root, "test.peer", signer, chat);
        var denied = new PluginLibraryProbe(root, "test.stranger", stranger, chat);
        while (peer.Get("result") is null || denied.Get("result") is null)
        {
            foreach (var item in engine.Poll().OfType<JsonObject>()) Process(engine, item, scripts, deadline.Token);
            await Task.Delay(8, deadline.Token);
        }
        Assert.AreEqual("denied|700007:29400294|240000:480000", peer.Get("result"));
        Assert.AreEqual("denied|denied|240000:480000", denied.Get("result"));
        using (var archive = ZipFile.Open(source, ZipArchiveMode.Update))
        {
            archive.GetEntry("index.js")!.Delete();
            using var writer = new StreamWriter(archive.CreateEntry("index.js").Open());
            writer.Write("globalThis.handlers = {};");
        }
        Assert.ThrowsExactly<CryptographicException>(() => PluginArchive.Verify(source));

        async Task Install(string path)
        {
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = path });
            await Until(engine, "plugin", scripts);
        }
    }
}
