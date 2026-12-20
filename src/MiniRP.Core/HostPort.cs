using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

/// <summary>The native core owns decisions and parsing; the platform owns TLS and browser I/O.</summary>
public sealed class HostPort(Action<JsonObject> emit, CancellationToken lifetime = default)
{
    internal CancellationToken Lifetime { get; } = lifetime;
    // Only a host that implements the Run-owned script Context protocol may
    // opt in. Other hosts retain independent Code Mode isolate lifetimes.
    internal bool SupportsRunVm { get; set; }
    internal bool SupportsRunVmPreparation { get; set; }
    internal bool SupportsCodeModeBundleCache { get; set; }
    private int codeModeBundleCached;
    internal bool CodeModeBundleCached => Volatile.Read(ref codeModeBundleCached) != 0;
    internal void MarkCodeModeBundleCached() => Volatile.Write(ref codeModeBundleCached, 1);
    internal Func<TimeSpan, CancellationToken, Task> ModelRetryDelay { get; init; } = Task.Delay;
    internal Action<AgentRun, string>? RunStateChanged { get; init; }
    readonly ConcurrentDictionary<string, Channel<JsonObject>> pending = new();
    private readonly ConcurrentDictionary<string, byte[]> transfers = new();
    private static readonly byte[] Reserved = [];
    internal const int ChunkBytes = 64 * 1024;

    internal void CloseScriptIsolate(string isolate) => emit(new() { ["kind"] = "plugin_isolate_close", ["isolate"] = isolate });

    internal string ReserveBinary()
    {
        var id = JsonValues.NewId();
        if (!transfers.TryAdd(id, Reserved)) throw new InvalidOperationException("Duplicate binary transfer.");
        return id;
    }

    internal string StageBinary(byte[] bytes)
    {
        var id = ReserveBinary();
        WriteBinary(id, bytes);
        return id;
    }

    public void WriteBinary(string id, byte[] bytes)
    {
        if (bytes.Length is 0 or > ChunkBytes || !transfers.TryUpdate(id, bytes, Reserved))
            throw new InvalidOperationException("Invalid binary transfer.");
    }

