using System.Security.Cryptography.X509Certificates;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class PluginStreamingActionTests
{
    [TestMethod]
    public async Task SeededStreamInterleavingsReleaseTheCursorExactlyOnce()
    {
        var random = new Random(841031);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        for (var attempt = 0; attempt < 72; attempt++)
        {
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            await using var streams = new ActionStreams(execution.Token);
            var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closes = 0;

            async IAsyncEnumerable<JsonNode?> Items([EnumeratorCancellation] CancellationToken token)
            {
                try
                {
                    yield return JsonValue.Create(1);
                    readStarted.SetResult();
                    await releaseRead.Task.WaitAsync(token);
                }
                finally
                {
                    cleanupStarted.SetResult();
                    await releaseCleanup.Task.WaitAsync(timeout.Token);
                    closes++;
                }
            }

            var first = await streams.Next(1, Items);
            Assert.AreEqual(1, first?["value"]?.GetValue<int>());
            var next = streams.Next(1, null);
            await readStarted.Task.WaitAsync(timeout.Token);
            Assert.ThrowsExactly<InvalidOperationException>(() => streams.Next(1, null));
            Task? close = null;
            switch (random.Next(3))
            {
                case 0: releaseRead.SetResult(); break;
                case 1: close = streams.Close(1); break;
                case 2: execution.Cancel(); break;
            }
            await cleanupStarted.Task.WaitAsync(timeout.Token);
            var join = streams.DisposeAsync().AsTask();
            Assert.IsFalse(join.IsCompleted, "Execution cleanup must wait for the cursor's finally block.");
            releaseCleanup.SetResult();
            await join.WaitAsync(timeout.Token);
            if (close is not null) await close.WaitAsync(timeout.Token);
            try { Assert.IsTrue((await next).GetBoolean("done")); }
            catch (OperationCanceledException) { Assert.IsTrue(execution.IsCancellationRequested || close is not null); }
            Assert.AreEqual(1, closes);
        }
    }

    private static string ProgressPackage(string root, X509Certificate2 signer) => PackService(root, "progress", signer,
        "progress(input: {mode: string}): globalThis.AsyncIterable<{step: number}>; readAudit(): Promise<string[]>",
        "progress", """
        {"id":"progress","name":"Progress","packageName":"test.progress","apiVersion":2,"entry":"index.js",
         "actions":{"handlers":{}},"skills":[{"name":"Progress","description":"Read fixture progress.",
         "access":{"plugins":["public"],"agents":["preset"]}}]}
        """, "", folder => File.WriteAllText(Path.Combine(folder, "index.js"), """
        const audit = [];
        class Progress {
          async *progress({mode}, api) {
            audit.push(mode + ":start");
            try {
              api.Harness.signal.throwIfAborted();
              yield {step:1};
              if (mode === "bad") yield {step:"bad"};
              audit.push(mode + ":second");
              yield {step:2};
            } finally { audit.push(mode + ":closed"); }
          }
          async readAudit() { return audit.slice(); }
        }
        globalThis.services = {fixture:new Progress()};
        """));

    [TestMethod]
    public async Task SignedPluginConsumesItemsLazilyAndClosesOnBreakAndInvalidItem()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            HostPort? port = null;
            port = new(item => Assert.IsTrue(Script(port!, scripts, item, timeout.Token)));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { }, (_, _, _, _, _) => throw new AssertFailedException());
            runtime.Load();
            runtime.Install(ProgressPackage(root.FullName, signer), false);
            var client = runtime.Install(Pack(root.FullName, "collector", signer, """
                {"id":"collector","name":"Collector","packageName":"test.collector","apiVersion":2,
                 "entry":"index.js","actions":{"handlers":{"read":"read"}},"assets":[{"id":"out","type":"dynamic",
                 "mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/test.collector/read"}]}
                """, """
                globalThis.handlers = {async read(_, api) {
                  const service = await api.Skills.open("Progress");
                  service.progress({mode:"unused"});
                  const read = [];
                  for await (const item of service.progress({mode:"break"})) {read.push(item.step); break;}
                  for await (const item of service.progress({mode:"eof"})) read.push(item.step);
                  let invalid = false;
                  try { for await (const item of service.progress({mode:"bad"})) read.push(item.step); }
                  catch (error) { invalid = String(error).includes("step"); }
                  return api.Text.encode(JSON.stringify({read, invalid, audit:await service.readAudit()}));
                }};
                """), false);
            var asset = runtime.OpenAgentAsset("minirp://assets/test.collector/out", client.PackageName, client.Signer,
                new() { ["preset"] = WorkspaceIds.New() });
            await using var stream = new AssetStream(asset, timeout.Token);
            using var reader = new StreamReader(stream);
            var result = JsonValues.ParseObject(await reader.ReadToEndAsync(timeout.Token));
            Assert.IsTrue(result.GetBoolean("invalid"), result.ToJsonString());
            Assert.AreEqual("[1,1,2,1]", result.GetArray("read").ToJsonString());
            CollectionAssert.AreEqual(new[] {"break:start", "break:closed", "eof:start", "eof:second", "eof:closed", "bad:start", "bad:closed"},
                result.GetArray("audit").Select(item => JsonValues.GetText(item)).ToArray());
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CodeModeReflectsAndPullsTheSameSignedAction()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var signer = Certificate();
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "plugin_install", ["path"] = ProgressPackage(root.FullName, signer) });
            await Until(engine, "plugin", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "preset", ["text"] = "Collect the fixture progress." });
            ReplyTool(engine, await NextModel(engine, scripts), "activateSkill", new() { ["name"] = "minirp://skills/test.progress/Progress" });
            ReplyTool(engine, await NextModel(engine, scripts), CodeMode.Name, new() { ["code"] = """
                const {actions} = await api.Skills.inspect("Progress");
                const client = await api.Skills.open("Progress");
                const items = [];
                for await (const row of client.progress({mode:"fixture"})) items.push(row.step);
                return {kind:actions.progress.kind, items};
                """ });
            var model = await NextModel(engine, scripts);
            var content = JsonValues.ParseObject(model.GetString("body")).GetArray("messages")
                .Last(item => item.GetString("role") == "tool").GetString("content");
            var result = JsonValues.ParseObject(content);
            Assert.AreEqual("stream", result.GetString("kind"), content);
            Assert.AreEqual("[1,2]", result.GetArray("items").ToJsonString());
            Reply(engine, model, "The fixture reported two steps.");
            await Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }
}
