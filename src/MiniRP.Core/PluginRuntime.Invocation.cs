using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private sealed record ScriptOutput(JsonNode? Value = null, byte[]? Bytes = null);

    private async IAsyncEnumerable<ScriptOutput> RunScript(Invocation invocation, bool binary, [EnumeratorCancellation] CancellationToken ct)
    {
        RequireInvocation(invocation);
        var loop = isolates.For(invocation.Package) ?? throw new InvalidOperationException("The plugin is no longer loaded.");
        var isolate = loop.EnsureIsolate(invocation.Package);
        using var flows = new FlowSession(url => PluginFlow(invocation, url));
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
        await using var readers = new AssetReaders(TimeProvider.System);
        await using var exchange = new PluginScriptExchange(port, loop, isolate, binary);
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
            if (result.GetBoolean("done"))
            {
                ThrowScriptError(invocation, result);
                exchange.Complete();
                var output = result["result"];
                if (output is not null && JsonValues.Serialize(output).Length > 1024 * 1024)
                    throw new InvalidOperationException("Plugin result exceeded 1 MiB.");
                if (!binary)
                {
                    if (invocation.ReceiveAssets is { } receive)
                        output = await receive(session, output, token);
                    yield return new(JsonValues.Clone(output));
                }
                yield break;
            }
            var requests = result.GetArray("requests");
            var replies = flows.Register(result.GetArray("flows"));
            if (requests.Count > 0)
                await ReplyToHostRequests(invocation, requests, replies, grantedFiles, readers, session, codecs, exchange, token);
            if (replies.Count == 0 && binary && result.GetBoolean("ready"))
            {
                request = new() { ["action"] = "pull" };
                continue;
            }
            await flows.Drain(replies, token);
            if (replies.Count == 0) throw new InvalidOperationException("Plugin waited without issuing a host request.");
            request = new() { ["action"] = "resume", ["replies"] = replies };
        }
    }

    private JsonObject StartScript(Invocation invocation, bool binary) => new()
    {
        ["action"] = "start",
        ["payload"] = JsonValues.Serialize(new JsonObject
        {
            ["executionInfo"] = invocation.Execution.Describe(),
            ["callerInfo"] = invocation.Caller.Describe(),
            ["hostSkills"] = HostSkillBindings(invocation.Package, invocation.SkillSource, ActiveWorkspace(invocation)),
            ["services"] = ServiceBindings(invocation.Package, invocation.Environment.GetString("preset")),
            ["service"] = invocation.RpcService, ["handler"] = invocation.Handler, ["event"] = invocation.Event.DeepClone(),
            ["environment"] = new JsonObject(invocation.Environment.Where(pair => !pair.Key.StartsWith('_'))
                .Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, JsonValues.Clone(pair.Value)))),
            ["packageName"] = invocation.Package.PackageName, ["legacy"] = !invocation.Package.UsesActions, ["binary"] = binary
        })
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
        AssetReaders readers, StorageSession session, AssetCodecs codecs, PluginScriptExchange exchange, CancellationToken token)
    {
        foreach (var item in pending)
        {
            token.ThrowIfCancellationRequested();
            exchange.RequireCurrent();
            var reply = new JsonObject { ["id"] = item.GetInt32("id") };
            var method = item.GetString("method");
            try
            {
                var args = item.GetObject("args");
                RequireInvocation(invocation);
                RequireHostSkill(invocation.Package, method, invocation.SkillSource);
                if (method == "assets.pull")
                {
                    if (await readers.Pull(args.GetString("handle"), token) is { } bytesRead)
                    {
                        reply["transfer"] = exchange.StageBinary(bytesRead);
                    }
                    else reply["result"] = null;
                }
                else
                    reply["result"] = await Api(invocation, method, args, grantedFiles, readers, session, codecs, token);
                token.ThrowIfCancellationRequested();
                RequireInvocation(invocation);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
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
            replies.AddNode(reply);
        }
    }
}
