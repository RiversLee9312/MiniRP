using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private sealed record ScriptOutput(JsonNode? Value = null, byte[]? Bytes = null);
    private sealed record IssuedTask(string Ticket, JsonObject Descriptor);

    private async IAsyncEnumerable<ScriptOutput> RunScript(Invocation invocation, bool binary, [EnumeratorCancellation] CancellationToken ct)
    {
        invocation = invocation with { SkillPackages = catalog.Current };
        RequireInvocation(invocation);
        var loop = isolates.For(invocation.Package) ?? throw new InvalidOperationException("The plugin is no longer loaded.");
        var isolate = loop.EnsureIsolate(invocation.Package);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, loop.Token, isolate.Token);
        var token = cancellation.Token;
        using var lease = TrackInvocation(invocation, cancellation);
        using var scope = invocation.Execution.Enter(token);
        try { await isolate.Ready.WaitAsync(token); }
        catch
        {
            if (isolate.Ready.IsCompleted && !isolate.Ready.IsCompletedSuccessfully) loop.Reset(isolate);
            throw;
        }
        using var codecs = new AssetCodecs(mediaFiles, port);
        var preset = invocation.Environment.GetString("preset");
        using var session = new StorageSession(storage, invocation.Package.StorageKey, name =>
        {
            var target = catalog.Current.FirstOrDefault(p => p.PackageName == name && (p.Signed || p.BuiltIn))
                ?? throw new UnauthorizedAccessException("Unknown recipient.");
            RequireScope(target, invocation.Environment.GetString("preset"));
            return target.StorageKey;
        }, new(preset, key => catalog.Current.Any(p => p.StorageKey == key && (p.Signed || p.BuiltIn) && Available(p, preset))));
        await using var flows = new FlowSession(url => PluginFlow(invocation, url),
            url =>
            {
                if (!StorageSession.Owns(url)) return PluginLibraryFlow(invocation, url);
                RequireInvocation(invocation);
                RequireHostSkill(invocation.Package, "Library.watch", invocation.SkillSource);
                if (url.StartsWith(LibraryReferencePrefix, StringComparison.Ordinal)) return WatchLibraryReference(invocation, url);
                return session.WatchLibrary(url);
            }, resolveCommand: id => WatchCommand(invocation, id));
        await using var readers = new AssetReaders();
        await using var exchange = new PluginScriptExchange(port, loop, isolate, Path.Combine(root, "temporary"));
        await using var streams = new ActionStreams(token);
        // The Flow session must dispose after reader and action stream resources
        // so owned Shell processes are cleaned up before the invocation ends.
        var pending = new List<Task<JsonNode?>>();
        var tasks = new Dictionary<string, IssuedTask>(StringComparer.Ordinal);
        var grantedFiles = new HashSet<string>(StringComparer.Ordinal);
        if (invocation.Event["attachment"] is JsonObject attachment) grantedFiles.Add(attachment.GetString("id"));

        var request = StartScript(invocation, binary);
        long receivedBytes = 0;
        while (true)
        {
            RequireInvocation(invocation);
            token.ThrowIfCancellationRequested();
            exchange.RequireCurrent();
            var (result, chunk) = await exchange.Send(request, token);
            token.ThrowIfCancellationRequested();
            RequireInvocation(invocation);
            exchange.RequireCurrent();
            if (result.GetBoolean("binary"))
            {
                if (!binary || chunk is null || (receivedBytes += chunk.Length) > PluginPackage.MaxPackageBytes)
                    throw new IOException("Invalid dynamic asset chunk or asset size.");
                yield return new(Bytes: chunk);
            }
            if (result.GetBoolean("item"))
            {
                if (!invocation.StreamAction || binary) throw new InvalidDataException("Unexpected streaming Action item.");
                var item = result["result"];
                if (invocation.ReceiveAssets is { } receive) item = await receive(session, item, token);
                yield return new(JsonValues.Clone(item));
                request = new() { ["action"] = "pull" };
                continue;
            }
            if (result.GetBoolean("done"))
            {
                ThrowScriptError(invocation, result);
                exchange.Complete();
                var output = result["result"];
                if (invocation.HookDelivery && output is not null)
                    throw new InvalidOperationException("A static Hook Action must return void.");
                if (!binary && !invocation.StreamAction)
                {
                    if (invocation.TaskReturn is { } schema)
                        output = SkillTaskContract.ResolveReferences(output, schema, ResolveTask);
                    if (invocation.ReceiveAssets is { } receive)
                        output = await receive(session, output, token);
                    yield return new(JsonValues.Clone(output));
                }
                yield break;
            }
            var requests = result.GetArray("requests");
            var replies = await flows.Register(result.GetArray("flows"), token);
            if (requests.Count > 0)
                await ReplyToHostRequests(invocation, requests, replies, grantedFiles, tasks, readers, session, codecs, exchange, streams, pending, token);
            if (replies.Count == 0 && (binary || invocation.StreamAction) && result.GetBoolean("ready"))
            {
                request = new() { ["action"] = "pull" };
                continue;
            }
            await flows.Drain(replies, token, pending);
            if (replies.Count == 0) throw new InvalidOperationException("Plugin waited without issuing a host request.");
            request = new() { ["action"] = "resume", ["replies"] = replies };
        }

        JsonObject ResolveTask(JsonNode? locator)
        {
            if (locator is not JsonValue value || !value.TryGetValue<string>(out var ticket) ||
                ticket.Length != 73 || ticket[36] != '/' ||
                !tasks.TryGetValue(ticket[..36], out var task) || task.Ticket != ticket)
                throw new UnauthorizedAccessException("Only a host-issued task from this invocation can be returned.");
            var current = RequirePluginTaskWorkspace(invocation).ReadPluginTask(task.Descriptor.GetString("id"));
            SkillTaskContract.RequireRegistered(task.Descriptor, current);
            return current;
        }
    }

    private AgentWorkspace RequirePluginTaskWorkspace(Invocation invocation)
    {
        RequireInvocation(invocation);
        RequireHostSkill(invocation.Package, "workspace.startShell", invocation.SkillSource);
        return ActiveWorkspace(invocation) ??
            throw new UnauthorizedAccessException("No workspace task context is available to this invocation.");
    }

    private JsonObject StartScript(Invocation invocation, bool binary) => new()
    {
        ["action"] = "start",
        ["payloadValue"] = new JsonObject
        {
            ["executionInfo"] = invocation.Execution.Describe(),
            ["callerInfo"] = invocation.Caller.Describe(),
            ["hostSkills"] = HostSkillBindings(invocation.Package, invocation.SkillSource, ActiveWorkspace(invocation)),
            ["pluginSkills"] = PluginSkillBindings(invocation),
            ["skill"] = invocation.RpcSkill, ["handler"] = invocation.Handler, ["event"] = invocation.Event.DeepClone(),
            ["environment"] = new JsonObject(invocation.Environment.Where(pair => !pair.Key.StartsWith('_'))
                .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, JsonValues.Clone(pair.Value)))),
            ["packageName"] = invocation.Package.PackageName, ["binary"] = binary,
            ["stream"] = invocation.StreamAction, ["taskReturn"] = invocation.TaskReturn?.DeepClone()
        }
    };

    private static void ThrowScriptError(Invocation invocation, JsonObject result)
    {
        if (result.GetString("error") is not { Length: > 0 } error) return;
        if (!invocation.SkillTool) throw new InvalidOperationException(error);

        var diagnostic = result.GetObject("diagnostic");
        var details = diagnostic.GetObject("details");
        details["package"] = invocation.Package.PackageName;
        details["handler"] = invocation.Handler;
        throw new ToolFailure(error, diagnostic.GetString("code", "plugin_handler_error"),
            diagnostic.GetString("phase", "handler"),
            diagnostic.GetString("next_step", "Check the handler error and its fixture or required permissions."), details);
    }

    private async Task ReplyToHostRequests(Invocation invocation, JsonArray pending, JsonArray replies, HashSet<string> grantedFiles,
        Dictionary<string, IssuedTask> tasks, AssetReaders readers, StorageSession session, AssetCodecs codecs, PluginScriptExchange exchange, ActionStreams streams,
        List<Task<JsonNode?>> streaming, CancellationToken token)
    {
        foreach (var item in pending)
        {
            var method = item.GetString("method");
            if (method is "skills.streamNext" or "skills.streamClose" || method.StartsWith("skillTasks.", StringComparison.Ordinal))
                streaming.Add(Reply(item, method));
            else replies.AddNode(await Reply(item, method));
        }

        async Task<JsonNode?> Reply(JsonNode? item, string method)
        {
            token.ThrowIfCancellationRequested();
            exchange.RequireCurrent();
            var reply = new JsonObject { ["id"] = item.GetInt32("id") };
            try
            {
                var args = item.GetObject("args");
                RequireInvocation(invocation);
                if (method.StartsWith("skillTasks.", StringComparison.Ordinal))
                {
                    var operation = method["skillTasks.".Length..];
                    var workspace = RequirePluginTaskWorkspace(invocation);
                    if (!OutboxSkill.IsTransport(operation) || !tasks.ContainsKey(args.GetString("id")))
                        throw new UnauthorizedAccessException("This task is unavailable to the current plugin invocation.");
                    reply["result"] = await workspace.PluginTasks()(operation, args, token);
                    RequireInvocation(invocation);
                    return reply;
                }
                RequireHostSkill(invocation.Package, method, invocation.SkillSource);
                GuestResourceUrls.ReadArguments(method, args);
                var forwarded = new List<JsonObject>();
                if (method == "assets.pull")
                {
                    if (await readers.Pull(args.GetString("handle"), token) is { } bytesRead)
                    {
                        reply["transfer"] = exchange.StageBinary(bytesRead);
                    }
                    else reply["result"] = null;
                }
                else if (method is "skills.streamNext" or "skills.streamClose")
                    reply["result"] = await PluginStreamRequest(invocation, streams, method, args);
                else if (method == "skills.call")
                    reply["result"] = await PluginCall(invocation, args, forwarded.Add, token);
                else
                    reply["result"] = GuestResourceUrls.WriteResult(method,
                        await Api(invocation, method, args, grantedFiles, readers, session, codecs, token));
                token.ThrowIfCancellationRequested();
                RequireInvocation(invocation);
                if (method == "workspace.startShell" && reply["result"] is JsonObject task)
                    forwarded.Add(task);
                if (forwarded.Count != 0)
                {
                    var workspace = RequirePluginTaskWorkspace(invocation);
                    foreach (var descriptor in forwarded)
                        SkillTaskContract.RequireRegistered(descriptor, workspace.ReadPluginTask(descriptor.GetString("id")));
                    foreach (var descriptor in forwarded) IssueTask(descriptor);
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                reply.Remove("result");
                reply.Remove("taskTickets");
                reply["error"] = error.Message;
                if (invocation.SkillTool)
                {
                    var failure = ToolDiagnostics.FromException(invocation.Event.GetString("tool"), null, error);
                    reply["error"] = failure.GetString("error");
                    var diagnostic = (JsonObject)failure.GetObject("diagnostic").DeepClone();
                    if (diagnostic.GetString("phase") == "execution") diagnostic["phase"] = "host_api";
                    if (diagnostic["details"] is not JsonObject details)
                        diagnostic["details"] = details = new();
                    details["api"] = method;
                    reply["diagnostic"] = diagnostic;
                }
            }
            return reply;

            void IssueTask(JsonObject descriptor)
            {
                var id = descriptor.GetString("id");
                if (!tasks.TryGetValue(id, out var issued))
                {
                    issued = new(id + "/" + WorkspaceIds.New(), (JsonObject)descriptor.DeepClone());
                    tasks.Add(id, issued);
                }
                if (reply["taskTickets"] is not JsonObject tickets) reply["taskTickets"] = tickets = new();
                tickets[id] = issued.Ticket;
            }
        }
    }
}
