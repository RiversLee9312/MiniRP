using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;
using static MiniRP.Core.Tests.SkillContractFixtures;

namespace MiniRP.Core.Tests;

public sealed partial class PluginRpcTests
{
    [TestMethod]
    public async Task NestedProtectedCallUsesOnlyTheImmediateSignerAndGroup()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            const string contract = "identity(input: {tag: string}): Promise<string>";
            runtime.Install(PackSkill(root.FullName, "target", signer, contract, "identity", """
                {"id":"target","name":"Target","packageName":"test.target","groupId":"test.team","apiVersion":2,"entry":"index.js",
                 "actions":{"handlers":{}},"skills":[{"name":"Fixture","description":"Identify the immediate caller.",
                 "access":{"visibility":"protected","plugins":["*"]}}]}
                """, """
                globalThis.handlers = { async identity(event, api) {
                    const caller = await api.Harness.getCaller();
                    return caller.name + ":" + caller.uuid + ":" + caller.execution;
                }};
                """), false);
            var preset = WorkspaceIds.New();
            foreach (var allowed in new[] { false, true })
            {
                var relay = allowed ? "member" : "outside";
                var group = allowed ? "test.team" : "test.other";
                runtime.Install(PackSkill(root.FullName, relay, signer, contract, "identity", $$$"""
                    {"id":"{{{relay}}}","name":"Relay","packageName":"test.{{{relay}}}","groupId":"{{{group}}}",
                     "apiVersion":2,"entry":"index.js","actions":{"handlers":{}},
                     "skills":[{"name":"Fixture","description":"Relay.","access":{"plugins":["public"]}}]}
                    """, """
                    globalThis.handlers = { async identity(event, api) {
                        const caller = await api.Harness.getCaller();
                        if (caller.name !== "test.entry") throw new Error("Expected entry");
                        const target = parseURL("minirp://skills/test.target/Fixture", "skill");
                        const listed = (await api.Skills.list()).some(s => s.url.href === target.href);
                        try {
                            const id = await (await api.Skills.open(target)).identity(event.arguments);
                            const expected = api.Harness.selfUUID + ":" + api.Harness.execution;
                            return listed && id === "test.member:" + expected ? "member" : "wrong-caller";
                        } catch (error) {
                            return listed ? "listed-but-denied" : "denied";
                        }
                    }};
                    """), false);
            }
            var client = runtime.Install(Pack(root.FullName, "entry", signer, """
                {"id":"entry","name":"Entry","packageName":"test.entry","groupId":"test.team","apiVersion":2,
                 "entry":"index.js","actions":{"handlers":{"read":"read"}},"assets":[{"id":"out","type":"dynamic",
                 "mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.entry/read"}]}
                """, """
                globalThis.handlers = { async read(_, api) {
                    if (api.Fixture || api.Actions) throw new Error("Ambiguous alias or obsolete API exposed");
                    let ambiguous = false;
                    try { await api.Skills.open("Fixture"); } catch { ambiguous = true; }
                    if (!ambiguous) throw new Error("An ambiguous Skill name was accepted");
                    const values = await Promise.all(["outside","member"].map(async name =>
                        (await api.Skills.open(parseURL("minirp://skills/test." + name + "/Fixture", "skill"))).identity({tag:name})));
                    return api.Text.encode(values.join(","));
                }};
                """), false);
            var asset = runtime.OpenAgentAsset("minirp://assets/test.entry/out", client.PackageName, client.Signer,
                new() { ["preset"] = preset });
            await using var stream = new AssetStream(asset, timeout.Token);
            using var reader = new StreamReader(stream);
            Assert.AreEqual("denied,member", await reader.ReadToEndAsync(timeout.Token));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task RevokingOneCallerCancelsItsActiveCrossPackageCallOnly()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var requests = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
            var bothPending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            HostPort? port = null;
            port = new(item =>
            {
                if (Script(port!, scripts, item)) return;
                if (item.GetString("kind") == "cancel_io")
                {
                    cancelled.TrySetResult(item.GetString("id"));
                    return;
                }
                Assert.AreEqual("http_request", item.GetString("kind"));
                var tag = JsonValues.ParseObject(item.GetString("body")).GetString("input");
                Assert.IsTrue(requests.TryAdd(tag, item.GetString("id")));
                if (requests.Count == 2) bothPending.TrySetResult();
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException())
            {
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson() })
            };
            runtime.Load();
            runtime.Install(PackSkill(root.FullName, "target", signer, "echo(input: {tag: string}): Promise<string>", "echo", """
                {"id":"target","name":"Target","packageName":"test.target","apiVersion":2,"entry":"index.js",
                 "permissions":["model"],"actions":{"handlers":{}},
                 "skills":[{"name":"Fixture","description":"Wait for a result.","access":{"plugins":["public"]}}]}
                """, """
                globalThis.handlers = { async echo(event, api) {
                    await api.Library.embed(event.arguments.tag);
                    return event.arguments.tag;
                }};
                """), false);
            var preset = WorkspaceIds.New();
            var reads = new Dictionary<string, Task<string>>();
            var streams = new List<AssetStream>();
            try
            {
                foreach (var id in new[] { "alpha", "beta" })
                {
                    var caller = runtime.Install(Pack(root.FullName, id, signer, $$$"""
                        {"id":"{{{id}}}","name":"Caller","packageName":"test.{{{id}}}","apiVersion":2,"entry":"index.js",
                         "actions":{"handlers":{"read":"read"}},
                         "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                           "handler":"minirp://hooks/test.{{{id}}}/read"}]}
                        """, $$$"""
                        globalThis.handlers = {async read(_, api) {
                            const target = await api.Skills.open(parseURL("minirp://skills/test.target/Fixture", "skill"));
                            return api.Text.encode(await target.echo({tag:"{{{id}}}"}));
                        }};
                        """), false);
                    var asset = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", caller.PackageName, caller.Signer,
                        new() { ["preset"] = preset });
                    var stream = new AssetStream(asset, timeout.Token);
                    streams.Add(stream);
                    reads[id] = new StreamReader(stream).ReadToEndAsync(timeout.Token);
                }
                await bothPending.Task.WaitAsync(timeout.Token);
                runtime.SetScope("alpha", PluginScope.Include(WorkspaceIds.New()));
                await Assert.ThrowsAsync<OperationCanceledException>(() => reads["alpha"].WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.AreEqual(requests["alpha"], await cancelled.Task.WaitAsync(timeout.Token), "The target's affected I/O must be cancelled.");
                Assert.IsFalse(reads["beta"].IsCompleted, "An unrelated caller must remain active.");
                port.Reply(new() { ["id"] = requests["beta"], ["done"] = true,
                    ["data"] = """{"data":[{"embedding":[1,0]}]}""" });
                Assert.AreEqual("beta", await reads["beta"].WaitAsync(timeout.Token));
                Assert.IsFalse(timeout.IsCancellationRequested);
            }
            finally { foreach (var stream in streams) await stream.DisposeAsync(); }
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task RestoringScopeCannotReviveAnInFlightRequest()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            HostPort? port = null;
            port = new(item =>
            {
                if (Script(port!, scripts, item) || item.GetString("kind") == "cancel_io") return;
                Assert.AreEqual("http_request", item.GetString("kind"));
                pending.TrySetResult();
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException())
            {
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson() })
            };
            runtime.Load();
            var package = runtime.Install(Pack(root.FullName, "scoped", signer, """
                {"name":"Scope","id":"scoped","packageName":"test.scoped","apiVersion":2,"entry":"index.js",
                 "permissions":["model"],"actions":{"handlers":{"read":"read"}},
                 "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                   "handler":"minirp://hooks/test.scoped/read"}]}
                """, """
                globalThis.handlers = {async read(_, api) {
                    await api.Library.embed("fixture");
                    return api.Text.encode("must never publish");
                }};
                """), false);
            var preset = WorkspaceIds.New();
            var asset = runtime.OpenAgentAsset("minirp://assets/test.scoped/out", package.PackageName, package.Signer,
                new() { ["preset"] = preset });
            await using var stream = new AssetStream(asset, timeout.Token);
            using var reader = new StreamReader(stream);
            var read = reader.ReadToEndAsync(timeout.Token);
            await pending.Task.WaitAsync(timeout.Token);
            runtime.SetScope(package.Id, PluginScope.Include(WorkspaceIds.New()));
            runtime.SetScope(package.Id, PluginScope.Global);
            await Assert.ThrowsAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.IsFalse(timeout.IsCancellationRequested);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task EmbeddingDependsOnModelPermissionAndKeepsTheProviderPrivate()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            var requests = 0;
            HostPort? port = null;
            port = new(item =>
            {
                if (Script(port!, scripts, item) || item.GetString("kind") == "cancel_io") return;
                Assert.AreEqual("http_request", item.GetString("kind"));
                Assert.AreEqual("https://fixture.invalid/v1/embeddings", SkillUrlValue.Read(item["url"], "web"));
                Assert.AreEqual("fixture", JsonValues.ParseObject(item.GetString("body")).GetString("input"));
                requests++;
                port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                    ["data"] = """{"data":[{"embedding":[1,0]}],"private":"ignored"}""" });
            });
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException())
            {
                EmbeddingProvider = () => Provider.From(new() { ["model"] = "vectors", ["url"] = WebUrl.Parse("https://fixture.invalid/v1")!.ToJson() })
            };
            runtime.Load();
            foreach (var (id, permissions, expected) in new[] { ("denied", "[]", "absent"), ("allowed", "[\"model\"]", "[[1,0],[1,0]]") })
            {
                var package = runtime.Install(Pack(root.FullName, id, signer, $$$"""
                    {"name":"Client","id":"{{{id}}}","packageName":"test.{{{id}}}","apiVersion":2,"entry":"index.js",
                     "permissions":{{{permissions}}},"actions":{"handlers":{"read":"read"}},
                     "assets":[{"id":"out","type":"dynamic","mimeType":"text/plain","accessibility":"public",
                       "handler":"minirp://hooks/test.{{{id}}}/read"},
                       {"id":"sample","type":"file","mimeType":"text/plain","accessibility":"private","path":"sample.txt"},
                       {"id":"picture","type":"file","mimeType":"image/png","accessibility":"private","path":"picture.png"}]}
                    """, """
                    globalThis.handlers = {async read(_, api) {
                        if (!api.Library.embed) return api.Text.encode("absent");
                        const sample = api.Assets.url("sample");
                        const picture = api.Assets.url("picture");
                        const results = [await api.Library.embed("fixture"), await api.Library.embed(sample, "text")];
                        for (const [input, modality] of [
                            [sample, undefined], [sample, "image"], [picture, "image"],
                            [{type:"asset",href:"minirp://assets/test.denied/sample"}, "text"]
                        ]) {
                            let denied = false;
                            try { await api.Library.embed(input, modality); } catch { denied = true; }
                            if (!denied) throw new Error("Accepted an unsupported or unauthorized embedding input.");
                        }
                        return api.Text.encode(JSON.stringify(results));
                    }};
                    """, dir =>
                    {
                        File.WriteAllText(Path.Combine(dir, "sample.txt"), "fixture");
                        File.WriteAllBytes(Path.Combine(dir, "picture.png"), [0x89, 0x50, 0x4e, 0x47]);
                    }), false);
                var asset = runtime.OpenAgentAsset($"minirp://assets/test.{id}/out", package.PackageName, package.Signer,
                    new() { ["preset"] = WorkspaceIds.New() });
                await using var stream = new AssetStream(asset, default);
                using var reader = new StreamReader(stream);
                Assert.AreEqual(expected, await reader.ReadToEndAsync());
            }
            Assert.AreEqual(2, requests);
        }
        finally { root.Delete(true); }
    }
}
