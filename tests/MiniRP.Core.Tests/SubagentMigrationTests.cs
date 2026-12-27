using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;
using static MiniRP.Core.Tests.ExtensionTestFixtures;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class SubagentMigrationTests
{
    [TestMethod]
    public async Task ChatSessionOwnsAndControlsPrivateSubagents()
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-chat-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "chat", ["text"] = "Delegate a check." });
            var chat = await NextModel(engine, scripts);
            StringAssert.Contains(chat.GetString("body"), "Subagents", "ChatAgent must see the Subagents Skill.");
            ReplyTool(engine, chat, "activateSkill", new() { ["name"] = "Subagents" });
            var activated = await NextModel(engine, scripts);
            Assert.IsTrue(Offers(activated, "subagentSpawn"), activated.GetString("body")[..Math.Min(800, activated.GetString("body").Length)]);
            ReplyTool(engine, activated, "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["name"] = "Chat worker", ["message"] = "Check the fixture."
            });
            var running = await NextModels(engine, scripts, 2);
            bool IsParent(JsonObject request) => Offers(request, "subagentSpawn");
            static string ReadToolText(JsonObject request) => JsonValues.ParseObject(request.GetString("body"))
                .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content");
            static JsonObject ReadTool(JsonObject request) => JsonValues.ParseObject(ReadToolText(request));
            var parent = running.Single(IsParent);
            var child = running.Single(request => !IsParent(request));
            var worker = ReadTool(parent);
            Assert.AreEqual("subagent", worker.GetString("kind"));
            var run = worker.GetString("id");
            var chatDatabase = SessionFiles.Conversation(engine.Workspace.ChatRoot, "chat");
            var workerId = WorkerId(chatDatabase, run);
            Assert.AreNotEqual(workerId, run);
            var childBody = JsonValues.ParseObject(child.GetString("body"));
            StringAssert.Contains(childBody.GetArray("messages").ToJsonString(), "Check the fixture.");
            var subagents = Path.Combine(Path.GetDirectoryName(chatDatabase)!,
                Path.GetFileNameWithoutExtension(chatDatabase) + ".subagents");
            Assert.AreEqual("temporary", JsonValues.ParseObject(File.ReadAllText(Path.Combine(subagents, workerId, "worker.json"))).GetString("role"));
            var workerDb = Path.Combine(subagents, workerId, "session.sqlite");
            using (var db = MemoryDb.ReadOnly(workerDb))
            {
                var self = JsonValues.ParseObject(db.Get(SubagentCoordinator.WorkerSelfKey)!);
                Assert.AreEqual(workerId, self.GetString("id"));
                Assert.IsFalse(self.GetBoolean("parent_preset_root"));
                Assert.AreEqual("ChatAgent", self.GetString("parent_address"));
                Assert.AreEqual(1, self.GetInt32("depth"));
                Assert.AreNotEqual(workerId, db.Get(AgentRun.Prefix + "session"));
            }

            foreach (var text in new[] { "Chat fixture loaded.", "Checking." })
            {
                Reply(engine, parent, "I will wait for the worker.");
                await Until(engine, "completed", scripts);
                ReplyTool(engine, child, "sendMessage", new() { ["to"] = "ChatAgent", ["text"] = text });
                var continued = await NextModels(engine, scripts, 2);
                parent = continued.Single(IsParent);
                child = continued.Single(request => !IsParent(request));
                var messages = JsonValues.ParseObject(parent.GetString("body")).GetArray("messages");
                Assert.HasCount(1, messages.Where(message => message.GetString("content").Contains(text, StringComparison.Ordinal)).ToArray());
            }
            ReplyTool(engine, parent, "subagentList", new());
            var listed = await NextModel(engine, scripts);
            Assert.AreEqual(workerId, JsonNode.Parse(ReadToolText(listed))!.AsArray().Single()!.GetString("id"));
            ReplyTool(engine, listed, "sendMessage", new() { ["to"] = workerId, ["text"] = "Second task." });
            var second = await NextModels(engine, scripts, 2);
            parent = second.Single(IsParent);
            child = second.Single(request => !IsParent(request));
            var receipt = ReadTool(parent);
            Assert.AreEqual(workerId, receipt.GetString("to"));
            Assert.AreNotEqual(run, receipt.GetString("run"));
            Reply(engine, parent, "Second task started.");
            await Until(engine, "completed", scripts, match: item => item.GetString("agent") == "chat");
            Reply(engine, child, "Worker reply.");
            await Until(engine, "plugin_agent_status", scripts, match: item => item.GetString("status") == "finished");
            var terminalNotice = await NextModel(engine, scripts);
            StringAssert.Contains(terminalNotice.GetString("body"), "subagentRun", StringComparison.Ordinal);
            Assert.IsFalse(terminalNotice.GetString("body").Contains("Worker reply.", StringComparison.Ordinal),
                "Automatic notices must carry only status locators, not the full report.");
            Reply(engine, terminalNotice, "Done.");
            await Until(engine, "completed", scripts, match: item => item.GetString("agent") == "chat");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task LegacyWorkersStayReadOnlyAndDoNotImportGrants()
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-legacy-");
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            var other = workspace.CreatePreset("Other preset");
            workspace.UsePreset(preset);
            var id = WorkspaceIds.New();
            var run = WorkspaceIds.New();
            var archivedId = WorkspaceIds.New();
            var archivedRun = WorkspaceIds.New();
            var pluginRoot = SessionFiles.PluginDirectory(root.FullName, preset);
            var folder = Path.Combine(pluginRoot, id);
            AtomicFile.Write(Path.Combine(folder, "worker.json"), new JsonObject
            {
                ["id"] = id, ["name"] = "Legacy plugin", ["role"] = "plugin",
                ["template"] = AgentTemplate.BaseUrl("plugin"),
                ["status"] = "finished", ["result"] = "Old report",
                ["_run"] = run, ["profile_version"] = 1
            }.ToJsonString());
            File.WriteAllBytes(Path.Combine(folder, "session.sqlite"), new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 });
            var archivedFolder = Path.Combine(pluginRoot, archivedId);
            AtomicFile.Write(Path.Combine(archivedFolder, "worker.json"), new JsonObject
            {
                ["id"] = archivedId, ["name"] = "Archived plugin", ["role"] = "plugin",
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")),
                ["archived"] = true, ["_run"] = archivedRun
            }.ToJsonString());
            AtomicFile.Write(Path.Combine(archivedFolder, "source", "manifest.json"), new JsonObject
                { ["id"] = "draft-" + archivedId }.ToJsonString());
            var existingRollback = new JsonObject { ["saved"] = "keep" }.ToJsonString();
            AtomicFile.Write(Path.Combine(archivedFolder, "worker.json") + ".rollback", existingRollback);
            var port = new HostPort(item => Assert.AreNotEqual("http_request", item.GetString("kind")));
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var database = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, preset));
            using (var db = new MemoryDb(database))
            {
                AgentOutbox.EnsureSessionIdentity(db);
                db.WriteInternal((SubagentCoordinator.RunReceiptKey(run),
                    SubagentCoordinator.RunValue(new(id, run, "Legacy plugin", "finished", "Old report")).ToJsonString()));
            }
            var before = SnapshotDirectory(pluginRoot);
            var model = new ModelClient(port, () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            var pages = new PageSource(port, new LocalPageFetcher(port), () => new());
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider, _ => { }, default);
            var context = new JsonObject { ["agent"] = "preset", ["preset"] = preset };
            var listed = (await coordinator.Execute(context, new() { ["action"] = "subagentList" }, _ => { }, default))!.AsArray();
            var state = listed.Single(item => item!.GetString("id") == id)!.AsObject();
            Assert.AreEqual("finished", state.GetString("status"));
            Assert.AreEqual("Old report", state.GetString("result"));
            Assert.IsTrue(state.GetBoolean("legacy"));
            Assert.IsTrue(state["template"] is JsonObject);
            var archivedState = listed.Single(item => item!.GetString("id") == archivedId)!.AsObject();
            Assert.AreEqual("archived", archivedState.GetString("status"));
            Assert.IsFalse(string.IsNullOrEmpty(archivedState.GetString("result")));
            Assert.IsTrue(archivedState.GetBoolean("legacy"));
            var listedAgain = (await coordinator.Execute(context, new() { ["action"] = "subagentList" }, _ => { }, default))!.AsArray();
            Assert.IsTrue(listedAgain.Single(item => item!.GetString("id") == id)!.GetBoolean("legacy"));
            using (var db = MemoryDb.ReadOnly(database))
            {
                var history = new List<SubagentRunUpdate>();
                await foreach (var item in coordinator.ReadRun(db, preset, new(run), default)) history.Add(item);
                var report = history.Single();
                Assert.AreEqual(new SubagentRunUpdate(id, run, "Legacy plugin", "finished", "Old report"), report);
                var archivedHistory = new List<SubagentRunUpdate>();
                await foreach (var item in coordinator.ReadRun(db, preset, new(archivedRun), default)) archivedHistory.Add(item);
                var archivedReport = archivedHistory.Single();
                Assert.AreEqual(archivedId, archivedReport.Id);
                Assert.AreEqual(archivedRun, archivedReport.Run);
                Assert.AreEqual("archived", archivedReport.Status);
                Assert.IsFalse(string.IsNullOrEmpty(archivedReport.Result));
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => coordinator.WatchRun(db, other, run));
                var branch = Path.Combine(root.FullName, "legacy-branch.sqlite");
                using (var source = new MemoryDb(database)) source.SnapshotSession(branch, branchHistory: true);
                using var branchDb = new MemoryDb(branch);
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => coordinator.WatchRun(branchDb, preset, run));
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                    coordinator.CancelRun(branchDb, preset, new(run), default));
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                    coordinator.CancelRun(db, preset, new(run), default));
            }
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(context, new() { ["action"] = "subagentResume", ["id"] = id }, _ => { }, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(context, new() { ["action"] = "subagentArchive", ["id"] = id }, _ => { }, default));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(context, new() { ["action"] = "subagentArchive", ["id"] = archivedId }, _ => { }, default));
            Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                coordinator.TrySendToSubagent(database, preset, "PresetAgent", id, "Wake.", null, out _));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(context, new() { ["action"] = "subagentSpawn",
                    ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")),
                    ["name"] = "Legacy spawn", ["message"] = "Task." }, _ => { }, default));
            Assert.IsFalse(SubagentCoordinator.SupportsAgent("plugin"));
            Assert.IsFalse(AgentTemplate.Roles.Contains("plugin"));
            Assert.IsTrue(AgentTemplate.Roles.Contains("plugin-generation"));
            Assert.ThrowsExactly<InvalidDataException>(() => AgentTemplate.Parse(AgentTemplate.BaseUrl("plugin"),
                new JsonObject { ["role"] = "plugin", ["name"] = "Legacy", ["instructions"] = "Run old code." }));
            var otherContext = new JsonObject { ["agent"] = "preset", ["preset"] = other, ["session"] = "preset-" + other };
            Assert.IsEmpty((await coordinator.Execute(otherContext, new() { ["action"] = "subagentList" }, _ => { }, default))!.AsArray());
            var otherDatabase = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root.FullName, other));
            Assert.IsFalse(coordinator.TrySendToSubagent(otherDatabase, other, "PresetAgent", id, "Wake.", null, out _));
            AssertSnapshot(pluginRoot, before);
            Assert.IsFalse(File.Exists(Path.Combine(folder, "worker.json") + ".rollback"));
            Assert.AreEqual(existingRollback, File.ReadAllText(Path.Combine(archivedFolder, "worker.json") + ".rollback"));
            using (var check = MemoryDb.ReadOnly(database))
            {
                Assert.IsNull(check.Get(AgentOutbox.HistoryPrefix + run));
                Assert.IsNull(check.Get(AgentOutbox.RollbackPrefix + run));
                Assert.IsNull(check.Get(AgentOutbox.TaskPrefix + run));
                Assert.IsNull(check.Get(AgentOutbox.HistoryPrefix + archivedRun));
                Assert.IsNull(check.Get(AgentOutbox.RollbackPrefix + archivedRun));
                Assert.IsNull(check.Get(AgentOutbox.TaskPrefix + archivedRun));
                Assert.IsNotNull(check);
            }
        }
        finally { root.Delete(true); }
    }

    private static string WorkerId(string database, string run)
    {
        using var db = MemoryDb.ReadOnly(database);
        var initial = JsonValues.ParseObject(db.Get(AgentOutbox.ValueKey(run, 0)) ??
            throw new AssertFailedException("Missing initial subagent State."));
        return initial.GetString("id");
    }

    private static Dictionary<string, byte[]> SnapshotDirectory(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToDictionary(path => Path.GetRelativePath(root, path), File.ReadAllBytes, StringComparer.Ordinal);

    private static void AssertSnapshot(string root, Dictionary<string, byte[]> expected)
    {
        var actual = SnapshotDirectory(root);
        CollectionAssert.AreEquivalent(expected.Keys.ToArray(), actual.Keys.ToArray());
        foreach (var (path, bytes) in expected)
            CollectionAssert.AreEqual(bytes, actual[path], path);
    }

    private static Provider FixtureProvider() =>
        new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture");

    private static void ReplyContent(HostPort port, JsonObject request, string text)
    {
        var frame = new JsonObject
        {
            ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } })
        };
        port.Reply(new()
        {
            ["id"] = request.GetString("id"), ["done"] = true,
            ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n"
        });
    }

    private static JsonObject SessionContext(string database, string preset, string role, string profile,
        bool ensemble = false, string participant = "")
    {
        string session;
        using (var db = new MemoryDb(database))
            (_, session) = AgentOutbox.EnsureSessionIdentity(db);
        return new JsonObject
        {
            ["agent"] = role, ["preset"] = preset, ["locale"] = "en", ["_ensemble"] = ensemble,
            ["participant"] = participant.Length == 0 ? null : participant,
            ["_agent_database"] = Path.GetFullPath(database),
            ["_agent_execution"] = HarnessExecution.Agent(session, profile).Describe()
        };
    }

    [TestMethod]
    public async Task ConversationSessionsKeepPrivateWorkersAndRejectAddressAndIdentitySpoofing()
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-sessions-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        try
        {
            var workspace = new Workspace(root.FullName);
            var preset = workspace.InitialPreset().Id;
            workspace.UsePreset(preset);
            var requests = Channel.CreateUnbounded<JsonObject>();
            var port = new HostPort(item =>
            {
                if (item.GetString("kind") == "http_request") requests.Writer.TryWrite(item);
            }, token);
            await using var runtime = new PluginRuntime(root.FullName, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var model = new ModelClient(port, FixtureProvider);
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root.FullName, "attachments"), () => "", () => workspace);
            var pages = new PageSource(port, new LocalPageFetcher(port), () => new());
            var coordinator = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider, _ => { }, token);
            var agents = Path.Combine(root.FullName, "conversations", preset, "room", "agents");
            var chatDb = Path.Combine(agents, "chat.sqlite");
            var envDb = Path.Combine(agents, "env.sqlite");
            var copilotDb = Path.Combine(agents, "copilot.sqlite");
            var chat = SessionContext(chatDb, preset, "chat", "ChatAgent");
            var env = SessionContext(envDb, preset, "env", "EnvAgent");
            var copilot = SessionContext(copilotDb, preset, "copilot", "CopilotAgent");
            void Trace(JsonObject item) { }

            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(new JsonObject
                {
                    ["agent"] = "chat", ["preset"] = preset, ["_agent_database"] = Path.GetFullPath(chatDb),
                    ["_agent_execution"] = HarnessExecution.Agent(WorkspaceIds.New(), "ChatAgent").Describe()
                }, new() { ["action"] = "subagentList" }, Trace, token));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(chat, new() { ["action"] = "subagentSpawn",
                    ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("plugin")), ["name"] = "Plugin", ["message"] = "Task." }, Trace, token));
            await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                coordinator.Execute(chat, new() { ["action"] = "subagentSpawn",
                    ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("preset")), ["name"] = "Preset", ["message"] = "Task." }, Trace, token));
            // A room template can be reused for its instructions, but not its role privileges.
            var downgraded = await coordinator.Execute(chat, new() { ["action"] = "subagentSpawn",
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("chat")), ["name"] = "Instructions only", ["message"] = "Task." }, Trace, token);
            Assert.AreEqual("subagent", downgraded!.GetString("kind"));
            var downgradedRun = downgraded.GetString("id");
            var downgradedId = WorkerId(chatDb, downgradedRun);
            Assert.AreEqual("temporary", JsonValues.ParseObject(File.ReadAllText(Path.Combine(
                Path.Combine(Path.GetDirectoryName(chatDb)!, Path.GetFileNameWithoutExtension(chatDb) + ".subagents"),
                downgradedId, "worker.json"))).GetString("role"));
            await coordinator.Execute(chat, new() { ["action"] = "subagentArchive", ["id"] = downgradedId }, Trace, token);
            await coordinator.Drain();
            while (requests.Reader.TryRead(out _)) { }

            var envWorker = await coordinator.Execute(env, new() { ["action"] = "subagentSpawn",
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Env worker", ["message"] = "Env task." }, Trace, token);
            var envRequest = await requests.Reader.ReadAsync(token);
            ReplyContent(port, envRequest, "Env done.");
            await coordinator.Drain();
            var envRun = envWorker!.GetString("id");
            var envId = WorkerId(envDb, envRun);
            var envList = (await coordinator.Execute(env, new() { ["action"] = "subagentList" }, Trace, token))!.AsArray();
            Assert.AreEqual(envId, envList.Single()!.GetString("id"));
            Assert.AreEqual("finished", envList.Single()!.GetString("status"));
            var chatList = (await coordinator.Execute(chat, new() { ["action"] = "subagentList" }, Trace, token))!.AsArray();
            Assert.AreEqual(downgradedId, chatList.Single()!.GetString("id"));
            Assert.AreNotEqual(envId, chatList.Single()!.GetString("id"));
            Assert.IsEmpty((await coordinator.Execute(copilot, new() { ["action"] = "subagentList" }, Trace, token))!.AsArray());
            Assert.IsFalse(coordinator.TrySendToSubagent(chatDb, preset, "ChatAgent", envId, "Spoof.", Trace, out _, token));
            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                coordinator.Execute(chat, new() { ["action"] = "subagentArchive", ["id"] = envId }, Trace, token));
            using (var chatDbHandle = MemoryDb.ReadOnly(chatDb))
            {
                Assert.AreEqual("", chatDbHandle.Get(AgentOutbox.HistoryPrefix + envRun) ?? "");
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => coordinator.WatchRun(chatDbHandle, preset, envRun));
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => coordinator.CancelRun(chatDbHandle, preset, new(envRun), token));
            }

            var copilotWorker = await coordinator.Execute(copilot, new() { ["action"] = "subagentSpawn",
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Copilot worker", ["message"] = "Player task." }, Trace, token);
            var copilotRequest = await requests.Reader.ReadAsync(token);
            ReplyContent(port, copilotRequest, "Player done.");
            await coordinator.Drain();
            var copilotId = WorkerId(copilotDb, copilotWorker!.GetString("id"));
            var copilotList = (await coordinator.Execute(copilot, new() { ["action"] = "subagentList" }, Trace, token))!.AsArray();
            Assert.AreEqual(copilotId, copilotList.Single()!.GetString("id"));
            var envAgain = (await coordinator.Execute(env, new() { ["action"] = "subagentList" }, Trace, token))!.AsArray();
            Assert.AreEqual(envId, envAgain.Single()!.GetString("id"));
            Assert.AreNotEqual(copilotId, envAgain.Single()!.GetString("id"));

            // Forks inherit neither live worker control nor subscriptions, while the original session can replay.
            var branch = Path.Combine(agents, "branch.sqlite");
            using (var chatHandle = new MemoryDb(chatDb))
                chatHandle.SnapshotSession(branch, branchHistory: true);
            var branchContext = SessionContext(branch, preset, "chat", "ChatAgent");
            Assert.IsEmpty((await coordinator.Execute(branchContext, new() { ["action"] = "subagentList" }, Trace, token))!.AsArray());
            using (var branchHandle = new MemoryDb(branch))
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(() => coordinator.WatchRun(branchHandle, preset, envRun));
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => coordinator.CancelRun(branchHandle, preset, new(envRun), token));
            }
            var reopened = new SubagentCoordinator(root.FullName, factory, runtime, _ => model.SelectedProvider, _ => { }, token);
            using (var chatHandle = MemoryDb.ReadOnly(chatDb))
            {
                var history = new List<SubagentRunUpdate>();
                await foreach (var item in reopened.ReadRun(chatHandle, preset, new(downgradedRun), token)) history.Add(item);
                Assert.AreEqual("archived", history.Single().Status);
            }
            using (var envHandle = MemoryDb.ReadOnly(envDb))
            {
                Assert.AreEqual("Env done.", SubagentCoordinator.ReadRunReceipt(envHandle, envRun)?.Result);
                var history = new List<SubagentRunUpdate>();
                await foreach (var item in reopened.ReadRun(envHandle, preset, new(envRun), token)) history.Add(item);
                Assert.AreEqual("finished", history.Single().Status);
                Assert.AreEqual("Env done.", history.Single().Result);
            }
            while (requests.Reader.TryRead(out _)) { }
            var branchWorker = await coordinator.Execute(env, new() { ["action"] = "subagentSpawn",
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Running", ["message"] = "Long task." }, Trace, token);
            var branchRun = branchWorker!.GetString("id");
            var runningRequest = await requests.Reader.ReadAsync(token);
            var activeBranch = Path.Combine(agents, "active-branch.sqlite");
            using (var envHandle = new MemoryDb(envDb))
                envHandle.SnapshotSession(activeBranch, branchHistory: true);
            var activeBranchContext = SessionContext(activeBranch, preset, "env", "EnvAgent");
            Assert.IsEmpty((await coordinator.Execute(activeBranchContext, new() { ["action"] = "subagentList" }, Trace, token))!.AsArray());
            using (var active = new MemoryDb(activeBranch))
            {
                Assert.ThrowsExactly<UnauthorizedAccessException>(() =>
                    coordinator.WatchRun(active, preset, branchRun));
                await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() =>
                    coordinator.CancelRun(active, preset, new(branchRun), token));
            }
            using (var envHandle = MemoryDb.ReadOnly(envDb))
                Assert.IsTrue((await coordinator.CancelRun(envHandle, preset, new(branchRun), token)).Requested);
            await coordinator.Drain();
            // Keep the outstanding fixture request harmless for disposal.
            ReplyContent(port, runningRequest, "Late.");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task EnvSessionSpawnsAndReceivesRepliesThroughItsOwnAddress()
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-env-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "select_chat", ["preset"] = engine.Workspace.PresetId });
            await Until(engine, "loaded", scripts);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "env", ["text"] = "Delegate from env." });
            bool Has(JsonObject request, string text) => request.GetString("body").Contains(text, StringComparison.Ordinal);
            var envRequest = await NextModel(engine, scripts, includeBackground: request => Has(request, "Delegate from env."));
            StringAssert.Contains(envRequest.GetString("body"), "Subagents", StringComparison.Ordinal);
            ReplyTool(engine, envRequest, "activateSkill", new() { ["name"] = "Subagents" });
            ReplyTool(engine, await NextModel(engine, scripts, includeBackground: _ => true), "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["name"] = "Env worker", ["message"] = "Check the world."
            });
            var running = await NextModels(engine, scripts, 2, includeBackground: _ => true);
            var parent = running.Single(request => Has(request, "You are EnvAgent"));
            var child = running.Single(request => request != parent);
            Reply(engine, parent, "Waiting.");
            await Until(engine, "completed", scripts, match: item => item.GetString("agent") == "env");
            ReplyTool(engine, child, "sendMessage", new() { ["to"] = "EnvAgent", ["text"] = "Env progress." });
            var continued = await NextModels(engine, scripts, 2, includeBackground: _ => true);
            var parentNext = continued.Single(request => Has(request, "You are EnvAgent"));
            var childNext = continued.Single(request => request != parentNext);
            StringAssert.Contains(parentNext.GetString("body"), "Env progress.", StringComparison.Ordinal);
            // A foreign address is rejected rather than delivered to another agent.
            ReplyTool(engine, parentNext, "sendMessage", new() { ["to"] = "CopilotAgent", ["text"] = "Wrong." });
            var rejected = await NextModel(engine, scripts, includeBackground: _ => true);
            StringAssert.Contains(rejected.GetString("body"), "Choose an available agent", StringComparison.Ordinal);
            Reply(engine, rejected, "Done.");
            Reply(engine, childNext, "Env worker done.");
            await Until(engine, "plugin_agent_status", scripts, match: item => item.GetString("status") == "finished");
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task NestedDelegationStopsAtTwoLevelsAndUsesTheParentAddress()
    {
        var root = Directory.CreateTempSubdirectory("minirp-subagent-nested-");
        try
        {
            using var scripts = new PluginScripts();
            await using var engine = new Engine(root.FullName);
            Configure(engine);
            engine.Dispatch(new() { ["op"] = "message", ["agent"] = "chat", ["text"] = "Delegate nested." });
            var chat = await NextModel(engine, scripts);
            ReplyTool(engine, chat, "activateSkill", new() { ["name"] = "Subagents" });
            ReplyTool(engine, await NextModel(engine, scripts), "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["name"] = "Parent worker", ["message"] = "Outer task."
            });
            var first = await NextModels(engine, scripts, 2);
            bool IsChat(JsonObject request) => Offers(request, "subagentSpawn") &&
                !request.GetString("body").Contains("Your delegating agent", StringComparison.Ordinal);
            var parent = first.Single(IsChat);
            var worker = first.Single(request => !IsChat(request));
            static string ToolText(JsonObject request) => JsonValues.ParseObject(request.GetString("body"))
                .GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content");
            var outer = JsonValues.ParseObject(ToolText(parent));
            Assert.AreEqual("subagent", outer.GetString("kind"));
            var outerRun = outer.GetString("id");
            var outerId = WorkerId(SessionFiles.Conversation(engine.Workspace.ChatRoot, "chat"), outerRun);
            ReplyTool(engine, worker, "activateSkill", new() { ["name"] = "Subagents" });
            var workerReady = await NextModel(engine, scripts);
            Assert.IsTrue(Offers(workerReady, "subagentSpawn"));
            ReplyTool(engine, workerReady, "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["name"] = "Nested worker", ["message"] = "Inner task."
            });
            var second = await NextModels(engine, scripts, 2);
            var workerReceipt = second.Single(item => Offers(item, "subagentSpawn"));
            var nested = second.Single(item => item != workerReceipt);
            var inner = JsonValues.ParseObject(ToolText(workerReceipt));
            Assert.AreEqual("subagent", inner.GetString("kind"));
            Assert.AreNotEqual(outerRun, inner.GetString("id"));
            StringAssert.Contains(nested.GetString("body"), "Your delegating agent's address is " + outerId, StringComparison.Ordinal);
            ReplyTool(engine, nested, "activateSkill", new() { ["name"] = "Subagents" });
            var nestedReady = await NextModel(engine, scripts);
            Assert.IsTrue(Offers(nestedReady, "subagentSpawn"));
            ReplyTool(engine, nestedReady, "subagentSpawn", new()
            {
                ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")),
                ["name"] = "Too deep", ["message"] = "Should fail."
            });
            var limited = await NextModel(engine, scripts);
            StringAssert.Contains(limited.GetString("body"), "delegation limit", StringComparison.Ordinal);
            Reply(engine, limited, "Inner done.");
            Reply(engine, workerReceipt, "Outer done.");
            Reply(engine, parent, "Root done.");
            await Until(engine, "completed", scripts, match: item => item.GetString("agent") == "chat");
        }
        finally { root.Delete(true); }
    }
}
