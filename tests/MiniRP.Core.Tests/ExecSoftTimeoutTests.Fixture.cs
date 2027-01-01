using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using MiniRP.Desktop;

namespace MiniRP.Core.Tests;

public sealed partial class ExecSoftTimeoutTests
{
    private static readonly Provider FixtureProvider =
        new("fixture", "Fixture", "openai", ProviderEndpoint.Parse("http://fixture.invalid/v1")!, "test-key", "fixture-model");

    private sealed class Fixture : IDisposable
    {
        private readonly CancellationTokenSource timeout = new(TimeSpan.FromSeconds(60));
        private readonly PluginScripts scripts;
        internal HostPort Port { get; }
        internal CancellationToken Token => timeout.Token;
        internal ConcurrentDictionary<string, TaskCompletionSource<string>> Gates { get; } = new(StringComparer.Ordinal);
        internal ConcurrentDictionary<string, int> Calls { get; } = new(StringComparer.Ordinal);
        private readonly ConcurrentQueue<Action<JsonObject>> responses = new();
        private int requests;
        internal int RequestCount => Volatile.Read(ref requests);
        internal ConcurrentQueue<JsonObject> Events { get; } = new();
        internal List<(string Action, string Isolate, string Run)> Scripts { get; } = [];

        internal void Respond(params Action<JsonObject>[] steps)
        {
            foreach (var step in steps) responses.Enqueue(step);
        }

        internal Fixture()
        {
            HostPort? port = null;
            scripts = new PluginScripts(message => port!.ScriptOutput(message));
            port = new HostPort(item =>
            {
                if (item.GetString("kind") == "plugin_script")
                    lock (Scripts) Scripts.Add((item.GetString("action"), item.GetString("isolate"), item.GetString("run")));
                else if (item.GetString("kind") == "plugin_isolate_close")
                    lock (Scripts) Scripts.Add(("close", item.GetString("isolate"), ""));
                if (ExtensionTestFixtures.Script(port!, scripts, item, timeout.Token)) return;
                if (item.GetString("kind") != "http_request") return;
                var index = Interlocked.Increment(ref requests);
                if (!responses.TryDequeue(out var respond)) Assert.Fail($"Unexpected model request #{index}.");
                respond(item);
            }, timeout.Token);
            port.SupportsRunVm = true;
            Port = port;
        }

        internal TaskCompletionSource<string> Gate(string tag) =>
            Gates.GetOrAdd(tag, _ => new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously));

        internal AgentSession Open(string role = "temporary", string? path = null, Func<IEnumerable<AgentSkill>>? skills = null) =>
            TestAgentSession.Open(role, path ?? ":memory:", new ModelClient(Port, () => FixtureProvider), Events.Enqueue, skills);

        internal JsonObject ToolStart(string name)
        {
            var starts = Events.Where(item => item.GetString("kind") == "tool_start" && item.GetString("name") == name).ToArray();
            Assert.HasCount(1, starts, $"Expected one start event for {name}.");
            return starts[0];
        }

        internal JsonObject[] ToolEnds(JsonObject start) =>
            Events.Where(item => item.GetString("kind") == "tool_end" &&
                item.GetString("block") == start.GetString("block")).ToArray();

        internal async Task<JsonObject> ToolEnd(JsonObject start) =>
            (await Until(() => ToolEnds(start), items => items is { Length: > 0 }, Token)).Single();

        internal AgentSkill FixtureSkill() => new("Fixture", "Exercise accepted executions.",
            new(
                Tools.Define("wait", "Wait for a fixture gate.", new() { ["tag"] = Tools.String() }),
                Tools.Define("note", "Record a fixture call.", new() { ["value"] = Tools.String() })),
            async (name, args, ct) =>
            {
                Calls.AddOrUpdate(name + ":" + args.GetString("tag", args.GetString("value", "")), 1, (_, count) => count + 1);
                if (name == "wait")
                {
                    var value = await Gate(args.GetString("tag")).Task.WaitAsync(ct);
                    return JsonValue.Create(value);
                }
                return JsonValue.Create(args.GetString("value"));
            }, Required: true)
        {
            Streams = [new("items", StreamDefinition(), Items)]
        };

        private static JsonObject StreamDefinition()
        {
            var definition = Tools.Define("items", "Yield two fixture items.", new() { ["text"] = Tools.String() }, "text");
            var function = definition.GetObject("function");
            function["kind"] = "stream";
            function["returns"] = Tools.String();
            return definition;
        }

