using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ModelRecoveryTests
{
    [TestMethod]
    [DataRow("openai", "Authorization: Bearer fixture", "provider", 8192)]
    [DataRow("responses", "Authorization: Bearer fixture", "", 8192)]
    [DataRow("responses", "Authorization: Bearer fixture", "8080", 8080)]
    [DataRow("responses", "Authorization: Bearer fixture", " ProVider ", null)]
    [DataRow("responses", "Authorization: Bearer fixture", "unknown", 8192)]
    [DataRow("anthropic", "x-api-key: fixture", "", 8192)]
    [DataRow("gemini", "x-goog-api-key: fixture", "", 8192)]
    [DataRow("ollama", "Authorization: Bearer fixture", "", 8192)]
    public async Task DesktopTransportSendsModelOptionsAndPreservesProtocolAuthentication(
        string protocol, string authorization, string maxOutput, int? expectedOutput)
    {
        var directory = Directory.CreateTempSubdirectory("minirp-model-headers-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var destination = (IPEndPoint)listener.LocalEndpoint;
            var fixture = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(token);
                await using var connection = client.GetStream();
                using var reader = new StreamReader(connection, Encoding.ASCII, leaveOpen: true);
                var headers = new List<string>();
                while (await reader.ReadLineAsync(token) is { Length: > 0 } line) headers.Add(line);
                const string contentLength = "Content-Length: ";
                var length = int.Parse(headers.Single(header => header.StartsWith(contentLength, StringComparison.OrdinalIgnoreCase))[contentLength.Length..]);
                var body = new char[length];
                Assert.AreEqual(length, await reader.ReadBlockAsync(body, token));
                await connection.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
                return (headers, JsonValues.ParseObject(new string(body)));
            }, token);
            var replies = Channel.CreateUnbounded<JsonObject>();
            await using var browser = new BrowserHost(directory.FullName);
            await using var platform = new PlatformHost(item => replies.Writer.TryWrite(item), _ => null, (_, _) => { },
                browser, directory.FullName);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, ".env"), $"""
                MINIRP_PROVIDER_PROTOCOL={protocol}
                DEEPSEEK_BASE_URL=http://127.0.0.1:{destination.Port}/v1
                DEEPSEEK_API_KEY=fixture
                DEEPSEEK_MODEL=fixture
                DEEPSEEK_MAX_OUTPUT_TOKENS={maxOutput}
                DEEPSEEK_THINKING=disabled
                DEEPSEEK_REASONING_EFFORT=
                """, token);
            var settings = new EnvironmentSettings(directory.FullName);
            settings.Load();
            var provider = Provider.From(settings.Configure().GetObject("provider"));
            var request = new ModelClient(new HostPort(_ => { }), () => provider).Request(provider,
                new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "Fixture" }), null);
            request["kind"] = "http_request";
            request["id"] = "fixture";
            Assert.IsTrue(platform.Handle(request));
            var (headers, body) = await fixture;
            CollectionAssert.AreEqual(new[] { "Content-Type: application/json" },
                headers.Where(header => header.StartsWith("Content-Type:", StringComparison.OrdinalIgnoreCase)).ToArray());
            Assert.IsTrue(headers.Contains(authorization, StringComparer.OrdinalIgnoreCase));
            var output = protocol switch
            {
                "responses" => body["max_output_tokens"],
                "gemini" => body.GetObject("generationConfig")["maxOutputTokens"],
                "ollama" => body.GetObject("options")["num_predict"],
                _ => body["max_tokens"]
            };
            Assert.AreEqual(expectedOutput, output?.GetValue<int>());
            if (expectedOutput is null) Assert.IsFalse(body.ContainsKey("max_output_tokens"));
            Assert.AreEqual(200, (await replies.Reader.ReadAsync(token)).GetInt32("status"));
        }
        finally
        {
            listener.Stop();
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ManualRetryResumesTheSameTurnAndDoesNotReplayAnExecutedTool(bool ensemble)
    {
        var directory = Directory.CreateTempSubdirectory("minirp-network-room-");
        try
        {
            var room = new Workspace(directory.FullName);
            var pacing = room.Pacing;
            var snapshots = Channel.CreateUnbounded<string>();
            var pauses = new List<bool>();
            pacing.Activate();
            pacing.ObservePause(pauses.Add);
            pacing.ObserveNetwork(ensemble, state => snapshots.Writer.TryWrite(state));
            var attempts = 0;
            var executions = 0;
            var delays = new List<TimeSpan>();
            using var scripts = new MiniRP.Desktop.PluginScripts();
            HostPort? port = null;
            port = new(item =>
            {
                if (ExtensionTestFixtures.Script(port!, scripts, item)) return;
                if (item.GetString("kind") != "http_request") return;
                switch (++attempts)
                {
                    case 1:
                        Frame(port!, item, Tool("committed"));
                        break;
                    case <= 13:
                        Assert.AreEqual(1, Messages(item).Count(message => message.GetString("tool_call_id") == "committed"));
                        Disconnect(port!, item);
                        break;
                    case 14:
                        Assert.AreEqual(1, Messages(item).Count(message => message.GetString("tool_call_id") == "committed"));
                        Frame(port!, item, new() { ["content"] = "Recovered answer." });
                        break;
                    default:
                        Assert.Fail("Unexpected retry.");
                        break;
                }
            })
            {
                ModelRetryDelay = (delay, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    delays.Add(delay);
                    return Task.CompletedTask;
                }
            };
            using var session = TestAgentSession.Open("chat", ":memory:", Model(port), _ => { },
                () => [Mutation(() => ++executions)]);
            session.Pacing = pacing;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var token = timeout.Token;
            Assert.AreEqual("", await snapshots.Reader.ReadAsync(token));
            var run = session.Run("Fixture", "Start.", token);
            Assert.AreEqual("failed", await snapshots.Reader.ReadAsync(token));
            Assert.AreEqual(12, attempts);
            Assert.HasCount(10, delays);
            CollectionAssert.AreEqual(delays.Order().ToArray(), delays.ToArray());
            Assert.AreEqual(1, executions);
            var otherAgent = pacing.WaitForRoom(token, environment: true);
            Assert.AreEqual(!ensemble, otherAgent.IsCompleted);
            pacing.RetryNetwork();
            Assert.AreEqual("retrying", await snapshots.Reader.ReadAsync(token));
            Assert.AreEqual("failed", await snapshots.Reader.ReadAsync(token));
            Assert.AreEqual(!ensemble, otherAgent.IsCompleted);
            pacing.RetryNetwork();
            Assert.AreEqual("retrying", await snapshots.Reader.ReadAsync(token));
            Assert.AreEqual("", await snapshots.Reader.ReadAsync(token));
            Assert.AreEqual("Recovered answer.", (await run).GetString("content"));
            await otherAgent;
            Assert.AreEqual(1, executions);
            Assert.IsEmpty(pauses);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow(17)]
    [DataRow(53)]
    [DataRow(149)]
    [DataRow(997)]
    public async Task SeededRoomRecoveryKeepsIndependentRetryTickets(int seed)
    {
        var random = new Random(seed);
        var recovery = new RoomNetworkRecovery(new object(), () => { });
        var sources = Enumerable.Range(0, 4).Select(static _ => new object()).ToArray();
        var active = new HashSet<object>();
        var waiting = new Dictionary<object, (Task Retry, CancellationTokenSource Lifetime)>();
        var observed = false;
        var pauses = false;
        string? status = null;

        async Task Finish(object source)
        {
            if (waiting.Remove(source, out var ticket))
            {
                using var lifetime = ticket.Lifetime;
                lifetime.Cancel();
                await Assert.ThrowsAsync<OperationCanceledException>(async () => await ticket.Retry);
            }
            active.Remove(source);
            recovery.Finish(source);
        }

        try
        {
            for (var step = 0; step < 96; step++)
            {
                var source = sources[random.Next(sources.Length)];
                switch (random.Next(5))
                {
                    case 0 when !waiting.ContainsKey(source):
                        active.Add(source);
                        var lifetime = new CancellationTokenSource();
                        waiting.Add(source, (recovery.WaitForRetry(source, lifetime.Token), lifetime));
                        break;
                    case 1:
                        recovery.Retry();
                        await Task.WhenAll(waiting.Values.Select(ticket => ticket.Retry)).WaitAsync(TimeSpan.FromSeconds(2));
                        foreach (var ticket in waiting.Values)
                            ticket.Lifetime.Dispose();
                        waiting.Clear();
                        break;
                    case 2:
                        await Finish(source);
                        break;
                    case 3:
                        observed = true;
                        pauses = random.Next(2) == 0;
                        recovery.Observe(pauses, value => status = value);
                        break;
                    case 4:
                        recovery.StopObserving();
                        observed = false;
                        break;
                }

                Assert.AreEqual(active.Count > 0, recovery.IsActive);
                Assert.AreEqual(pauses && active.Count > 0, recovery.PausesRoom);
                Assert.AreEqual(observed, recovery.IsObserved);
                if (observed)
                    Assert.AreEqual(waiting.Count > 0 ? "failed" : active.Count > 0 ? "retrying" : "", status);
                Assert.IsTrue(waiting.Values.All(ticket => !ticket.Retry.IsCompleted));
            }
        }
        finally
        {
            foreach (var source in sources) await Finish(source);
        }
        Assert.IsFalse(recovery.IsActive);
        Assert.IsFalse(recovery.PausesRoom);
    }

    [TestMethod]
    public async Task ModelRetriesWireFailuresAndReplaysOnlyTheUnfinishedResponse()
    {
        var requests = new List<JsonObject>();
        var events = new List<JsonObject>();
        var cancelled = new List<string>();
        var executions = 0;
        using var scripts = new MiniRP.Desktop.PluginScripts();
        HostPort? port = null;
        port = new(item =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, item)) return;
            if (item.GetString("kind") == "cancel_io") cancelled.Add(item.GetString("id"));
            if (item.GetString("kind") != "http_request") return;
            requests.Add(item);
            switch (requests.Count)
            {
                case 1:
                    port!.Reply(new() { ["id"] = item.GetString("id"), ["status"] = 503 });
                    break;
                case 2:
                    Frame(port!, item, Tool("committed"));
                    break;
                case 3:
                    var partial = Tool("unfinished");
                    partial["content"] = "Interrupted draft.";
                    Frame(port!, item, partial, false);
                    Disconnect(port!, item);
                    break;
                case 4:
                    Frame(port!, item, new() { ["content"] = "Recovered answer." });
                    break;
                default:
                    Assert.Fail("The runtime sent too many model requests.");
                    break;
            }
        });
        using var session = TestAgentSession.Open("chat", ":memory:", Model(port), events.Add,
            () => [Mutation(() => ++executions)]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var answer = await session.Run("Fixture", "Start.", timeout.Token);

        Assert.AreEqual("Recovered answer.", answer.GetString("content"));
        Assert.AreEqual(1, executions);
        Assert.HasCount(4, requests.Select(item => item.GetString("id")).Distinct());
        var stagedRequests = requests.Select(item => item.GetString("id")).ToHashSet(StringComparer.Ordinal);
        CollectionAssert.AreEquivalent(stagedRequests.ToArray(), cancelled.Where(stagedRequests.Contains).ToArray());
        Assert.AreEqual(requests[0].GetString("body"), requests[1].GetString("body"));
        Assert.AreEqual(requests[2].GetString("body"), requests[3].GetString("body"));
        Assert.IsTrue(Messages(requests[3]).Any(item => item.GetString("tool_call_id") == "committed"));
        Assert.IsFalse(session.History.Any(item => item.GetString("content") == "Interrupted draft."));
        var discarded = events.Single(item => item.GetString("kind") == "turn_end" && item.GetBoolean("retrying"));
        Assert.IsTrue(discarded.GetBoolean("interrupted"));
        Assert.IsFalse(events.Any(item => item.GetString("kind") == "tool_start" && item.GetString("block") == "unfinished"));
    }

    [TestMethod]
    public async Task InterruptedPluginSessionReopensWithCompletedToolHistory()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-model-resume-");
        var database = Path.Combine(directory.FullName, "worker.sqlite");
        var executions = 0;
        var attempts = 0;
        using var scripts = new MiniRP.Desktop.PluginScripts();
        HostPort? port = null;
        port = new(item =>
        {
            if (ExtensionTestFixtures.Script(port!, scripts, item)) return;
            if (item.GetString("kind") != "http_request") return;
            switch (++attempts)
            {
                case 1:
                    Frame(port!, item, Tool("committed"));
                    break;
                case <= 12:
                    Disconnect(port!, item);
                    break;
                case 13:
                    var history = Messages(item);
                    Assert.IsTrue(history.Any(message => message.GetString("content") == "First task."));
                    Assert.IsTrue(history.Any(message => message.GetString("tool_call_id") == "committed"));
                    Assert.IsTrue(history.Any(message => message.GetString("content") == "Continue this task."));
                    Frame(port!, item, new() { ["content"] = "Resumed." });
                    break;
                default:
                    Assert.Fail("Unexpected response retry.");
                    break;
            }
        }) { ModelRetryDelay = (_, _) => Task.CompletedTask };
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using (var first = TestAgentSession.Open("temporary", database, Model(port), _ => { }, () => [Mutation(() => ++executions)]))
            {
                var interrupted = await Assert.ThrowsExactlyAsync<ModelEvents.Interrupted>(
                    () => first.Run("Fixture", "First task.", timeout.Token));
                Assert.IsFalse(interrupted.ResponseStarted);
            }
            using (var resumed = TestAgentSession.Open("temporary", database, Model(port), _ => { }, () => [Mutation(() => ++executions)]))
                Assert.AreEqual("Resumed.", (await resumed.Run("Fixture", "Continue this task.", timeout.Token)).GetString("content"));
            Assert.AreEqual(1, executions);
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task StreamingHttpReportsReadIdleAsTransportFailure()
    {
        var events = new List<JsonObject>();
        var port = new HostPort(events.Add);
        var request = new JsonObject { ["stream"] = true, ["read_idle_timeout_ms"] = 1000,
            ["url"] = SkillUrlValue.Write("https://fixture.invalid/stream", "web") };
        async Task Read()
        {
            await foreach (var _ in port.Http(request, CancellationToken.None)) { }
        }

        await Assert.ThrowsExactlyAsync<HostPort.HttpTransportError>(Read);
        var issued = events.Single(item => item.GetString("kind") == "http_request");
        Assert.AreEqual(issued.GetString("id"), events.Single(item => item.GetString("kind") == "cancel_io").GetString("id"));
    }

    [TestMethod]
    public async Task HttpTransportRejectsUntypedOrInvalidAddressesBeforeDispatch()
    {
        var port = new HostPort(_ => Assert.Fail("An invalid address must not reach the platform."));
        foreach (var address in new JsonNode[]
        {
            JsonValue.Create("https://fixture.invalid/")!,
            new JsonObject { ["type"] = "asset", ["href"] = "https://fixture.invalid/" },
            new JsonObject { ["type"] = "web", ["href"] = "file:///fixture" },
            new JsonObject { ["type"] = "web", ["href"] = "https://fixture.invalid/#fragment" },
            new JsonObject { ["type"] = "web", ["href"] = "https://fixture.invalid/", ["unknown"] = true }
        })
        {
            JsonObject Request() => new() { ["url"] = address.DeepClone(), ["method"] = "GET" };
            await Assert.ThrowsExactlyAsync<ArgumentException>(async () =>
            {
                await foreach (var _ in port.Http(Request(), CancellationToken.None)) { }
            });
            await Assert.ThrowsExactlyAsync<ArgumentException>(() => port.CallHost("plugin_http", Request(), CancellationToken.None));
        }
    }

    [TestMethod]
    public async Task UnfinishedSseEventAtEofCannotDispatchItsTool()
    {
        var attempts = 0;
        var executions = 0;
        HostPort? port = null;
        port = new(item =>
        {
            if (item.GetString("kind") != "http_request") return;
            if (++attempts > 1)
            {
                Frame(port!, item, new() { ["content"] = "Recovered." });
                return;
            }
            var truncated = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = Tool("unfinished") }) };
            port!.Reply(new() { ["id"] = item.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(truncated) + "\n" });
        });
        using var session = TestAgentSession.Open("chat", ":memory:", Model(port), _ => { },
            () => [Mutation(() => ++executions)]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var answer = await session.Run("Fixture", "Start.", timeout.Token);
        Assert.AreEqual("Recovered.", answer.GetString("content"));
        Assert.AreEqual(0, executions);
        Assert.AreEqual(2, attempts);
    }

    [TestMethod]
    public async Task CancellingTheModelRequestDoesNotStartAReplay()
    {
        using var stop = new CancellationTokenSource();
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var issued = 0;
        var port = new HostPort(item =>
        {
            if (item.GetString("kind") != "http_request") return;
            Interlocked.Increment(ref issued);
            requested.TrySetResult();
        });
        using var session = TestAgentSession.Open("chat", ":memory:", Model(port), _ => { });
        var run = session.Run("Fixture", "Start.", stop.Token);
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await stop.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        Assert.AreEqual(1, issued);
    }

    [TestMethod]
    public async Task DesktopTransportMarksAnActualEarlySocketEofAsRetryable()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-socket-drop-");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            const string data = "data: {\"fixture\":true}\n\n";
            var destination = (IPEndPoint)listener.LocalEndpoint;
            var fixture = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync(token);
                await using var connection = client.GetStream();
                using var reader = new StreamReader(connection, Encoding.ASCII, leaveOpen: true);
                while (await reader.ReadLineAsync(token) is { Length: > 0 }) { }
                var headers = "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\nConnection: close\r\n" +
                    "Content-Length: " + (data.Length + 128) + "\r\n\r\n";
                await connection.WriteAsync(Encoding.ASCII.GetBytes(headers + data), token);
                client.Client.Shutdown(SocketShutdown.Send);
            }, token);
            var replies = Channel.CreateUnbounded<JsonObject>();
            await using var browser = new BrowserHost(directory.FullName);
            await using var platform = new PlatformHost(item => replies.Writer.TryWrite(item), _ => null, (_, _) => { },
                browser, directory.FullName);
            Assert.IsTrue(platform.Handle(new() { ["kind"] = "http_request", ["id"] = "fixture", ["stream"] = true,
                ["url"] = SkillUrlValue.Write("http://127.0.0.1:" + destination.Port + "/stream", "web") }));
            using var received = new MemoryStream();
            JsonObject failed;
            while (true)
            {
                var item = await replies.Reader.ReadAsync(token);
                if (item.GetString("error").Length > 0) { failed = item; break; }
                Assert.IsFalse(item.GetBoolean("done"));
                received.Write(Convert.FromBase64String(item.GetString("data_base64")));
            }
            CollectionAssert.AreEqual(Encoding.ASCII.GetBytes(data), received.ToArray());
            Assert.AreEqual("fixture", failed.GetString("id"));
            Assert.IsTrue(failed.GetBoolean("network_error"));
            Assert.IsFalse(failed.GetBoolean("done"));
            await fixture;
        }
        finally
        {
            listener.Stop();
            directory.Delete(recursive: true);
        }
    }

    [TestMethod]
    public async Task PluginWorkerUsesTheSameDraftAndRunHistoryAfterFreshInput()
    {
        var directory = Directory.CreateTempSubdirectory("minirp-worker-resume-");
        try
        {
            var root = directory.FullName;
            var workspace = new Workspace(root);
            var preset = workspace.InitialPreset().Id;
            workspace.UsePreset(preset);
            var presetDatabase = SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(root, preset));
            using (var presetSeed = new MemoryDb(presetDatabase))
                Assert.IsTrue(presetSeed.HasEntriesTable());
            var requests = Channel.CreateUnbounded<JsonObject>();
            var statuses = Channel.CreateUnbounded<JsonObject>();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var token = timeout.Token;
            using var scripts = new MiniRP.Desktop.PluginScripts();
            HostPort? port = null;
            port = new HostPort(item =>
            {
                if (ExtensionTestFixtures.Script(port!, scripts, item, token)) return;
                if (item.GetString("kind") == "http_request") requests.Writer.TryWrite(item);
            }, token) { ModelRetryDelay = (_, _) => Task.CompletedTask };
            await using var runtime = new PluginRuntime(root, port, _ => { },
                (_, _, _, _, _) => Task.FromResult<JsonNode?>(null));
            runtime.Load();
            var model = Model(port);
            var factory = new AgentSession.Factory(port, runtime, Path.Combine(root, "attachments"), () => "", () => workspace);
            var pages = new PageSource(port, new LocalPageFetcher(port), () => new());
            var coordinator = new SubagentCoordinator(root, factory, runtime, _ => model.SelectedProvider, _ => { }, token);
            var context = new JsonObject { ["agent"] = "preset", ["preset"] = preset };
            void Trace(JsonObject item)
            {
                if (item.GetString("kind") == "plugin_agent_status") statuses.Writer.TryWrite(item);
            }
            Task<JsonNode?> Execute(JsonObject command) => coordinator.Execute(context, command, Trace, token);

            var created = await Execute(new() { ["action"] = "subagentSpawn", ["template"] = AssetUrlValue.Write(AgentTemplate.BaseUrl("temporary")), ["name"] = "Fixture worker", ["message"] = "Record the fixture." });
            Assert.AreEqual("subagent", created.GetString("kind"));
            var firstRun = created.GetString("id");
            string id;
            using (var owner = TestAgentSession.Open("preset", presetDatabase, model, _ => { }))
            {
                owner.HookPreset = () => preset;
                var page = await AgentOutbox.ReadHistory(AgentOutbox.Context(owner), firstRun, token: token);
                var initial = page.Items.Single()!.AsObject();
                Assert.AreEqual("running", initial.GetString("status"));
                Assert.AreEqual(firstRun, initial.GetString("run"));
                id = initial.GetString("id");
                Assert.IsTrue(WorkspaceIds.IsValid(id));
                Assert.AreNotEqual(firstRun, id);
            }
            var started = await statuses.Reader.ReadAsync(token);
            Assert.AreEqual("running", started.GetString("status"));
            Assert.AreEqual(id, started.GetString("plugin_agent"));
            Assert.AreEqual(firstRun, started.GetString("plugin_run"));
            var request = await requests.Reader.ReadAsync(token);
            Frame(port, request, Tool("persisted-write", CodeMode.Name, new() { ["code"] = """
                await using db = await api.Library.modify(await api.Storage.getLibraryAssetURL("memory", {}));
                await Transform.insert({content:"value"}, "recovery-fixture").apply(db.tables["notes"]);
                await db.finish();
                return "saved";
                """ }));
            for (var attempt = 0; attempt <= ModelEvents.MaximumRetries; attempt++)
            {
                request = await requests.Reader.ReadAsync(token);
                Assert.IsTrue(Messages(request).Any(message => message.GetString("tool_call_id") == "persisted-write"));
                Disconnect(port, request);
            }
            var interrupted = await statuses.Reader.ReadAsync(token);
            Assert.AreEqual("interrupted", interrupted.GetString("status"));
            Assert.AreEqual(id, interrupted.GetString("plugin_agent"));
            Assert.AreEqual(firstRun, interrupted.GetString("plugin_run"));
            using (var owner = MemoryDb.ReadOnly(presetDatabase))
            {
                var report = SubagentCoordinator.ReadRunReceipt(owner, interrupted.GetString("plugin_run"));
                Assert.AreEqual(id, report?.Id);
                Assert.AreEqual("interrupted", report?.Status);
            }
            var workers = (JsonArray)(await Execute(new() { ["action"] = "subagentList" }))!;
            Assert.AreEqual("interrupted", workers.Single().GetString("status"));
            await new AgentSkill.Turn([coordinator.Communication(preset, Trace)]).Invoke("sendMessage", new() { ["to"] = id, ["text"] = "Describe the saved fixture." }, token);
            var restarted = await statuses.Reader.ReadAsync(token);
            Assert.AreEqual(id, restarted.GetString("plugin_agent"));
            Assert.AreEqual("running", restarted.GetString("status"));
            var secondRun = restarted.GetString("plugin_run");
            Assert.IsTrue(WorkspaceIds.IsValid(secondRun));
            Assert.AreNotEqual(firstRun, secondRun);
            request = await requests.Reader.ReadAsync(token);
            var messages = Messages(request);
            Assert.AreEqual(1, messages.Count(message => message.GetString("content").Contains("Record the fixture.", StringComparison.Ordinal)));
            Assert.IsTrue(messages.Any(message => message.GetString("content").Contains("Describe the saved fixture.", StringComparison.Ordinal)));
            Assert.AreEqual(1, messages.Count(message => message.GetString("tool_call_id") == "persisted-write"));
            Frame(port, request, new() { ["content"] = "The fixture is saved." });
            var finished = await statuses.Reader.ReadAsync(token);
            Assert.AreEqual("finished", finished.GetString("status"));
            Assert.AreEqual(id, finished.GetString("plugin_agent"));
            Assert.AreEqual(secondRun, finished.GetString("plugin_run"));
            await coordinator.Drain();
            using var db = MemoryDb.ReadOnly(Path.Combine(SessionFiles.PluginDirectory(root, preset), id, "session.sqlite"));
            var entry = db.ReadEntry("recovery-fixture", new());
            Assert.AreEqual("value", entry.GetString("content"));
            Assert.AreEqual(1, entry.GetInt32("revision"));
        }
        finally { directory.Delete(recursive: true); }
    }

    private static AgentSkill Mutation(Func<int> execute) => new("Fixture", "Run one fixture mutation.",
        new JsonArray(Tools.Define("mutateFixture", "Commit the fixture mutation.")),
        (_, _, _) => Task.FromResult<JsonNode?>(new JsonObject { ["saved"] = execute() }), Required: true);

    private static JsonObject Tool(string id, string name = "mutateFixture", JsonObject? arguments = null) => new()
    {
        ["tool_calls"] = new JsonArray(new JsonObject
        {
            ["index"] = 0, ["id"] = id,
            ["function"] = new JsonObject { ["name"] = name, ["arguments"] = arguments is null ? "{}" : JsonValues.Serialize(arguments) }
        })
    };

    private static ModelClient Model(HostPort port) => new(port,
        () => new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid")!, "", "fixture"));

    private static JsonArray Messages(JsonObject request) => JsonValues.ParseObject(request.GetString("body")).GetArray("messages");

    private static void Frame(HostPort port, JsonObject request, JsonObject delta, bool done = true)
    {
        delta = ExtensionTestFixtures.CodeCalls(delta, JsonValues.ParseObject(request.GetString("body")));
        var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
        port.Reply(new() { ["id"] = request.GetString("id"), ["done"] = done, ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\n" });
    }

    private static void Disconnect(HostPort port, JsonObject request) => port.Reply(new()
    {
        ["id"] = request.GetString("id"), ["error"] = "Fixture connection dropped.", ["network_error"] = true
    });
}
