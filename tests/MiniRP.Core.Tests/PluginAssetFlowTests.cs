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
        Assert.IsFalse(Offers(first, "realSearch"));
        ReplyTool(engine, first, "search", new() { ["query"] = "fixture terms" });
        ReplyTool(engine, await NextStep(), "realSearch", new() { ["query"] = "fixture terms", ["limit"] = 55, ["browserFallback"] = browserFallback });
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
            Assert.IsTrue(Offers(refinement, "submitSearchResults"));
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
            foreach (var tool in new[] { "search", "openUrl", "realSearch", "realFetch", "capturePage", "finishSearch", "failRequest" })
                Assert.IsTrue(Offers(fetch, tool), tool);
            Assert.IsFalse(Offers(fetch, "finishFetch"));
            Assert.IsFalse(Offers(fetch, "submitSearchResults"));
            if (i == 0)
            {
                ReplyTool(engine, fetch, "realSearch", new() { ["query"] = "nested search fixture" });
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
            ReplyTool(engine, fetch, "browserNavigate", new() { ["url"] = engines[i] + "fixture%20terms" });
            var snapshot = await NextStep(ObserveBrowser);
            ReplyTool(engine, snapshot, i == engines.Length - 1 ? "finishSearch" : "failRequest",
                i == engines.Length - 1 ? Result("snippet") : new() { ["message"] = "Search page unavailable." });
        }
        var search = await NextStep(ObserveBrowser);
        if (browserFallback)
        {
            CollectionAssert.AreEqual(engines.Select(engineUrl => engineUrl + "fixture%20terms").ToArray(), browserUrls);
            Assert.AreEqual(engines.Length, closedJobs.Count);
        }
        var item = LastResult(search).GetArray("results").Single();
        Assert.IsNotNull(item);
        Assert.IsFalse(item.AsObject().ContainsKey("asset_url"));
        var asset = item.GetString("assetUrl");
        Assert.IsTrue(ResearchAssets.IsUrl(asset));
        ReplyTool(engine, search, "activateSkill", new() { ["name"] = "assets" });
        ReplyRipgrep(engine, await NextStep(), "replace", new() { ["asset"] = asset,
            ["edits"] = new JsonArray(new JsonObject { ["find"] = "Original snippet", ["replace"] = "Edited snippet" }) });
        var cache = await NextStep();
        Assert.AreEqual(1, LastResult(cache).GetInt32("changes"), JsonValues.Serialize(LastResult(cache)));
        ReplyTool(engine, cache, "exec", new() { ["code"] = $$"""
            const research = await api.Library.openDB(await api.Storage.getLibrary("research"));
            await research.put("queries", [{ref: "{{item.GetString("ref")}}"}], "fixture terms");
            await research.close();
            """ });
        ReplyTool(engine, await NextStep(), "exec", new() { ["code"] = """
            const db = await api.Library.openDB(await api.Storage.getLibrary("research"));
            return {results:(await db.get("queries", "fixture terms")).filter(r => r.snippet === "Edited snippet")};
            """ });
        var submit = await NextStep();
        var recalled = LastResult(submit).GetArray("results").Single();
        Assert.AreEqual(asset, recalled.GetString("asset_url"));
        ReplyTool(engine, submit, "submitSearchResults", new() { ["refs"] = new JsonArray(recalled.GetString("ref")) });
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
            "notesUrl(): Promise<string[]>", "open", """
            {"id":"report","packageName":"example.report","name":"Report","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"open":"open"}},
             "assets":[{"id":"notes","type":"file","path":"notes.txt","mimeType":"text/plain","accessibility":"private"}],
             "skills":[{"name":"notes","description":"Read notes.","access":{"agents":["chat"]},"assetResults":["notesUrl"]}]}
            """, """
            globalThis.handlers = { async open(_, {Assets: assets, Storage, ContainerFS: fs}) {
                const file = await fs.getFile(await Storage.getContainer("plugin"), "report", {create:true});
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
        var query = new JsonObject { ["asset"] = url, ["pattern"] = "b[a-z]+", ["regex"] = true };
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
                    case 0: ReplyTool(engine, item, "activateSkill", new() { ["name"] = "assets" }); break;
                    case 1: ReplyRipgrep(engine, item, "search", query); break;
                    case 2:
                        StringAssert.Contains(result, "supplied in this session");
                        ReplyTool(engine, item, "activateSkill", new() { ["name"] = "minirp://skills/example.report/notes" });
                        break;
                    case 3: ReplyTool(engine, item, "notesUrl", new()); break;
                    case 4:
                        var urls = JsonNode.Parse(result)!.AsArray();
                        Assert.AreEqual(url, JsonValues.GetText(urls[0]));
                        var snapshot = JsonValues.GetText(urls[1]);
                        Assert.IsTrue(AgentAssetStorage.IsUrl(snapshot));
                        Assert.AreEqual(snapshot, JsonValues.GetText(urls[2]));
                        ReplyRipgrep(engine, item, "search", new() { ["asset"] = snapshot, ["pattern"] = "ok" });
                        break;
                    case 5:
                        Assert.AreEqual("ok", JsonValues.ParseObject(result).GetArray("matches").Single().GetString("match"));
                        ReplyRipgrep(engine, item, "search", query);
                        break;
                    case 6:
                        var row = JsonValues.ParseObject(result).GetArray("matches").Single();
                        Assert.AreEqual("beta", row.GetString("match"));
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
                const asset = await api.Assets.read(url);
                const decoded = await api.Text.decode(asset.bytes);
                const encoding = { encoding: "utf-16le" };
                const unicode = await api.Text.decode(await api.Text.encode(decoded + " 🟢", encoding), encoding);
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
        ReplyTool(engine, request, "activateSkill", new() { ["name"] = "minirp://skills/test.assetprobe/forward" });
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
                        const data = await api.Assets.read(event.arguments.message);
                        const content = await api.Text.decode(data.bytes);
                        await fixtureRecord(api, {scope: "preset", key: "action-message", content: `${(await api.Harness.getCaller()).name}/${content}`});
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
                return await api.Actions.stub("minirp://actions/test.routecheck/fixture").execute({message: api.Assets.url("message")});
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
        ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "minirp://skills/test.routecheck/routing" });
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
                await api.Hooks.source("minirp://actions/test.publisher/notices").ready.emit({
                  assets:{secret:api.Assets.url("secret"),shared:api.Assets.url("shared"),generated:api.Assets.url("generated")}});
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
                {"id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","name":"Receiver","groupId":"{{{{(id == "stranger" ? "test.stranger" : "test.publisher")}}}}","apiVersion":2,"entry":"index.js",
                 "actions":{"subscriptions":{"minirp://actions/test.publisher/events/ready":{"service":"minirp://actions/test.{{{{id}}}}/fixture","method":"consume"}}},
                 "skills":[{"name":"receiver","description":"Consume shared asset updates.","access":{"plugins":["same-signer"]}}]}
                """, PluginLibraryProbe.Source + """
                globalThis.handlers = {
                  async consume(event, api) {
                    const results = [];
                    for (const url of Object.values(event.arguments.assets)) {
                      try {
                        const source = await api.Assets.open(url);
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
                        results.push(error.message === "This asset is restricted to its owner or trusted group."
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