        private static async IAsyncEnumerable<JsonNode> Items(JsonObject input,
            [EnumeratorCancellation] CancellationToken token)
        {
            yield return JsonValue.Create(input.GetString("text"))!;
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            yield return JsonValue.Create("second")!;
        }

        internal void ReplyTool(JsonObject request, params JsonObject[] calls)
        {
            var delta = new JsonObject { ["tool_calls"] = new JsonArray(calls) };
            Reply(request, delta);
        }

        internal void Reply(JsonObject request, JsonObject delta)
        {
            var frame = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = delta }) };
            Port.Reply(new()
            {
                ["id"] = request.GetString("id"), ["done"] = true,
                ["data"] = "data: " + JsonValues.Serialize(frame) + "\n\ndata: [DONE]\n\n"
            });
        }

        internal void ReplyText(JsonObject request, string text) =>
            Reply(request, new JsonObject { ["content"] = text });

        internal static JsonObject ToolCall(string name, JsonObject args, string? id = null) =>
            ExtensionTestFixtures.CodeCall(CodeMode.Name, args, id: id);

        public void Dispose()
        {
            timeout.Dispose();
            scripts.Dispose();
        }
    }

    private static JsonObject? LastTool(JsonObject request)
    {
        var body = JsonValues.ParseObject(request.GetString("body"));
        return body.GetArray("messages").LastOrDefault(message => message.GetString("role") == "tool") as JsonObject;
    }

    private static string LastToolContent(JsonObject request) =>
        LastTool(request)!.GetString("content");

    private static async Task<T> Until<T>(Func<T?> probe, Func<T?, bool> ready, CancellationToken token)
    {
        while (true)
        {
            var value = probe();
            if (ready(value)) return value!;
            await Task.Delay(10, token);
        }
    }

    private static JsonObject? OutboxHistory(AgentSession session, string id) =>
        session.Db.Get(AgentOutbox.HistoryPrefix + id) is { } content ? JsonValues.ParseObject(content) : null;

    private static async Task<JsonObject> WaitHistory(AgentSession session, string id, CancellationToken token) =>
        await Until(() => OutboxHistory(session, id),
            item => item is not null && item.GetString("status") is "finished" or "failed" or "cancelled" or "interrupted" or "archived",
            token);

    private static List<JsonObject> OutputNotifications(AgentSession session)
    {
        var found = new List<JsonObject>();
        foreach (var (id, input) in SessionNotifications.Pending(session.Db))
        {
            if (input.GetString("_notification_type") != "exec_output") continue;
            var payload = JsonValues.ParseObject(input.GetString("content").Split('\n', 2)[1]);
            Assert.HasCount(3, payload, "Inbox exec_output only carries locator and cursor.");
            Assert.IsTrue(payload.ContainsKey("exec") && payload.ContainsKey("cursor") && payload.ContainsKey("next_cursor"));
            payload["_id"] = id;
            var taskStatus = input.GetObject("_outbox_task").GetString("status");
            payload["status"] = taskStatus == "running" ? "" : taskStatus;
            found.Add(payload);
        }
        return found;
    }

    private static List<JsonObject> AllExecOutputPayloads(AgentSession session, string execId)
    {
        var found = OutputNotifications(session)
            .Where(payload => payload.GetString("exec") == execId).ToList();
        foreach (var message in session.History.OfType<JsonObject>())
        {
            if (message.GetString("_notification_type") != "exec_output") continue;
            var payload = JsonValues.ParseObject(message.GetString("content").Split('\n', 2)[1]);
            if (payload.GetString("exec") != execId) continue;
            var taskStatus = message["_outbox_task"]?.GetString("status") ?? "running";
            payload["status"] = taskStatus == "running" ? "" : taskStatus;
            found.Add(payload);
        }
        return found;
    }

    private static List<JsonObject> TerminalPayloads(AgentSession session, string execId) =>
        AllExecOutputPayloads(session, execId).Where(payload => payload.GetString("status").Length > 0).ToList();

    private static Task<OutboxHistoryPage> ReadExecHistory(AgentSession session, string execId, long cursor = 0,
        int limit = 1024) =>
        AgentOutbox.ReadHistory(AgentOutbox.Context(session, session.ActiveRun), execId, cursor, limit);

    private static void AssertNoOutboxNotice(AgentSession session, string execId)
    {
        Assert.IsFalse(SessionNotifications.Pending(session.Db).Any(item => item.Id == "run-" + execId));
        Assert.IsFalse(session.History.OfType<JsonObject>().Any(item =>
            item.GetString("_notification_type") == "outbox" &&
            item.GetObject("_outbox_task").GetString("id") == execId));
    }
}
