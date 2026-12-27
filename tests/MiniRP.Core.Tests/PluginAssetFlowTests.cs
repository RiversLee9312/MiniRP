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
    public async Task SearchSkillResultIsHostCachedAndCannotBeEditedByTheAgent()
    {
        const string url = "https://fixture.invalid/result";
        var requests = new List<JsonObject>();
        HostPort? port = null;
        port = new HostPort(request =>
        {
            if (request.GetString("kind") != "http_request") return;
            requests.Add(request);
            port!.Reply(new() { ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = """{"results":[{"url":"https://fixture.invalid/result","title":"Fixture result","snippet":"Original snippet"}]}""" });
        });
        var root = NewRoot();
        var workspace = new Workspace(root);
        workspace.Select(workspace.InitialPreset().Id, null);
        var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
        using var session = TestAgentSession.Open("chat", Path.Combine(root, "search.sqlite"), model, _ => { });
        var source = new PageSource(port, new LocalPageFetcher(port), () => new JsonObject
        {
            ["search_key"] = "fixture", ["search_url"] = WebUrl.Parse("http://research.fixture.invalid")!.ToJson()
        });
        var turn = new SearchTurn("search", "fixture terms", workspace, session);
        var result = await turn.SearchAsync(source, "fixture terms", 8, default);
        var item = result.GetArray("results").Single();
        var asset = AssetUrlValue.Read(item["assetUrl"]);
        Assert.IsTrue(ResearchAssets.IsUrl(asset));
        Assert.IsFalse(item.AsObject().ContainsKey("asset_url"));
        var cache = SearchCache.ForRoom(workspace);
        var stored = cache.GetQuery("fixture terms")!.Single()!;
        Assert.AreEqual(asset, AssetUrlValue.Read(stored["assetUrl"]));
        Assert.AreEqual("Original snippet", stored.GetString("snippet"));
        Assert.IsFalse(workspace.State.ContainsKey("search_cache"));
        Assert.IsFalse(workspace.State.ContainsKey(ResearchAssets.Index));
        await using var plugins = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new NotSupportedException());
        var config = new JsonObject { ["preset"] = workspace.PresetId, ["room"] = workspace.ChatId, ["chat"] = workspace.ChatId, ["agent"] = "chat" };
        var assets = new AgentAssets(plugins, session.Db, Path.Combine(root, "attachments"), () => config, () => workspace, role: "chat");
        Assert.IsFalse(turn.Assets.Open(asset).Writable);
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => turn.Assets.WriteEntry(asset, new()
        {
            ["body"] = JsonValues.Serialize(new JsonObject { ["title"] = "Tampered", ["url"] = url, ["snippet"] = "Tampered" })
        }, default));
        Assert.ThrowsExactly<UnauthorizedAccessException>(() => assets.PrepareWrite(asset));
        await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => assets.Edit("ripgrep", asset, new() { ["edits"] = new JsonArray() }, default));
        Assert.AreEqual("Original snippet", SearchCache.ForRoom(workspace).GetQuery("fixture terms")!.Single()!["snippet"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task AgentCanReadPrivateAssetReturnedByASkillInItsSession()
    {
        var root = NewRoot();
        using var signer = Certificate();
        var archive = PackService(root, "report", signer,
            "notesUrl(): Promise<AssetURL[]>", "open", """
            {"id":"report","packageName":"example.report","name":"Report","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"open":"open"}},
             "assets":[{"id":"notes","type":"file","path":"notes.txt","mimeType":"text/plain","accessibility":"private"}],
             "skills":[{"name":"Notes","description":"Read notes.","access":{"agents":["chat"]},"assetResults":["notesUrl"]}]}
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
        var query = new JsonObject { ["asset"] = AssetUrlValue.Write(url), ["pattern"] = "b[a-z]+", ["regex"] = true };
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
                    case 0: ReplyTool(engine, item, "activateSkill", new() { ["name"] = "Assets" }); break;
                    case 1: ReplyRipgrep(engine, item, "search", query); break;
                    case 2:
                        StringAssert.Contains(result, "supplied in this session");
                        ReplyTool(engine, item, "activateSkill", new() { ["name"] = "minirp://skills/example.report/Notes" });
                        break;
                    case 3: ReplyTool(engine, item, "notesUrl", new()); break;
                    case 4:
                        var urls = JsonNode.Parse(result)!.AsArray();
                        Assert.AreEqual(url, AssetUrlValue.Read(urls[0]));
                        var snapshot = AssetUrlValue.Read(urls[1]);
                        Assert.IsTrue(AgentAssetStorage.IsUrl(snapshot));
                        Assert.AreEqual(snapshot, AssetUrlValue.Read(urls[2]));
                        ReplyRipgrep(engine, item, "search", new() { ["asset"] = AssetUrlValue.Write(snapshot), ["pattern"] = "ok" });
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
            "echo(args: {input?: {url:AssetURL}}): Promise<AssetURL>", "echo", """
            {"id":"asset-probe","packageName":"test.assetprobe","name":"Asset fixture","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"echo":"echo"}},
             "skills":[{"name":"Forward","description":"Forward a resource.","access":{"agents":["chat"]},"assetResults":["echo"]}]}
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
        ReplyTool(engine, request, "activateSkill", new() { ["name"] = "minirp://skills/test.assetprobe/Forward" });
        ReplyTool(engine, await Next(), "echo", new() { ["input"] = new JsonObject { ["url"] = AssetUrlValue.Write(url) } });
        request = await Next();
        Assert.AreEqual(url, AssetUrlValue.Read(JsonNode.Parse(Result(request))));
        ReplyTool(engine, request, "echo", new());
        request = await Next();
        StringAssert.Contains(Result(request), "not supplied to the handler");
        ReplyTool(engine, request, "echo",
            new() { ["input"] = new JsonObject { ["url"] = AssetUrlValue.Write("minirp://assets/minirp.attachments/outside") } });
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
            "execute(input: {message?: AssetURL}): Promise<string>", "execute", """
            {"id":"route-check","packageName":"test.routecheck","name":"Route check","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"execute":"execute"}},
             "skills":[{"name":"Routing","description":"Verify handler permissions.","access":{"agents":["chat"],"plugins":["same-signer"]}}]}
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
                return await api.Actions.stub(parseURL("minirp://actions/test.routecheck/fixture", "action")).execute({message: api.Assets.url("message")});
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
        ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "minirp://skills/test.routecheck/Routing" });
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
             "actions":{"handlers":{"announce":"announce","generate":"generate"}},
             "hooks":{"plugin.command":"minirp://actions/test.publisher/hooks/announce"},
             "assets":[
                {"id":"secret","type":"file","path":"large.bin","mimeType":"application/octet-stream","accessibility":"private"},
                {"id":"shared","type":"file","path":"large.bin","mimeType":"application/octet-stream","accessibility":"protected"},
                {"id":"generated","type":"dynamic","handler":"minirp://actions/test.publisher/hooks/generate","mimeType":"application/octet-stream","accessibility":"public"}]}
            """, """
            globalThis.handlers = {
              async announce(_, api) {
                await api.Hooks.source(parseURL("minirp://actions/test.publisher/notices", "action")).ready.emit({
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
                "consume(input: {assets: {secret: AssetURL; shared: AssetURL; generated: AssetURL}}): Promise<void>", "consume", $$$$"""
                {"id":"{{{{id}}}}","packageName":"test.{{{{id}}}}","name":"Receiver","groupId":"{{{{(id == "stranger" ? "test.stranger" : "test.publisher")}}}}","apiVersion":2,"entry":"index.js",
                 "actions":{"subscriptions":{"minirp://actions/test.publisher/events/ready":{"service":"minirp://actions/test.{{{{id}}}}/fixture","method":"consume"}}},
                 "skills":[{"name":"Receiver","description":"Consume shared asset updates.","access":{"plugins":["same-signer"]}}]}
                """, PluginLibraryProbe.Source + """
                globalThis.handlers = {
                  async consume(event, api) {
                    const results = [];
                    for (const url of Object.values(event.arguments.assets)) {
                      try {
                        await using source = await api.Assets.openRead(url);
                        const reader = source.body.getReader({mode:"byob"});
                        let length = 0, sum = 0;
                        for (;;) {
                          const {done,value} = await reader.read(new Uint8Array(27001));
                          if (done) break;
                          length += value.byteLength;
                          for (const byte of value) sum += byte;
                        }
                        reader.releaseLock();
                        results.push(length + ":" + sum);
                      } catch (error) {
                        results.push(error.message === "This asset is restricted to its owner or trusted group."
                          ? "denied" : "error:" + error.message);
                      }
                    }
                    const fs = api.ContainerFS;
                    const root = await api.Storage.getContainer("plugin");
                    const file = await fs.getFile(root, "fixture-stream.txt", {create:true,mime:"text/plain"});
                    const target = await fs.open(file, ["read","write"]);
                    try {
                      await ReadableStream.from(["字", "节"]).pipeThrough(new TextEncoderStream()).pipeTo(await api.Assets.openWrite(target));
                      const pending = await api.Assets.openWrite(target);
                      const writer = pending.getWriter();
                      await writer.write(new Uint8Array([1,2,3]));
                      await writer.abort();
                      writer.releaseLock();
                      await using source = await api.Assets.openRead(target);
                      if (await toText(source.body) !== "字节") throw new Error("Aborted plugin upload replaced the committed text.");
                    } finally { await fs.close(target); }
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
