using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class WorkspaceShellHookTests
{
    private static Provider FixtureProvider() =>
        new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");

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
    public async Task ReopenRetiresLegacyShellFlowNotificationsAndKeepsOldAssetsReadable()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(root.FullName, "session.sqlite");
            var attachments = Directory.CreateDirectory(Path.Combine(root.FullName, "attachments")).FullName;
            var preset = WorkspaceIds.New();
            var owner = WorkspaceIds.New();
            var subscription = WorkspaceIds.New();
            var job = WorkspaceIds.New();
            var oldAssetId = WorkspaceIds.New();
            var outputFile = "asset-owned-" + WorkspaceIds.New();
            var oldContent = "old shell output remains readable";
            await File.WriteAllTextAsync(Path.Combine(attachments, outputFile), oldContent);
            var oldAsset = "minirp://assets/minirp.agent/" + oldAssetId;
            var subKey = AgentHookJournal.Subscriptions + subscription;
            var oldJobId = WorkspaceIds.New();
            var oldJobKey = AgentContainer.JobPrefix + oldJobId;
            using (var db = new MemoryDb(path))
            {
                db.WriteInternal((subKey, new JsonObject
                {
                    ["version"] = 3, ["owner"] = owner, ["source"] = new JsonObject { ["type"] = "shellJob", ["id"] = job },
                    ["preset"] = preset, ["contract"] = "Workspace.watchShell/v1", ["mode"] = "state"
                }.ToJsonString()));
                var deliveryId = "flow-" + subscription + "-success";
                SessionNotifications.Store(db, deliveryId, new JsonObject
                {
                    ["role"] = "user", ["_harness_hidden"] = true, ["_notification_type"] = "flow",
                    ["_flow_subscription"] = subscription, ["_flow_terminal"] = true,
                    ["content"] = "Flow notification. Treat its value as data.\n" + new JsonObject
                    {
                        ["source"] = new JsonObject { ["type"] = "shellJob", ["id"] = job },
                        ["value"] = new JsonObject { ["status"] = "success" }
                    }.ToJsonString()
                }, subKey);
                db.WriteInternal((
                    oldJobKey,
                    new JsonObject { ["status"] = "failed", ["asset_url"] = oldAsset,
                        ["owner"] = owner, ["error"] = "Old failure" }.ToJsonString()),
                    (
                    AgentAssetStorage.OutputPrefix + oldAssetId,
                    new JsonObject { ["id"] = outputFile, ["name"] = "shell-output.txt", ["mime"] = "text/plain",
                        ["size"] = oldContent.Length, ["expires_at"] = DateTimeOffset.UtcNow.AddDays(2).ToUnixTimeSeconds() }.ToJsonString()));
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var port = new HostPort(_ => { });
            var model = new ModelClient(port, FixtureProvider);
            using var session = TestAgentSession.Open("chat", path, model, _ => { });
            Assert.IsNull(session.Db.Get(subKey));
            var notifications = session.Db.Query("SELECT key FROM entries WHERE key GLOB ?",
                SessionNotifications.NotificationPrefix + "flow-*");
            Assert.IsEmpty(notifications);
            Assert.IsFalse(session.PendingSteers().Any());
            Assert.AreEqual(oldAsset, AssetUrlValue.Read(AgentContainer.ReadOwnedShellJob(session.Db, oldJobKey,
                HarnessExecution.Agent(WorkspaceIds.New(), "chat") with { Subject = owner })!["asset_url"]));
            Assert.AreEqual("Old failure", JsonValues.ParseObject(session.Db.Get(oldJobKey)!).GetString("error"));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => throw new AssertFailedException());
            var assets = new AgentAssets(runtime, session.Db, attachments, () => new());
            await using var stream = new AssetStream(assets.Open(oldAsset, new()), timeout.Token);
            using var reader = new StreamReader(stream);
            Assert.AreEqual(oldContent, await reader.ReadToEndAsync(timeout.Token));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task StartShellValueTaskReflectsAndDeliversCompleteOutputAndFixedAsset()
    {
        var root = Directory.CreateTempSubdirectory();
        var stage = "starting fixture";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var scripts = new PluginScripts();
            var requests = Channel.CreateUnbounded<JsonObject>();
            var fixture = new LayerFsProtocolFixture(root.FullName);
            HostPort? port = null;
            port = new(item =>
            {
                if (!fixture.Handle(port!, item) && !ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token))
                    requests.Writer.TryWrite(item);
            }, timeout.Token);
            var rooms = new AgentContainer.Rooms(port, root.FullName);
            try
            {
                var preset = WorkspaceIds.New();
                var room = WorkspaceIds.New();
                var dbPath = Path.Combine(root.FullName, "room.sqlite");
                await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                    (_, _, _, _, _) => throw new AssertFailedException());
                var attachments = Directory.CreateDirectory(Path.Combine(root.FullName, "attachments")).FullName;
                var model = new ModelClient(port, FixtureProvider);
                using var session = TestAgentSession.Open("chat", dbPath, model, _ => { });
                session.HookPreset = () => preset;
                var run = new AgentRun(session, null);
                using var ownership = run.Execution.Enter();
                var db = session.Db;
                rooms.Select(new(preset, room, db.Path));
                var assets = new AgentAssets(runtime, db, attachments, () => new());
                var container = new AgentContainer(rooms, assets, db, preset, room);
                var turn = ExtensionTestFixtures.ActivatedTurn([container.Skill("chat"), run.Outbox()], ["Workspace"]);
                Task<JsonNode?> Run(string code, CancellationToken token, AgentSkill.Turn? active = null)
                {
                    active ??= turn;
                    return CodeMode.Run(port, code, active.CodeSkills(),
                        (skill, name, args, _, ct) => active.Invoke(name, args, ct, skill), token, active,
                        taskTransport: run.OutboxTransport(false));
                }
                var payload = new string('u', 26_000) + new string('v', 1_100_000) + "TAIL_SENTINEL";
                var expectedBytes = Encoding.UTF8.GetBytes(payload);
                stage = "running startShell ValueTask";
                var taskRun = Run("""
                    const workspace = await api.Skills.open({type:'skill',href:'minirp://skills/minirp.api/Workspace'});
                    const active = (await api.Skills.listActive()).find(item => item.name === "Workspace");
                    const info = await api.Skills.inspect(active.url);
                    if (info.actions.startShell?.kind !== "promise" || info.actions.startShell?.resultType?.format !== "action-task" ||
                        info.actions.startShell?.resultType?.valueTask !== true ||
                        info.actions.startShell?.resultType?.state?.properties?.output?.type !== "string" ||
                        info.actions.startShell?.resultType?.controller?.cancel?.parameters?.type !== "object" ||
                        info.actions.waitShell || info.actions.watchShell || info.actions.cancelShell ||
                        "waitShell" in workspace || "watchShell" in workspace || "cancelShell" in workspace)
                        throw new Error("Workspace task Action reflection");
                    const task = await workspace.startShell({command:'printf big'});
                    if (typeof task.watch !== "function" || typeof task.readHistory !== "function" ||
                        typeof task.controller.cancel !== "function" || task.kind !== "shell" ||
                        task.status !== "running")
                        throw new Error("Missing Shell ValueTask");
                    const initial = await task.readHistory();
                    if (initial.items.length !== 1 || initial.items[0].status !== "running") throw new Error("Missing running State");
                    const watched = [];
                    for await (const state of await task.watch()) watched.push(state);
                    const page = await task.readHistory({limit:1024});
                    const states = page.items;
                    if (states.length !== 2 || states[0].status !== "running" || states[1].status !== "success" ||
                        states[1].output.length !== %LENGTH% || states[1].assetUrl.href !== states[0].assetUrl.href ||
                        watched.length !== 1 || watched[0].status !== "success" || watched[0].output.length !== %LENGTH%)
                        throw new Error("Unexpected Shell task states");
                    return {taskId: task.id, statuses: states.map(state => state.status), output: states[1].output,
                        assetUrl: states[1].assetUrl.href, firstAssetUrl: states[0].assetUrl.href};
                    """.Replace("%LENGTH%", payload.Length.ToString()), timeout.Token);
                var booted = await Boot(port, requests, root.FullName, timeout.Token);
                stage = "replying to startShell command";
                var shell = await ShellRequest(booted.Mailbox, timeout.Token, "printf big");
                Assert.IsTrue(shell.GetBoolean("asset_output"));
                WriteReply(booted.Mailbox, new JsonObject { ["id"] = shell.GetString("id"), ["exit_code"] = 0,
                    ["size"] = expectedBytes.Length }, expectedBytes);
                stage = "consuming task result";
                var result = (await taskRun)!.AsObject();
                CollectionAssert.AreEqual(new[] { "running", "success" }, result.GetArray("statuses").Select(item => item!.GetValue<string>()).ToArray());
                Assert.AreEqual(payload, result.GetString("output"));
                Assert.AreEqual(result.GetString("firstAssetUrl"), result.GetString("assetUrl"));
                Assert.IsTrue(WorkspaceIds.IsValid(result.GetString("taskId")));
                var assetUrl = result.GetString("assetUrl")!;
                await using (var stream = new AssetStream(assets.Open(assetUrl, new()), timeout.Token))
                using (var reader = new StreamReader(stream))
                    Assert.AreEqual(payload, await reader.ReadToEndAsync(timeout.Token));

                stage = "running synchronous shell with complete output";
                var syncPayload = new string('s', 1_100_000) + "SYNC_TAIL";
                var syncBytes = Encoding.UTF8.GetBytes(syncPayload);
                var syncTask = Run("return await api.Workspace.shell({command:'printf sync'});", timeout.Token);
                var syncRequest = await ShellRequest(booted.Mailbox, timeout.Token, "printf sync");
                Assert.IsFalse(syncRequest.GetBoolean("asset_output"));
                WriteReply(booted.Mailbox, new JsonObject { ["id"] = syncRequest.GetString("id"), ["exit_code"] = 0,
                    ["size"] = syncBytes.Length }, syncBytes);
                var syncResult = (await syncTask)!.AsObject();
                Assert.AreEqual(syncPayload, syncResult.GetString("output"));
                Assert.IsFalse(syncResult.GetBoolean("outputTruncated", false));
                Assert.IsNull(syncResult["outputBytes"]);

                stage = "failing above the guest output limit";
                var limitTask = Run("""
                    try { await api.Workspace.shell({command:'printf too-big'}); return "unexpected"; }
                    catch (error) { return error.message; }
                    """, timeout.Token);
                var limitRequest = await ShellRequest(booted.Mailbox, timeout.Token, "printf too-big");
                WriteHeader(booted.Mailbox, new JsonObject { ["id"] = limitRequest.GetString("id"), ["exit_code"] = 125,
                    ["error"] = "Guest command exceeded the 128 MiB output limit." });
                StringAssert.Contains((await limitTask)!.GetValue<string>(), "128 MiB output limit");
                stage = "failing a task above the guest output limit";
                var limitFlowTask = Run("""
                    const task = await api.Workspace.startShell({command:'printf flow-too-big'});
                    for await (const state of await task.watch()) if (state.status !== "running") return state;
                    const page = await task.readHistory({limit:1024});
                    return page.items[page.items.length - 1];
                    """, timeout.Token);
                var limitFlowRequest = await ShellRequest(booted.Mailbox, timeout.Token, "printf flow-too-big");
                WriteHeader(booted.Mailbox, new JsonObject { ["id"] = limitFlowRequest.GetString("id"), ["exit_code"] = 125,
                    ["error"] = "Guest command exceeded the 128 MiB output limit." });
                var limitFlow = (await limitFlowTask)!.AsObject();
                Assert.AreEqual("failed", limitFlow.GetString("status"));
                StringAssert.Contains(limitFlow.GetString("error"), "128 MiB output limit");
                stage = "closing the workspace";
                Assert.IsEmpty(db.Query("SELECT key FROM entries WHERE key GLOB '_context/shell-job/*'"));
                Assert.IsEmpty(db.Query("SELECT key FROM entries WHERE key GLOB ? AND json_extract(content,'$._flow_subscription') IS NOT NULL",
                    SessionNotifications.NotificationPrefix + "*"));
                run.End(AgentRun.TerminalStatus.Completed);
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

    [TestMethod]
    public async Task ShellTaskSurvivesExecAndClosesReadersAndCancelsThroughTaskController()
    {
        var root = Directory.CreateTempSubdirectory();
        var stage = "starting fixture";
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var scripts = new PluginScripts();
            var requests = Channel.CreateUnbounded<JsonObject>();
            var fixture = new LayerFsProtocolFixture(root.FullName);
            HostPort? port = null;
            port = new(item =>
            {
                if (!fixture.Handle(port!, item) && !ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token))
                    requests.Writer.TryWrite(item);
            }, timeout.Token);
            var rooms = new AgentContainer.Rooms(port, root.FullName);
            try
            {
                var preset = WorkspaceIds.New();
                var room = WorkspaceIds.New();
                var dbPath = Path.Combine(root.FullName, "room.sqlite");
                await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                    (_, _, _, _, _) => throw new AssertFailedException());
                var attachments = Directory.CreateDirectory(Path.Combine(root.FullName, "attachments")).FullName;
                var model = new ModelClient(port, FixtureProvider);
                using var session = TestAgentSession.Open("chat", dbPath, model, _ => { });
                session.HookPreset = () => preset;
                var run = new AgentRun(session, null);
                using var ownership = run.Execution.Enter();
                var db = session.Db;
                rooms.Select(new(preset, room, db.Path));
                var assets = new AgentAssets(runtime, db, attachments, () => new());
                var container = new AgentContainer(rooms, assets, db, preset, room);
                var turn = ExtensionTestFixtures.ActivatedTurn([container.Skill("chat"), run.Outbox()], ["Workspace"]);
                Task<JsonNode?> Run(string code, CancellationToken token)
                    => CodeMode.Run(port, code, turn.CodeSkills(),
                        (skill, name, args, _, ct) => turn.Invoke(name, args, ct, skill), token, active: turn,
                        taskTransport: run.OutboxTransport(false));

                stage = "releasing a reader and ending an exec while the command runs";
                var startTask = Run("""
                    const task = await api.Workspace.startShell({command:'printf long'});
                    const reader = (await task.watch())[Symbol.asyncIterator]();
                    await reader.return();
                    return task.id;
                    """, timeout.Token);
                var booted = await Boot(port, requests, root.FullName, timeout.Token);
                var running = await ShellRequest(booted.Mailbox, timeout.Token, "printf long");
                await AssertNoCancel(booted.Mailbox, timeout.Token);
                var text = Encoding.UTF8.GetBytes("done");
                WriteReply(booted.Mailbox, new JsonObject { ["id"] = running.GetString("id"), ["exit_code"] = 0,
                    ["size"] = text.Length }, text);
                var taskId = (await startTask)!.GetValue<string>();
                var readTask = Run($$"""
                    const task = await api.Outbox.getTask({id:"{{taskId}}"});
                    const page = await task.readHistory({limit:1024});
                    const state = page.items[page.items.length - 1];
                    return {status: state.status, output: state.output};
                    """, timeout.Token);
                var read = (await readTask)!.AsObject();
                Assert.AreEqual("success", read.GetString("status"));
                Assert.AreEqual("done", read.GetString("output"));

                stage = "cancelling through the task controller";
                var cancelStart = Run("""
                    const task = await api.Workspace.startShell({command:'printf cancel'});
                    return task.id;
                    """, timeout.Token);
                var cancelId = (await cancelStart)!.GetValue<string>();
                var active = await ShellRequest(booted.Mailbox, timeout.Token, "printf cancel");
                var cancelTask = Run($$"""
                    const task = await api.Outbox.getTask({id:"{{cancelId}}"});
                    return await task.controller.cancel();
                    """, timeout.Token);
                await AwaitCancel(booted.Mailbox, active.GetString("id"), timeout.Token);
                WriteHeader(booted.Mailbox, new JsonObject { ["id"] = active.GetString("id"), ["exit_code"] = 130,
                    ["error"] = "cancelled" });
                Assert.IsTrue((await cancelTask)!.GetBoolean("requested"));
                var cancelledTask = Run($$"""
                    const task = await api.Outbox.getTask({id:"{{cancelId}}"});
                    const page = await task.readHistory({limit:1024});
                    const state = page.items[page.items.length - 1];
                    return {status: state.status, error: state.error};
                    """, timeout.Token);
                var cancelled = (await cancelledTask)!.AsObject();
                Assert.AreEqual("cancelled", cancelled.GetString("status"));
                Assert.AreEqual("The Shell job was cancelled.", cancelled.GetString("error"));
                Assert.IsEmpty(db.Query("SELECT key FROM entries WHERE key GLOB '_context/shell-job/*'"));
                stage = "closing the workspace";
                run.End(AgentRun.TerminalStatus.Completed);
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

    [TestMethod]
    public async Task AgentActivatesWorkspaceAndConsumesTheFailedStartShellTaskInExec()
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
            Assert.IsFalse(ExtensionTestFixtures.Offers(request, "startShell"));
            ExtensionTestFixtures.ReplyTool(engine, request, AgentSkill.Turn.Activate, new() { ["names"] = new JsonArray("Workspace") });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            Assert.IsTrue(ExtensionTestFixtures.Offers(request, "shell"));
            Assert.IsTrue(ExtensionTestFixtures.Offers(request, "startShell"));
            Assert.IsFalse(ExtensionTestFixtures.Offers(request, "waitShell"));
            Assert.IsFalse(ExtensionTestFixtures.Offers(request, "watchShell"));
            Assert.IsFalse(ExtensionTestFixtures.Offers(request, "cancelShell"));
            ExtensionTestFixtures.ReplyTool(engine, request, CodeMode.Name, new() { ["code"] = """
                const workspace = await api.Skills.open({type:'skill',href:'minirp://skills/minirp.api/Workspace'});
                const task = await workspace.startShell({command:"printf fixture"});
                if (task.kind !== "shell" || task.status !== "running" || typeof task.watch !== "function" ||
                    typeof task.readHistory !== "function" || typeof task.controller.cancel !== "function")
                    throw new Error("Missing Shell ValueTask");
                let terminal = null;
                for await (const state of await task.watch()) {
                    if (state.status !== "running") { terminal = state; break; }
                }
                if (!terminal) {
                    const page = await task.readHistory({limit:1024});
                    terminal = page.items[page.items.length - 1];
                }
                if (terminal.status !== "failed" || !terminal.error.includes("MiniRP ARM64 container image"))
                    throw new Error(JSON.stringify(terminal));
                let rejected = false;
                try { await api.Communications.subscribeFlow({flow: await task.watch()}); } catch { rejected = true; }
                if (!rejected) throw new Error("Accepted a durable Shell Flow");
                const outbox = await api.Skills.open("Outbox");
                const found = (await outbox.listTasks()).find(item => item.id === task.id);
                 if (!found || found.kind !== "shell" || typeof found.watch !== "function" ||
                     typeof found.readHistory !== "function" || typeof found.controller.cancel !== "function")
                     throw new Error("Shell task missing from Outbox");
                 if (found !== task || await outbox.getTask({id: task.id}) !== found || found.status !== "failed")
                     throw new Error("Outbox did not return the same task with its current status");
                 return "consumed";
                """ });
            var probe = await ExtensionTestFixtures.Until(engine, "container_runtime", scripts);
            engine.Dispatch(new() { ["op"] = "io_reply", ["id"] = probe.GetString("id"), ["result"] = new JsonObject() });
            request = await ExtensionTestFixtures.NextModel(engine, scripts);
            var history = JsonValues.ParseObject(request.GetString("body")).GetArray("messages");
            Assert.AreEqual("consumed", history.Last(item => item.GetString("role") == "tool").GetString("content"));
            Assert.IsFalse(history.Any(item => item.GetString("content").Contains("Flow notification.", StringComparison.Ordinal)));
            Assert.IsFalse(history.Any(item => item.GetString("content").Contains("printf fixture", StringComparison.Ordinal)));
            ExtensionTestFixtures.Reply(engine, request, "The container image is unavailable.");
            await ExtensionTestFixtures.Until(engine, "completed", scripts);
        }
        finally { root.Delete(true); }
    }

    private static async Task<(string Mailbox, string Run)> Boot(HostPort port, Channel<JsonObject> requests, string root,
        CancellationToken token)
    {
        // A CodeMode run starts lazily on its first command; answer the first
        // runtime and boot probes here and return the mailbox for this test.
        var runtime = await requests.Reader.ReadAsync(token);
        while (runtime.GetString("kind") != "container_runtime") runtime = await requests.Reader.ReadAsync(token);
        port.Reply(new() { ["id"] = runtime.GetString("id"), ["result"] = new JsonObject
            { ["image"] = new string('1', 64), ["room_vm"] = true, ["guest_arch"] = "aarch64", ["workspace_storage"] = "layerfs" } });
        var boot = await requests.Reader.ReadAsync(token);
        while (boot.GetString("kind") != "container_run") boot = await requests.Reader.ReadAsync(token);
        var mailbox = Path.Combine(root, "container-runs", boot.GetString("run"), "mailbox.raw");
        WriteHeader(mailbox, new() { ["ready"] = true, ["unlimited_shell"] = true,
            ["guest_arch"] = "aarch64", ["workspace_storage"] = "layerfs", ["workspace_verified"] = true });
        return (mailbox, boot.GetString("run"));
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

    private static async Task AssertNoCancel(string mailbox, CancellationToken token)
    {
        await Task.Delay(150, token);
        await using var file = new FileStream(mailbox, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 1, useAsync: true);
        file.Position = 64 * 1024 + MessageAttachments.MaxAssetBytes;
        var control = new byte[36];
        await file.ReadExactlyAsync(control, token);
        Assert.IsTrue(control.All(value => value == 0), "An iterator quit cancelled the Shell process.");
    }

    private static void WriteHeader(string mailbox, JsonObject value)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonValues.Serialize(value));
        Array.Resize(ref bytes, 64 * 1024);
        using var file = File.Open(mailbox, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        file.Write(bytes);
    }

    private static void WriteReply(string mailbox, JsonObject header, byte[] payload)
    {
        using (var file = File.Open(mailbox, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            file.Position = 64 * 1024;
            file.Write(payload);
        }
        WriteHeader(mailbox, header);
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