    public byte[]? TakeBinary(string id) =>
        transfers.TryRemove(id, out var value) && value.Length > 0 ? value : null;
    public void Reply(JsonObject message)
    {
        if (pending.TryGetValue(message.GetString("id"), out var channel))
        {
            channel.Writer.TryWrite(message);
        }
    }
    public async IAsyncEnumerable<string> Http(JsonObject request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = SkillUrlValue.ReadHttpEndpoint(request["url"]);
        var id = JsonValues.NewId();
        var channel = Channel.CreateUnbounded<JsonObject>();
        pending[id] = channel;
        request["id"] = id;
        request["kind"] = "http_request";
        emit(request);
        var streaming = request.GetBoolean("stream");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var idle = TimeSpan.FromMilliseconds(Math.Clamp(request.GetInt32("read_idle_timeout_ms", 120000), 1000, 600000));
        if (!streaming)
            timeout.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(request.GetInt32("timeout_ms", 240000), 1000, 600000)));
        var decoder = Encoding.UTF8.GetDecoder();
        async ValueTask<JsonObject> ReadPart()
        {
            if (streaming) timeout.CancelAfter(idle);
            try { return await channel.Reader.ReadAsync(timeout.Token); }
            catch (OperationCanceledException) when (streaming && !ct.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                throw new HttpTransportError("The model connection stopped sending data.");
            }
            finally { if (streaming) timeout.CancelAfter(Timeout.InfiniteTimeSpan); }
        }
        try
        {
            while (true)
            {
                var part = await ReadPart();
                if (part.GetString("error") is { Length: > 0 } error)
                {
                    if (part.GetBoolean("network_error")) throw new HttpTransportError(error);
                    throw new IOException(error);
                }

                var status = part.GetInt32("status", 200);
                if (status >= 400)
                {
                    throw new HttpError(status, part.GetString("data"));
                }

                if (part.GetString("data").Length > 0)
                {
                    yield return part.GetString("data");
                }
                if (part.GetString("data_base64").Length > 0)
                {
                    var bytes = Convert.FromBase64String(part.GetString("data_base64"));
                    var characters = new char[bytes.Length + 2];
                    var count = decoder.GetChars(bytes, characters, flush: part.GetBoolean("done"));
                    if (count > 0)
                    {
                        yield return new string(characters, 0, count);
                    }
                }

                if (part.GetBoolean("done"))
                {
                    yield break;
                }
            }
        }
        finally { pending.TryRemove(id, out _); emit(new() { ["kind"] = "cancel_io", ["id"] = id }); }
    }
    public async Task<JsonObject> Request(JsonObject request, CancellationToken ct) =>
        (await RequestJson(request, ct))?.AsObject() ?? new();

    internal async Task<JsonNode?> RequestJson(JsonObject request, CancellationToken ct)
    {
        var body = new StringBuilder();
        await foreach (var chunk in Http(request, ct))
        {
            body.Append(chunk);
        }

        return JsonNode.Parse(body.ToString());
    }

    internal sealed class HttpError(int status, string body) : IOException($"HTTP {status}: {body}")
    {
        internal int Status { get; } = status;
    }

    internal sealed class HttpTransportError(string message) : IOException(message);

    internal sealed class PlatformError(string operation, string message, bool timedOut = false) : IOException(message)
    {
        internal string Operation { get; } = operation;
        internal bool TimedOut { get; } = timedOut;
    }

    public async Task<JsonObject> Browser(string job, string tool, JsonObject args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (tool == "browser_navigate") _ = SkillUrlValue.Read(args["url"], "web");
        var id = JsonValues.NewId();
        var channel = Channel.CreateUnbounded<JsonObject>();
        pending[id] = channel;
        emit(new()
        {
            ["kind"] = "browser_request",
            ["id"] = id,
            ["job"] = job,
            ["tool"] = tool,
            ["arguments"] = args.DeepClone()
        });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            var result = await channel.Reader.ReadAsync(timeout.Token);
            if (result.GetBoolean("preparing"))
            {
                // The desktop host manages download, startup, and browser I/O deadlines.
                timeout.CancelAfter(Timeout.InfiniteTimeSpan);
                result = await channel.Reader.ReadAsync(timeout.Token);
            }
            if (result.GetString("error").Length > 0)
            {
                throw new PlatformError(tool, result.GetString("error"));
            }

            return result.GetObject("result");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw new PlatformError(tool, "The browser operation timed out.", timedOut: true);
        }
        finally { pending.TryRemove(id, out _); emit(new() { ["kind"] = "cancel_io", ["id"] = id }); }
    }

    internal async Task<JsonObject> CallHost(string kind, JsonObject request, CancellationToken ct, TimeSpan? timeout = null)
    {
        ct.ThrowIfCancellationRequested();
        if (kind == "plugin_http") _ = SkillUrlValue.ReadHttpEndpoint(request["url"]);
        using var deadline = timeout is null ? null : CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (timeout is { } duration) deadline!.CancelAfter(duration);
        var id = JsonValues.NewId();
        var channel = Channel.CreateUnbounded<JsonObject>();
        pending[id] = channel;
        request["id"] = id;
        request["kind"] = kind;
        emit(request);
        var received = false;
        try
        {
            var reply = await channel.Reader.ReadAsync(deadline?.Token ?? ct).ConfigureAwait(false);
            received = true;
            if (reply.GetString("error") is { Length: > 0 } error)
                throw new PlatformError(kind, error, reply.GetBoolean("timed_out"));
            var result = reply.GetObject("result");
            // The caller can embed this result directly in a reply to V8.
            reply.Remove("result");
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline?.IsCancellationRequested == true)
        {
            throw new PlatformError(kind, $"Platform request {kind} timed out.", timedOut: true);
        }
        finally
        {
            pending.TryRemove(id, out _);
            if (!received) emit(new() { ["kind"] = "cancel_io", ["id"] = id });
        }
    }
}
