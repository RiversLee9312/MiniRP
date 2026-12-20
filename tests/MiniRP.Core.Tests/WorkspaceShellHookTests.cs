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
    public void ReopenMigratesLegacyShellOutputAndKeepsTheOriginalReceipt()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var owner = HarnessExecution.Agent(WorkspaceIds.New(), "ChatAgent");
            var id = WorkspaceIds.New();
            var key = AgentContainer.JobPrefix + id;
            var backup = AgentContainer.JobRollbackPrefix + id;
            const string address = "minirp://assets/minirp.agent/fixture-output";
            var original = new JsonObject { ["status"] = "failed", ["asset_url"] = address,
                ["owner"] = owner.Subject, ["error"] = "Fixture error" }.ToJsonString();
            using (var previous = new MemoryDb(path)) previous.WriteInternal((key, original));
            using var db = new MemoryDb(path);
            Assert.AreEqual(address, AssetUrlValue.Read(AgentContainer.ReadOwnedShellJob(db, key, owner)!["asset_url"]));
            Assert.IsNull(AgentContainer.ReadOwnedShellJob(db, key, HarnessExecution.Agent(WorkspaceIds.New(), "ChatAgent")));
            AgentContainer.RecoverJobs(db);
            var migrated = db.Get(key)!;
            var saved = JsonValues.ParseObject(migrated);
            Assert.AreEqual(address, AssetUrlValue.Read(saved["asset_url"]));
            Assert.AreEqual(address, AssetUrlValue.Read(AgentContainer.ShellJobValue(saved, id)["assetUrl"]));
            Assert.AreEqual("Fixture error", saved.GetString("error"));
            Assert.AreEqual(original, db.Get(backup));
            var revision = db.Query("SELECT revision FROM entries WHERE key=?", key).Single()["revision"];
            AgentContainer.RecoverJobs(db);
            Assert.AreEqual(migrated, db.Get(key));
            Assert.AreEqual(revision, db.Query("SELECT revision FROM entries WHERE key=?", key).Single()["revision"]);
        }
        finally { root.Delete(true); }
    }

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
            Assert.IsTrue(ExtensionTestFixtures.Offers(request, "waitShell"));
            ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
                const workspace = await api.Skills.open({type:'skill',href:'minirp://skills/minirp.api/Workspace'});
                const {id} = await workspace.startShell({command:"printf fixture"});
                const flow = workspace.watchShell({id});
                const receipt = await api.Communications.subscribeFlow({flow});
                const duplicate = await api.Communications.subscribeFlow({flow});
                if (receipt.id !== duplicate.id) throw new Error("Duplicate Shell subscription");
                return await workspace.waitShell({id});
                """ });
            var probe = await ExtensionTestFixtures.Until(engine, "container_runtime", scripts);
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = probe.GetString("id"), ["result"] = new JsonObject() });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            var result = JsonValues.ParseObject(history.Last(item => item.GetString("role") == "tool").GetString("content"));
            Assert.AreEqual("failed", result.GetString("status"));
            StringAssert.Contains(result.GetString("error"), "MiniRP ARM64 container image");
            Assert.IsTrue(WorkspaceIds.IsValid(result.GetString("id")));
            Assert.IsTrue(history.Any(item => item.GetString("content").Contains("Flow notification.", StringComparison.Ordinal)));
            ExtensionTestFixtures.Reply(engine, request, "The container image is unavailable.");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task CancellingAReadLeavesTheJobRunningAndReopenedSessionsObserveItsCompletion()
    {
        var root = Directory.CreateTempSubdirectory();
        var stage = "opening workspace";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var scripts = new PluginScripts();
            var requests = Channel.CreateUnbounded<JsonObject>();
            var fixture = new LayerFsProtocolFixture(root.FullName);
            HostPort? port = null;
            port = new(item =>
            {
                if (!fixture.Handle(port!, item) && !ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)) requests.Writer.TryWrite(item);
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

                var started = await Run("return await api.Workspace.startShell({command:'printf fixture'});", timeout.Token);
                stage = "observing the initial job";
                var id = WorkspaceIds.Require(started.GetString("id"));
                var key = AgentContainer.JobPrefix + id;
                var persisted = JsonValues.ParseObject(db.Get(key)!);
                Assert.AreEqual("running", persisted.GetString("status"));
                Assert.AreEqual(AssetUrlValue.Read(started!["output"]), AssetUrlValue.Read(persisted["asset_url"]));
                var input = new JsonObject { ["id"] = id };
                var observe = $$"""
                    const {watchShell} = await api.Skills.open({type:'skill',href:'minirp://skills/minirp.api/Workspace'});
                    for await (const state of watchShell({id:{{JsonSerializer.Serialize(id)}}}))
                        if (state.status !== 'running') return state;
                    """;

                var probe = await requests.Reader.ReadAsync(timeout.Token);
                Assert.AreEqual("container_runtime", probe.GetString("kind"));
                using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                using var waitCancelled = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
                var waitingForResult = turn.Invoke("waitShell", input, waitCancelled.Token, "Workspace");
                Assert.IsFalse(waitingForResult.IsCompleted);
                waitCancelled.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(() => waitingForResult);
                Assert.AreEqual("running", JsonValues.ParseObject(db.Get(key)!).GetString("status"));
                using (var flow = new FlowSession(_ => throw new AssertFailedException(), container.Workspace.WatchShell))
                {
                    JsonArray Read(int requestId) => new(new JsonObject
                    {
                        ["id"] = requestId, ["reader"] = 1, ["mode"] = "state",
                        ["source"] = new JsonObject { ["type"] = "shellJob", ["id"] = id }
                    });
                    var initial = await flow.Register(Read(1));
                    await flow.Drain(initial, timeout.Token);
                    Assert.AreEqual("running", initial.Single().GetObject("value").GetString("status"));
                    var replies = await flow.Register(Read(2));
                    var waiting = flow.Drain(replies, cancelled.Token);
                    Assert.IsFalse(waiting.IsCompleted);
                    cancelled.Cancel();
                    await Assert.ThrowsAsync<OperationCanceledException>(() => waiting);
                }
                using var unrelated = new MemoryDb(Path.Combine(root.FullName, "other.sqlite"));
                var other = new AgentContainer(rooms, assets, unrelated, preset, room);
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => other.Workspace.WatchShell(id));
                using (HarnessExecution.Agent(WorkspaceIds.New(), "chat").Enter())
                {
                    Assert.ThrowsExactly<UnauthorizedAccessException>(() => container.Workspace.WatchShell(id));
                    await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => turn.Invoke("waitShell", input, timeout.Token, "Workspace"));
                    await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => turn.Invoke("cancelShell", input, timeout.Token, "Workspace"));
                }

                using var reopenedDb = new MemoryDb(db.Path);
                stage = "waiting for the guest command";
                var reopened = new AgentContainer(rooms, assets, reopenedDb, preset, room);
                var reopenedTurn = ExtensionTestFixtures.ActivatedTurn([reopened.Skill("chat")], ["Workspace"]);
                var resultTask = Run(observe, timeout.Token, reopenedTurn);
                var waitTask = reopenedTurn.Invoke("waitShell", input, timeout.Token, "Workspace");
                var watchTerminal = $$"""
                    const workspace = await api.Skills.open('Workspace');
                    let states = [];
                    for await (const state of workspace.watchShell({id:{{JsonSerializer.Serialize(id)}}})) states.push(state.status);
                    return states;
                    """;
                port.Reply(new() { ["id"] = probe.GetString("id"), ["result"] = new JsonObject
                    { ["image"] = new string('1', 64), ["room_vm"] = true, ["guest_arch"] = "aarch64", ["workspace_storage"] = "layerfs" } });
                var boot = await requests.Reader.ReadAsync(timeout.Token);
                Assert.AreEqual("container_run", boot.GetString("kind"));
                var mailbox = Path.Combine(root.FullName, "container-runs", boot.GetString("run"), "mailbox.raw");
                WriteHeader(mailbox, new() { ["ready"] = true, ["unlimited_shell"] = true,
                    ["guest_arch"] = "aarch64", ["workspace_storage"] = "layerfs", ["workspace_verified"] = true });
                var shell = await ShellRequest(mailbox, timeout.Token);
                Assert.AreEqual("printf fixture", shell.GetString("command"));
                Assert.IsFalse(resultTask.IsCompleted);
                WriteHeader(mailbox, new() { ["id"] = shell.GetString("id"), ["exit_code"] = 0, ["output"] = "fixture" });

                stage = "consuming terminal readers";
                var finished = await resultTask;
                Assert.AreEqual("success", finished.GetString("status"));
                Assert.AreEqual(0, finished.GetInt32("exitCode", -1));
                Assert.AreEqual(id, finished.GetString("id"));
                Assert.AreEqual(started.GetObject("output").GetString("href"), finished.GetObject("assetUrl").GetString("href"));
                Assert.IsTrue(JsonNode.DeepEquals(finished, await waitTask));
                Assert.IsTrue(JsonNode.DeepEquals(finished, await reopenedTurn.Invoke("waitShell", input, timeout.Token, "Workspace")));
                Assert.IsFalse((await reopenedTurn.Invoke("cancelShell", input, timeout.Token, "Workspace")).GetBoolean("requested"));
                CollectionAssert.AreEqual(new[] { "success" }, (await Run(watchTerminal, timeout.Token, reopenedTurn))!
                    .AsArray().Select(item => item!.GetValue<string>()).ToArray());
                Assert.AreEqual("success", JsonValues.ParseObject(db.Get(key)!).GetString("status"));
                Assert.IsTrue(JsonNode.DeepEquals(finished, await Run(observe, timeout.Token)));
                AgentContainer.RecoverJobs(reopenedDb);
                var restored = JsonValues.ParseObject(reopenedDb.Get(legacyKey)!);
                Assert.AreEqual("interrupted", restored.GetString("status"));
                StringAssert.Contains(restored.GetString("error"), "interrupted");

                var retry = await reopenedTurn.Invoke("startShell", new() { ["command"] = "printf cancelled fixture" }, timeout.Token, "Workspace");
                stage = "waiting for the cancellable guest command";
                var retryId = new JsonObject { ["id"] = retry.GetString("id") };
                var running = await ShellRequest(mailbox, timeout.Token, "printf cancelled fixture");
                Assert.AreEqual("printf cancelled fixture", running.GetString("command"));
                Assert.IsTrue((await reopenedTurn.Invoke("cancelShell", retryId, timeout.Token, "Workspace")).GetBoolean("requested"));
                Assert.IsFalse((await reopenedTurn.Invoke("cancelShell", retryId, timeout.Token, "Workspace")).GetBoolean("requested"));
                stage = "acknowledging cancellation in the guest";
                await AwaitCancel(mailbox, running.GetString("id"), timeout.Token);
                WriteHeader(mailbox, new() { ["id"] = running.GetString("id"), ["exit_code"] = 130, ["error"] = "cancelled" });
                var cancelledResult = await reopenedTurn.Invoke("waitShell", retryId, timeout.Token, "Workspace");
                Assert.AreEqual("cancelled", cancelledResult.GetString("status"));
                Assert.IsTrue(JsonNode.DeepEquals(cancelledResult, await turn.Invoke("waitShell", retryId, timeout.Token, "Workspace")));
                stage = "closing the workspace";
            }
            finally
            {
                timeout.Cancel();
                await rooms.Shutdown();
            }
        }
        catch (OperationCanceledException error)
        {
            throw new AssertFailedException($"Shell fixture timed out while {stage}.", error);
        }
        finally
        {
            try { root.Delete(true); }
            catch (IOException) when (stage != "closing the workspace") { /* Preserve the failure that interrupted fixture cleanup. */ }
        }
    }

    private static async Task AwaitCancel(string mailbox, string requestId, CancellationToken token)
    {
        await using var file = new FileStream(mailbox, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1, useAsync: true);
        var control = new byte[Encoding.ASCII.GetByteCount(requestId)];
        do
        {
            file.Position = 64 * 1024 + MessageAttachments.MaxAssetBytes;
            await file.ReadExactlyAsync(control, token);
            if (Encoding.ASCII.GetString(control) == requestId) return;
            await Task.Delay(10, token);
        } while (true);
    }

    private static void WriteHeader(string mailbox, JsonObject value)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonValues.Serialize(value));
        Array.Resize(ref bytes, 64 * 1024);
        using var file = File.Open(mailbox, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        file.Write(bytes);
    }

    private static async Task<JsonObject> ShellRequest(string mailbox, CancellationToken token, string command = "printf fixture")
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
                    request.GetString("op") == "shell" && request.GetString("command") == command) return request;
            }
            catch (JsonException) { }
            file.Position = 0;
            await Task.Delay(10, token);
        }
    }
}
