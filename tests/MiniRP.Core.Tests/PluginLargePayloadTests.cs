using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Microsoft.ClearScript;
using MiniRP.Desktop;
using MiniRP.Core;

using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginLargePayloadTests
{
    private static async Task<string> RunClient(string root, X509Certificate2 signer, string targetName, string targetContract,
        string targetJs, X509Certificate2? targetSigner, string clientJs, string targetPackage = "test.large")
    {
        using var scripts = new PluginScripts();
        HostPort? port = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
        await using var runtime = new PluginRuntime(root, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
        runtime.Load();
        var targetManifest = $$$"""
            {"id":"{{{targetName}}}","packageName":"{{{targetPackage}}}","name":"Large target","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{}},"skills":[{"name":"Probe","description":"Large fixture.",
             "access":{"agents":["chat"],"plugins":["same-signer"]}}]}
            """;
        var target = PackService(root, targetName, targetSigner ?? signer, targetContract, "run", targetManifest,
            targetJs);
        runtime.Install(target, false);
        var clientManifest = """
            {"id":"large-client","packageName":"test.largeclient","name":"Large client","apiVersion":2,"entry":"index.js",
             "actions":{"handlers":{"run":"run"}},
             "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
             "handler":"minirp://hooks/test.largeclient/run"}]}
            """;
        var client = Pack(root, "large-client", signer, clientManifest, clientJs);
        var package = runtime.Install(client, false);
        var asset = runtime.OpenAgentAsset("minirp://assets/test.largeclient/out", package.PackageName, package.Signer,
            new() { ["preset"] = WorkspaceIds.New() });
        await using var stream = new AssetStream(asset, timeout.Token);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(timeout.Token);
    }

    [TestMethod]
    public async Task PluginUnaryAndStreamItemsPreserveLargeText()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var signer = Certificate();
            var unary = await RunClient(root, signer, "large-target", "round(input: {text: string}): Promise<{text: string}>",
                "globalThis.handlers = { async run(event) { return event.arguments; } };", null, """
                globalThis.handlers = { async run(_, api) {
                    const text = ("界😀ab-".repeat(150000)) + "TAIL-UNARY";
                    const service = parseURL("minirp://actions/test.large/fixture", "action");
                    const result = await api.Actions.stub(service).round({text});
                    const ok = typeof result?.text === "string" && !result.assetUrl && result.text === text &&
                        result.text.length === text.length;
                    return api.Text.encode(JSON.stringify({ok, length: result?.text?.length, text: typeof result?.text}));
                }};
                """);
            var result = JsonValues.ParseObject(unary);
            Assert.IsTrue(result.GetBoolean("ok"), unary);
            Assert.AreEqual(900_010, result.GetInt32("length"));

            // Re-run with the generator service installed through the contract callback.
            var streamRoot = Directory.CreateTempSubdirectory().FullName;
            try
            {
                using var streamScripts = new PluginScripts();
                HostPort? streamPort = null;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                streamPort = new(item => Assert.IsTrue(Script(streamPort!, streamScripts, item, timeout.Token)));
                await using var runtime = new PluginRuntime(streamRoot, streamPort, _ => { },
                    (_, _, _, _, _) => throw new AssertFailedException());
                runtime.Load();
                var target = PackService(streamRoot, "stream-target", signer,
                    "items(input: {count: number}): globalThis.AsyncIterable<{index: number; text: string}>",
                    "run", """
                    {"id":"stream-target","packageName":"test.streamlarge","name":"Stream target","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{}},"skills":[{"name":"Probe","description":"Large stream fixture.",
                     "access":{"agents":["chat"],"plugins":["same-signer"]}}]}
                    """, "", folder => File.WriteAllText(Path.Combine(folder, "index.js"), """
                    class Fixture {
                      async *items(input) {
                        const parts = [
                          "x".repeat(1500000) + "A",
                          ("界😀".repeat(750000)) + "B",
                          "small"
                        ];
                        for (let i = 0; i < input.count; i++) yield {index: i, text: parts[i]};
                      }
                    }
                    globalThis.services = {fixture: new Fixture()};
                    """));
                runtime.Install(target, false);
                var client = Pack(streamRoot, "large-client", signer, """
                    {"id":"large-client","packageName":"test.largeclient","name":"Large client","apiVersion":2,"entry":"index.js",
                     "actions":{"handlers":{"run":"run"}},
                     "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                     "handler":"minirp://hooks/test.largeclient/run"}]}
                    """, """
                    globalThis.handlers = { async run(_, api) {
                        const service = parseURL("minirp://actions/test.streamlarge/fixture", "action");
                        const items = [];
                        for await (const item of api.Actions.stub(service).items({count: 3})) {
                            items.push({index: item.index, length: item.text?.length, head: item.text?.slice(0, 4),
                                tail: item.text?.slice(-3), type: typeof item.text});
                        }
                        const first = "x".repeat(1500000) + "A";
                        const second = ("界😀".repeat(750000)) + "B";
                        const third = "small";
                        const ok = items.length === 3 && items[0].length === first.length && items[0].head === "xxxx" &&
                            items[0].tail === "xxA" && items[1].length === second.length && items[1].head === "界😀界" &&
                            items[1].tail === "😀B" && items[2].length === third.length && items[2].tail === "all";
                        return api.Text.encode(JSON.stringify({ok, items}));
                    }};
                    """);
                var package = runtime.Install(client, false);
                var asset = runtime.OpenAgentAsset("minirp://assets/test.largeclient/out", package.PackageName,
                    package.Signer, new() { ["preset"] = WorkspaceIds.New() });
                await using var stream = new AssetStream(asset, timeout.Token);
                using var reader = new StreamReader(stream);
                var output = await reader.ReadToEndAsync(timeout.Token);
                var parsed = JsonValues.ParseObject(output);
                Assert.IsTrue(parsed.GetBoolean("ok"), output);
            }
            finally { Directory.Delete(streamRoot, recursive: true); }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task PluginUnaryPreservesBinaryOverEightMiB()
    {
        var root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var signer = Certificate();
            var output = await RunClient(root, signer, "binary-target",
                "echo(input: {data: Uint8Array}): Promise<{data: Uint8Array}>",
                "globalThis.handlers = { async run(event) { return event.arguments; } };", null, """
                globalThis.handlers = { async run(_, api) {
                    const data = new Uint8Array(8 * 1024 * 1024 + 37);
                    data.fill(0xA5);
                    data[0] = 1; data[65535] = 2; data[65536] = 3;
                    data[data.length - 65536] = 4; data[data.length - 1] = 5;
                    const service = parseURL("minirp://actions/test.large/fixture", "action");
                    const result = await api.Actions.stub(service).echo({data});
                    const value = result?.data;
                    const ok = value instanceof Uint8Array && value.length === data.length &&
                        value[0] === 1 && value[65535] === 2 && value[65536] === 3 &&
                        value[value.length - 65536] === 4 && value[value.length - 1] === 5 &&
                        value[1000] === 0xA5 && !result.assetUrl;
                    return api.Text.encode(JSON.stringify({ok, length: value?.length, type: Object.prototype.toString.call(value)}));
                }};
                """);
            var parsed = JsonValues.ParseObject(output);
            Assert.IsTrue(parsed.GetBoolean("ok"), output);
            Assert.AreEqual(8 * 1024 * 1024 + 37, parsed.GetInt32("length"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public async Task LargeHookAndFlowValuesRoundTripAndProtocolFailuresAreExplicit()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var publisher = runtime.Install(PackService(root.FullName, "source", signer,
                "ping(): Promise<void>; readonly myHook: HookField<{line: string}>", "ping", """
                {"name":"Publisher","id":"source","packageName":"test.source","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"send":"send"}},
                 "skills":[{"name":"Notices","description":"Large lines.","access":{"agents":["chat"],"plugins":["same-signer"]}}],
                 "assets":[{"id":"send","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                    "handler":"minirp://hooks/test.source/send"}]}
                """, """
                globalThis.handlers = { async ping() {}, async send(_, api) {
                    const expected = "界😀ab-".repeat(150000) + "HOOK-TAIL";
                    const output = api.Hooks.source(parseURL("minirp://actions/test.source/fixture", "action"));
                    await output.myHook.emit({line: expected});
                    return api.Text.encode("sent");
                }};
                """), false);
            var subscriber = runtime.Install(PackService(root.FullName, "sink", signer,
                "note(data: {line: string}): Promise<void>", "note", """
                {"name":"Receiver","id":"sink","packageName":"test.sink","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{"note":"note","status":"status","flow":"flow"},
                  "subscriptions":{"minirp://hooks/test.source/my-hook":{
                    "service":"minirp://actions/test.sink/fixture","method":"note"}}},
                 "skills":[{"name":"Receive","description":"Receive large lines.","access":{"plugins":["same-signer"]}}],
                 "assets":[
                   {"id":"status","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.sink/status"},
                   {"id":"flow","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.sink/flow"}]}
                """, """
                const expected = "界😀ab-".repeat(150000) + "HOOK-TAIL";
                let received;
                globalThis.handlers = {
                    async note(event) { received = event.arguments.line; },
                    async status(_, api) { return api.Text.encode(JSON.stringify({
                        ok: received === expected, length: received?.length,
                        head: received?.slice(0, 4), tail: received?.slice(-9) })); },
                    async flow(_, api) {
                        const stub = api.Actions.stub(parseURL("minirp://actions/test.source/fixture", "action"));
                        const value = await api.Hooks.stateFlow(stub.myHook).current();
                        return api.Text.encode(JSON.stringify({
                            ok: value?.line === expected, length: value?.line?.length,
                            head: value?.line?.slice(0, 4), tail: value?.line?.slice(-9) }));
                    }
                };
                """), false);
            var environment = new JsonObject { ["preset"] = WorkspaceIds.New() };
            async Task<string> Read(PluginPackage package, string name)
            {
                var asset = runtime.OpenAgentAsset($"minirp://assets/{package.PackageName}/{name}", package.PackageName,
                    package.Signer, environment);
                await using var stream = new AssetStream(asset, timeout.Token);
                using var reader = new StreamReader(stream);
                return await reader.ReadToEndAsync(timeout.Token);
            }
            Assert.AreEqual("sent", await Read(publisher, "send"));
            JsonObject? status = null;
            while (status is null || !status.GetBoolean("ok"))
            {
                status = JsonValues.ParseObject(await Read(subscriber, "status"));
                if (!status.GetBoolean("ok")) await Task.Delay(5, timeout.Token);
            }
            Assert.AreEqual(900_009, status.GetInt32("length"));
            var flow = JsonValues.ParseObject(await Read(subscriber, "flow"));
            Assert.IsTrue(flow.GetBoolean("ok"), flow.ToJsonString());
            Assert.AreEqual(900_009, flow.GetInt32("length"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CodeModeReceivesLargePluginActionResultWithoutPreviewOrAssetUrl()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            var archive = PackService(root.FullName, "large-target", signer,
                "round(input: {text: string}): Promise<{text: string}>", "run", """
                {"id":"large-target","packageName":"test.large","name":"Large target","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{}},"skills":[{"name":"Probe","description":"Large fixture.",
                 "access":{"agents":["chat","preset"],"plugins":["same-signer"]}}]}
                """, "globalThis.handlers = { async run(event) { return event.arguments; } };");
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
            await Until(engine, "plugin", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Round-trip a large string." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill",
                new() { ["name"] = "minirp://skills/test.large/Probe" });
            ReplyTool(engine, await NextModel(engine, scripts), CodeMode.Name, new() { ["code"] = """
                const text = "界😀ab-".repeat(150000) + "CODEMODE-TAIL";
                const client = await api.Skills.open("Probe");
                const result = await client.round({text});
                return {ok: typeof result?.text === "string" && result.text === text && !result.assetUrl,
                    length: result?.text?.length, head: result?.text?.slice(0, 4), tail: result?.text?.slice(-13)};
                """ });
            var model = await NextModel(engine, scripts);
            var content = JsonValues.ParseObject(model.GetString("body")).GetArray("messages")
                .Last(item => item.GetString("role") == "tool").GetString("content");
            var result = JsonValues.ParseObject(content);
            Assert.IsTrue(result.GetBoolean("ok"), content);
            Assert.AreEqual(900_013, result.GetInt32("length"));
            Assert.AreEqual("界😀a", result.GetString("head"));
            Assert.AreEqual("CODEMODE-TAIL", result.GetString("tail"));
            Reply(engine, model, "Verified.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CodeModePreservesLargeBinaryPluginActionResult()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            var archive = PackService(root.FullName, "binary-target", signer,
                "echo(input: {data: Uint8Array}): Promise<{data: Uint8Array}>", "run", """
                {"id":"binary-target","packageName":"test.large","name":"Large target","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{}},"skills":[{"name":"Probe","description":"Large fixture.",
                 "access":{"agents":["chat","preset"],"plugins":["same-signer"]}}]}
                """, "globalThis.handlers = { async run(event) { return event.arguments; } };");
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = archive });
            await Until(engine, "plugin", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Round-trip large bytes." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill",
                new() { ["name"] = "minirp://skills/test.large/Probe" });
            ReplyTool(engine, await NextModel(engine, scripts), CodeMode.Name, new()
            {
                ["code"] = """
                return await (async () => {
                    const data = new Uint8Array(4 * 1024 * 1024 + 37);
                    data.fill(0xA5);
                    data[0] = 1; data[65535] = 2; data[65536] = 3;
                    data[data.length - 65536] = 4; data[data.length - 1] = 5;
                    const client = await api.Skills.open("Probe");
                    const result = await client.echo({data});
                    const value = result?.data;
                    return {ok: value instanceof Uint8Array && value.length === data.length &&
                        value[0] === 1 && value[65535] === 2 && value[65536] === 3 &&
                        value[value.length - 65536] === 4 && value[value.length - 1] === 5 &&
                        value[1000] === 0xA5 && !result.assetUrl,
                        length: value?.length};
                })();
                """,
                ["timeoutSeconds"] = 60
            });
            var model = await NextModel(engine, scripts);
            var content = JsonValues.ParseObject(model.GetString("body")).GetArray("messages")
                .Last(item => item.GetString("role") == "tool").GetString("content");
            var result = JsonValues.ParseObject(content);
            Assert.IsTrue(result.GetBoolean("ok"), content);
            Assert.AreEqual(4 * 1024 * 1024 + 37, result.GetInt32("length"));
            Reply(engine, model, "Verified.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    private static AgentSkill.Turn CodeModeFixtureTurn() => new([
        new AgentSkill("Fixture", "Test service",
            new(Tools.Define("get", "Read a fixture.")),
            (_, _, _) => Task.FromResult<JsonNode?>(null), Required: true)
        { ActionUrl = "minirp://actions/test.fixture/service" }
    ]);

    [TestMethod]
    public async Task CodeModeFramesLargeHostRepliesAndCompletionValues()
    {
        using var scripts = new PluginScripts();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        HostPort? port = null;
        port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
        var turn = CodeModeFixtureTurn();
        var length = 8 * 1024 * 1024 + 17;
        var expected = "界😀" + new string('x', length - 6) + "END";
        var output = new ExecOutput("codemode-large-reply");
        var result = await CodeMode.Run(port, """
            const value = await api.Fixture.get({});
            const at = i => value.charCodeAt(i);
            return {length: value.length, head: value.slice(0, 4), tail: value.slice(-4),
                marks: [0, 1, 2, 3, 65535, 65536, 65537, value.length - 65536, value.length - 4, value.length - 1].map(at)};
            """, turn.CodeSkills(),
            (skill, name, args, _, _) =>
            {
                Assert.AreEqual("Fixture", skill);
                Assert.AreEqual("get", name);
                return Task.FromResult<JsonNode?>(JsonValue.Create(expected));
            }, timeout.Token, active: turn, output: output);
        var summary = JsonValues.ParseObject(JsonValues.Serialize(result));
        Assert.AreEqual(length, summary.GetInt32("length"));
        Assert.AreEqual("界😀x", summary.GetString("head"));
        Assert.AreEqual("xEND", summary.GetString("tail"));
        var marks = summary.GetArray("marks").Select(item => (int)item!.GetValue<long>()).ToArray();
        var indices = new[] { 0, 1, 2, 3, 65535, 65536, 65537, length - 65536, length - 4, length - 1 };
        CollectionAssert.AreEqual(indices.Select(index => (int)expected[index]).ToArray(), marks);
        var blocks = output.Read(0, 8).Blocks;
        Assert.AreEqual(1, blocks.Count);
        Assert.AreEqual(ExecOutput.ResultKind, blocks[0].GetString("type"));
        Assert.IsTrue(output.IsCompleted);

        var completion = "界😀" + new string('y', length - 6) + "END";
        var completionOutput = new ExecOutput("codemode-large-completion");
        var returned = await CodeMode.Run(port,
            $"return '界😀' + 'y'.repeat({length - 6}) + 'END';",
            new(), (_, _, _, _, _) => Task.FromResult<JsonNode?>(null), timeout.Token, output: completionOutput);
        Assert.AreEqual(completion, returned!.GetValue<string>());
        var completionBlocks = completionOutput.Read(0, 8).Blocks;
        Assert.AreEqual(1, completionBlocks.Count);
        Assert.AreEqual(ExecOutput.ResultKind, completionBlocks[0].GetString("type"));
        Assert.AreEqual(completion, completionBlocks[0].GetString("value"));
        Assert.IsTrue(completionOutput.ReadJsonl(0).Length > length);
        Assert.IsTrue(completionOutput.IsCompleted);
    }

    [TestMethod]
    public async Task CodeModeRejectsMalformedAndCancelledPartialFramesWithoutResult()
    {
        long expected = 200_000;
        var tempRoot = Path.GetTempPath();
        string[] StagingDirectories() => Directory.Exists(tempRoot)
            ? Directory.GetDirectories(tempRoot, "minirp-codemode-*").Select(path => Path.GetFileName(path)!).Order().ToArray() : [];
        var before = StagingDirectories();
        foreach (var mode in new[] { "malformed", "cancelled" })
        {
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var cancelled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var chunk = 0;
            HostPort? port = null;
            port = new(item =>
            {
                if (item.GetString("kind") == "plugin_script" && item.GetString("action") == "chunk")
                {
                    if (Interlocked.Increment(ref chunk) == 1)
                    {
                        if (mode == "malformed")
                        {
                            port!.Reply(new JsonObject { ["id"] = item.GetString("id"),
                                ["result"] = new JsonObject { ["chunk"] = true, ["done"] = true } });
                            return;
                        }
                        cancelled.Cancel();
                        throw new OperationCanceledException(cancelled.Token);
                    }
                }
                Assert.IsTrue(Script(port!, scripts, item,
                    mode == "cancelled" && cancelled.IsCancellationRequested ? default : timeout.Token));
            });
            var output = new ExecOutput("codemode-" + mode);
            if (mode == "malformed")
            {
                await Assert.ThrowsAsync<IOException>(() => CodeMode.Run(port,
                    $"return 'x'.repeat({expected});", new(),
                    (_, _, _, _, _) => Task.FromResult<JsonNode?>(null), timeout.Token, output: output));
            }
            else
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() => CodeMode.Run(port,
                    $"return 'x'.repeat({expected});", new(),
                    (_, _, _, _, _) => Task.FromResult<JsonNode?>(null), cancelled.Token, output: output));
            }
            var blocks = output.Read(0, 64).Blocks;
            Assert.IsFalse(blocks.Any(item => item.GetString("type") == ExecOutput.ResultKind),
                mode + " emitted an uncommitted result block.");
            CollectionAssert.AreEqual(before, StagingDirectories(), mode + " left Code Mode staging files behind.");
        }
    }

    [TestMethod]
    public async Task CancelledAndInvalidTransfersFailExplicitlyAndReleaseState()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var cancelled = new CancellationTokenSource();
            var chunkRequests = 0;
            var malformed = false;
            var cancelChunk = true;
            string? stagedTransfer = null;
            HostPort? port = null;
            port = new(item =>
            {
                if (item.GetString("kind") == "plugin_script")
                {
                    if (item.GetString("action") == "start")
                        stagedTransfer ??= item.GetString("payloadTransfer");
                    if (item.GetString("action") == "chunk" && cancelChunk && Interlocked.Increment(ref chunkRequests) == 1)
                    {
                        cancelChunk = false;
                        cancelled.Cancel();
                        throw new OperationCanceledException(cancelled.Token);
                    }
                    if (malformed && item.GetString("action") == "chunk")
                    {
                        port!.Reply(new JsonObject { ["id"] = item.GetString("id"),
                            ["result"] = new JsonObject { ["chunk"] = true, ["chunkDone"] = true } });
                        return;
                    }
                }
                Assert.IsTrue(Script(port!, scripts, item, cancelChunk ? cancelled.Token : default));
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            var package = runtime.Install(PackService(root.FullName, "cancel-target", signer,
                "echo(input: {text: string}): Promise<string>", "run", """
                {"id":"cancel-target","packageName":"test.cancel","name":"Cancel target","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{}},"skills":[{"name":"Probe","description":"Cancel fixture.",
                 "access":{"agents":["chat"],"plugins":["same-signer"]}}]}
                """, "globalThis.handlers = { async run(event) { return event.arguments.text; } };"), false);
            var preset = WorkspaceIds.New();
            var environment = new JsonObject { ["preset"] = preset, ["agent"] = "chat" };
            var turn = ActivatedTurn(runtime.Skills("chat", environment), ["minirp://skills/test.cancel/Probe"]);
            var big = string.Concat(Enumerable.Repeat("界😀ab-", 150000));
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                turn.Invoke("echo", new() { ["text"] = big }, cancelled.Token, "minirp://skills/test.cancel/Probe"));
            Assert.IsNotNull(stagedTransfer);
            Assert.IsNull(port.TakeBinary(stagedTransfer!));
            var staging = Path.Combine(root.FullName, "plugins", "temporary");
            if (Directory.Exists(staging))
                Assert.AreEqual(0, Directory.EnumerateFiles(staging).Count(), "Temporary transfer files must be removed.");
            // The cancelled isolate is retired; a fresh invocation still succeeds.
            var small = await turn.Invoke("echo", new() { ["text"] = "after-cancel" }, default,
                "minirp://skills/test.cancel/Probe");
            Assert.AreEqual("after-cancel", small?.GetValue<string>());

            // A malformed streamed response fails instead of returning a partial value.
            malformed = true;
            await Assert.ThrowsAsync<IOException>(() =>
                turn.Invoke("echo", new() { ["text"] = big }, default, "minirp://skills/test.cancel/Probe"));
            if (Directory.Exists(staging))
                Assert.AreEqual(0, Directory.EnumerateFiles(staging).Count(), "Malformed transfers must release staging files.");
            malformed = false;
            var recovered = await turn.Invoke("echo", new() { ["text"] = "after-malformed" }, default,
                "minirp://skills/test.cancel/Probe");
            Assert.AreEqual("after-malformed", recovered?.GetValue<string>());
        }
        finally { root.Delete(true); }
    }
}
