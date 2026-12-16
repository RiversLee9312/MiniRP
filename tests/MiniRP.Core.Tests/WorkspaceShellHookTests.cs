using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class WorkspaceShellHookTests
{
    [TestMethod]
    public async Task AgentActivatesWorkspaceAndObservesTheFailedJobFromCodeMode()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using var engine = new Engine(root.FullName);
            using var scripts = new PluginScripts();
            ExtensionTestFixtures.Configure(engine);
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
            await ExtensionTestFixtures.Until(engine, "loaded", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["text"] = "Check whether the example command can run." });
            var request = await ExtensionTestFixtures.NextModel(engine, scripts);
            Assert.IsFalse(ExtensionTestFixtures.Offers(request, "shell"));
            ExtensionTestFixtures.ReplyTool(engine, request, AgentSkill.Turn.Activate, new() { ["names"] = new JsonArray("Workspace") });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            Assert.IsTrue(ExtensionTestFixtures.Offers(request, "shell"));
            Assert.IsFalse(ExtensionTestFixtures.Offers(request, "waitShell"));
            ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
                const workspace = await api.Skills.open("minirp://skills/minirp.api/workspace");
                await api.Hooks.watch(workspace.shellJobs);
                const job = await workspace.shell({command:"printf fixture", async:true});
                for await (const jobs of api.Hooks.stateFlow(workspace.shellJobs)) {
                    const state = jobs.find(item => item.dbKey === job.dbKey && item.status !== 'running');
                    if (state) return state;
                }
                """ });
            var probe = await ExtensionTestFixtures.Until(engine, "container_runtime", scripts);
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = probe.GetString("id"), ["result"] = new JsonObject() });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            var result = JsonValues.ParseObject(history.Last(item => item.GetString("role") == "tool").GetString("content"));
            Assert.AreEqual("failed", result.GetString("status"));
            StringAssert.Contains(result.GetString("error"), "compatible MiniRP container image");
            StringAssert.StartsWith(result.GetString("dbKey"), AgentContainer.JobPrefix);
            Assert.IsTrue(history.Any(item => item.GetString("content").Contains("Shell job completed.", StringComparison.Ordinal)));
            ExtensionTestFixtures.Reply(engine, request, "The container image is unavailable.");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CancellingAReadLeavesTheJobRunningAndReopenedSessionsObserveItsCompletion()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var scripts = new PluginScripts();
            var requests = Channel.CreateUnbounded<JsonObject>();
            HostPort? port = null;
            port = new(item =>
            {
                if (!ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)) requests.Writer.TryWrite(item);
            }, timeout.Token);
            var rooms = new AgentContainer.Rooms(port, root.FullName);
            try
            {
                var preset = WorkspaceIds.New();
                var room = WorkspaceIds.New();
                using var db = new MemoryDb(Path.Combine(root.FullName, "room.sqlite"));
                rooms.Select(new(preset, room, db.Path));
                await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                    (_, _, _, _, _) => throw new AssertFailedException());
                var assets = new AgentAssets(runtime, db, root.FullName, () => new());
                var container = new AgentContainer(rooms, assets, db, preset, room);
                const string oldId = "0123456789ab";
                var legacyKey = AgentContainer.JobPrefix + oldId;
                db.Write(legacyKey, """{"status":"running"}""", internalWrite: true);
                using var ownership = HarnessExecution.Agent(WorkspaceIds.New(), "chat").Enter();
                var turn = ExtensionTestFixtures.ActivatedTurn([container.Skill("chat")], ["Workspace"]);
                Task<JsonNode?> Run(string code, CancellationToken token, AgentSkill.Turn? active = null)
                {
                    active ??= turn;
                    return CodeMode.Run(port, code, active.CodeSkills(),
                        (skill, name, args, _, ct) => active.Invoke(name, args, ct, skill), token, active);
                }

                var started = await Run("return await api.Workspace.shell({command:'printf fixture', async:true});", timeout.Token);
                Assert.AreEqual("running", started.GetString("status"));
                var key = started.GetString("dbKey");
                var url = AgentContainer.ShellJobsHook;
                var observe = $$"""
                    const {shellJobs} = await api.Skills.open('minirp://skills/minirp.api/workspace');
                    for await (const jobs of api.Hooks.stateFlow(shellJobs)) {
                        const result = jobs.find(job => job.dbKey === {{JsonSerializer.Serialize(key)}} && job.status !== 'running');
                        if (result) return result;
                    }
                    """;

                var probe = await requests.Reader.ReadAsync(timeout.Token);
                Assert.AreEqual("container_runtime", probe.GetString("kind"));
                using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                using (var flow = new FlowSession(_ => container.Workspace.OpenShellJobs()))
                {
                    var replies = flow.Register(new(new JsonObject
                        { ["id"] = 1, ["reader"] = 1, ["mode"] = "next", ["url"] = url }));
                    var waiting = flow.Drain(replies, cancelled.Token);
                    Assert.IsFalse(waiting.IsCompleted);
                    cancelled.Cancel();
                    await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
                }
                using var unrelated = new MemoryDb(Path.Combine(root.FullName, "other.sqlite"));
                var other = new AgentContainer(rooms, assets, unrelated, preset, room);
                using (var reader = other.Workspace.OpenShellJobs().Topic.Open("current", () => { }, _ => { }))
                {
                    Assert.IsTrue(reader.Read(out var state));
                    Assert.IsEmpty(state!.Value!.AsArray());
                }
                using (HarnessExecution.Agent(WorkspaceIds.New(), "chat").Enter())
                using (var reader = container.Workspace.OpenShellJobs().Topic.Open("current", () => { }, _ => { }))
                {
                    Assert.IsTrue(reader.Read(out var state));
                    Assert.IsFalse(state!.Value!.AsArray().Any(job => job.GetString("dbKey") == key));
                }

                using var reopenedDb = new MemoryDb(db.Path);
                var reopened = new AgentContainer(rooms, assets, reopenedDb, preset, room);
                var reopenedTurn = ExtensionTestFixtures.ActivatedTurn([reopened.Skill("chat")], ["Workspace"]);
                var resultTask = Run(observe, timeout.Token, reopenedTurn);
                port.Reply(new() { ["id"] = probe.GetString("id"), ["result"] = new JsonObject
                    { ["image"] = new string('1', 64), ["room_vm"] = true } });
                var boot = await requests.Reader.ReadAsync(timeout.Token);
                Assert.AreEqual("container_run", boot.GetString("kind"));
                var mailbox = Path.Combine(root.FullName, "container-runs", boot.GetString("run"), "mailbox.raw");
                WriteHeader(mailbox, new() { ["ready"] = true, ["unlimited_shell"] = true });
                var shell = await ShellRequest(mailbox, timeout.Token);
                Assert.AreEqual("printf fixture", shell.GetString("command"));
                Assert.IsFalse(resultTask.IsCompleted);
                WriteHeader(mailbox, new() { ["id"] = shell.GetString("id"), ["exit_code"] = 0, ["output"] = "fixture" });

                var finished = await resultTask;
                Assert.AreEqual("success", finished.GetString("status"));
                Assert.AreEqual(0, finished.GetInt32("exitCode", -1));
                Assert.AreEqual(key, finished.GetString("dbKey"));
                Assert.AreEqual(started.GetString("assetUrl"), finished.GetString("assetUrl"));
                Assert.AreEqual("success", JsonValues.ParseObject(db.Get(key)!).GetString("status"));
                Assert.IsTrue(JsonNode.DeepEquals(finished, await Run(observe, timeout.Token)));
                Assert.IsTrue(JsonNode.DeepEquals(finished,
                    await Run($"return (await (await api.Skills.open('minirp://skills/minirp.api/workspace')).shellJobs.current()).find(job => job.dbKey === {JsonSerializer.Serialize(key)});", timeout.Token)));

                var restored = await Run($"return (await (await api.Skills.open('minirp://skills/minirp.api/workspace')).shellJobs.current()).find(job => job.dbKey === {JsonSerializer.Serialize(legacyKey)});", timeout.Token);
                Assert.AreEqual(legacyKey, restored.GetString("dbKey"));
                Assert.AreEqual("failed", restored.GetString("status"));
                StringAssert.Contains(restored.GetString("error"), "interrupted");
            }
            finally
            {
                timeout.Cancel();
                await rooms.Shutdown();
            }
        }
        finally { root.Delete(true); }
    }

    private static void WriteHeader(string mailbox, JsonObject value)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonValues.Serialize(value));
        Array.Resize(ref bytes, 64 * 1024);
        using var file = File.Open(mailbox, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        file.Write(bytes);
    }

    private static async Task<JsonObject> ShellRequest(string mailbox, CancellationToken token)
    {
        await using var file = File.Open(mailbox, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var header = new byte[64 * 1024];
        while (true)
        {
            await file.ReadExactlyAsync(header, token);
            var length = Array.IndexOf(header, (byte)0);
            try
            {
                if (length > 0 && JsonNode.Parse(header.AsSpan(0, length)) is JsonObject request &&
                    request.GetString("op") == "shell") return request;
            }
            catch (JsonException) { }
            file.Position = 0;
            await Task.Delay(10, token);
        }
    }
}
