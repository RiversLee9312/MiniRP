using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

[TestClass]
public sealed class ExecTrustedRuntimeTests
{
    private static readonly Provider FixtureProvider =
        new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid/v1")!, "test-key", "fixture-model");

    // Mirrors the real desktop platform boundary: plugin_script steps run on
    // worker threads, cancel_io cancels their token and the token interrupts V8.
    private sealed class DesktopFixture : IDisposable
    {
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        private readonly PluginScripts scripts;
        private readonly ConcurrentDictionary<string, CancellationTokenSource> pending = new(StringComparer.Ordinal);
        internal HostPort Port { get; }
        internal CancellationToken Token => timeout.Token;
        internal Action<JsonObject>? OnHttp;
        internal List<JsonObject> ScriptEvents { get; } = [];

        internal DesktopFixture()
        {
            HostPort? port = null;
            scripts = new PluginScripts(message => port!.ScriptOutput(message));
            port = new HostPort(item =>
            {
                var kind = item.GetString("kind");
                if (kind == "plugin_isolate_close")
                {
                    scripts.Close(item.GetString("isolate"));
                    return;
                }
                if (kind == "cancel_io")
                {
                    if (pending.TryRemove(item.GetString("id"), out var cancelled))
                    {
                        try { cancelled.Cancel(); }
                        catch (ObjectDisposedException) { }
                    }
                    return;
                }
                if (kind == "plugin_script")
                {
                    var id = item.GetString("id");
                    var cancellation = new CancellationTokenSource();
                    pending[id] = cancellation;
                    lock (ScriptEvents) ScriptEvents.Add((JsonObject)item.DeepClone());
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            var step = scripts.Prepare(item, port.TakeBinary, port.WriteBinary);
                            var result = step(cancellation.Token).GetAwaiter().GetResult();
                            port.Reply(new() { ["id"] = id, ["result"] = result });
                        }
                        catch (Exception error)
                        {
                            port.Reply(new()
                            {
                                ["id"] = id, ["error"] = error.Message,
                                ["timed_out"] = error is TimeoutException
                            });
                        }
                        finally
                        {
                            pending.TryRemove(id, out _);
                            cancellation.Dispose();
                        }
                    });
                    return;
                }
                if (kind == "http_request")
                {
                    OnHttp?.Invoke(item);
                    return;
                }
            }, timeout.Token);
            port.SupportsRunVm = true;
            Port = port;
        }

        internal AgentSession Open() =>
            TestAgentSession.Open("temporary", ":memory:", new ModelClient(Port, () => FixtureProvider), _ => { });

        internal void ReplyTool(JsonObject request, params JsonObject[] calls)
        {
            var frame = new JsonObject
            {
                ["choices"] = new JsonArray(new JsonObject
                {
                    ["delta"] = new JsonObject { ["tool_calls"] = new JsonArray(calls) }
                })
            };
            Port.Reply(new()
            {
                ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\ndata: [DONE]\n\n"
            });
        }

        internal void ReplyText(JsonObject request, string text)
        {
            var frame = new JsonObject
            {
                ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = text } })
            };
            Port.Reply(new()
            {
                ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\ndata: [DONE]\n\n"
            });
        }

        internal static JsonObject ToolCall(JsonObject args, string? id = null) =>
            ExtensionTestFixtures.CodeCall(CodeMode.Name, args, id: id);

        public void Dispose()
        {
            timeout.Dispose();
            scripts.Dispose();
        }
    }

    private static string LastToolContent(JsonObject request)
    {
        var body = JsonValues.ParseObject(request.GetString("body"));
        return body.GetArray("messages").Last(message => message.GetString("role") == "tool").GetString("content");
    }

    private static async Task<JsonObject> WaitHistory(AgentSession session, string id, CancellationToken token)
    {
        while (true)
        {
            if (session.Db.Get(AgentOutbox.HistoryPrefix + id) is { } content)
            {
                var record = JsonValues.ParseObject(content);
                if (record.GetString("status") is "finished" or "failed" or "cancelled" or "interrupted" or "archived")
                    return record;
            }
            await Task.Delay(20, token);
        }
    }

    private static List<JsonObject> ExecOutputNotifications(AgentSession session)
    {
        var found = new List<JsonObject>();
        foreach (var (_, input) in SessionNotifications.Pending(session.Db))
        {
            if (input.GetString("_notification_type") != "exec_output") continue;
            found.Add(JsonValues.ParseObject(input.GetString("content").Split('\n', 2)[1]));
        }
        return found;
    }

    [TestMethod]
    public async Task TrustedDesktopV8FiniteSynchronousScriptOutlivesDefaultSoftWait()
    {
        using var fixture = new DesktopFixture();
        var clock = Stopwatch.StartNew();
        string execId = "";
        TimeSpan receiptAt = default;
        var rounds = 0;
        fixture.OnHttp = request =>
        {
            switch (rounds++)
            {
                case 0:
                    fixture.ReplyTool(request, DesktopFixture.ToolCall(new()
                    {
                        ["code"] = """
                            console.log("pre-long");
                            const started = Date.now();
                            const end = started + 11200;
                            while (Date.now() < end) {}
                            console.log("post-long");
                            return "long-result";
                            """
                    }));
                    break;
                case 1:
                    receiptAt = clock.Elapsed;
                    var receipt = JsonValues.ParseObject(LastToolContent(request));
                    Assert.AreEqual("running", receipt.GetString("status"), receipt.ToJsonString());
                    Assert.IsTrue(receipt.GetBoolean("timed_out"));
                    execId = receipt.GetString("id");
                    Assert.AreEqual(1, receipt.GetInt32("cursor"), receipt.ToJsonString());
                    Assert.AreEqual("pre-long", receipt.GetArray("output")[0].GetString("text"));
                    fixture.ReplyText(request, "Waiting for long V8 execution.");
                    break;
                default:
                    Assert.Fail("Unexpected model request.");
                    break;
            }
        };
        using var session = fixture.Open();
        var reply = await session.Run("Fixture.", "Run a finite synchronous script longer than ten seconds.", fixture.Token);
        Assert.AreEqual("Waiting for long V8 execution.", reply.GetString("content"));
        Assert.IsTrue(receiptAt >= TimeSpan.FromSeconds(9.5), $"Default soft wait fired too early: {receiptAt}.");
        Assert.IsTrue(receiptAt < TimeSpan.FromSeconds(15), $"Default soft wait fired too late: {receiptAt}.");
        var history = await WaitHistory(session, execId, fixture.Token);
        Assert.AreEqual("finished", history.GetString("status"), history.ToJsonString());
        Assert.AreEqual("long-result", history.GetString("result"));
        Assert.IsTrue(clock.Elapsed >= TimeSpan.FromSeconds(11), $"Finite script did not finish in background: {clock.Elapsed}.");
        var notifications = ExecOutputNotifications(session);
        Assert.IsTrue(notifications.Count > 0, "Expected locator-only exec_output notifications.");
        Assert.IsFalse(notifications.Any(item =>
            JsonValues.Serialize(item).Contains("post-long", StringComparison.Ordinal)));
        var persistedOutput = ExecOutputStore.ReadRange(session.Db, execId, 0, 64);
        Assert.IsTrue(persistedOutput.Blocks.Any(block => block.GetString("text") == "post-long"),
            "Expected the post-timeout V8 log in the persisted ExecOutput history.");
    }

    [TestMethod]
    public async Task ControlCancelReallyInterruptsTrustedDesktopV8InfiniteSynchronousLoop()
    {
        using var fixture = new DesktopFixture();
        string execId = "";
        var rounds = 0;
        fixture.OnHttp = request =>
        {
            switch (rounds++)
            {
                case 0:
                    fixture.ReplyTool(request, DesktopFixture.ToolCall(new()
                    {
                        ["code"] = """
                            console.log("loop-start");
                            while (true) {}
                            """,
                        ["timeoutSeconds"] = 5.0
                    }));
                    break;
                case 1:
                    var receipt = JsonValues.ParseObject(LastToolContent(request));
                    execId = receipt.GetString("id");
                    Assert.AreEqual("running", receipt.GetString("status"), receipt.ToJsonString());
                    Assert.IsTrue(receipt.GetInt32("cursor") >= 1, receipt.ToJsonString());
                    fixture.ReplyTool(request, DesktopFixture.ToolCall(new()
                    {
                        ["mode"] = "control",
                        ["code"] = "const task = await api.Outbox.getTask({id:" +
                            JsonValues.Serialize(JsonValue.Create(execId)) + "}); return await task.controller.cancel();"
                    }));
                    break;
                case 2:
                    var cancelled = JsonValues.ParseObject(LastToolContent(request));
                    Assert.IsTrue(cancelled.GetBoolean("requested"), cancelled.ToJsonString());
                    fixture.ReplyTool(request, DesktopFixture.ToolCall(new() { ["code"] = "return 2 + 2;" }));
                    break;
                case 3:
                    Assert.AreEqual("4", LastToolContent(request));
                    fixture.ReplyText(request, "Interrupted and recovered.");
                    break;
                default:
                    Assert.Fail("Unexpected model request.");
                    break;
            }
        };
        using var session = fixture.Open();
        using var clockTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var reply = await session.Run("Fixture.", "Cancel an infinite synchronous V8 loop.", clockTimeout.Token);
        Assert.AreEqual("Interrupted and recovered.", reply.GetString("content"));
        var history = await WaitHistory(session, execId, fixture.Token);
        Assert.AreEqual("cancelled", history.GetString("status"), history.ToJsonString());
        Assert.AreEqual("Execution cancelled.", history.GetString("result"));
    }
}
