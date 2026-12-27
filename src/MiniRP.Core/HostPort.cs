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
    private readonly ConcurrentDictionary<string, ScriptOutputBinding> scriptOutputs = new(StringComparer.Ordinal);
    private sealed record ScriptOutputBinding(string Isolate, ExecOutput Output);
    private sealed class ScriptOutputRegistration(HostPort owner, string run, ScriptOutputBinding binding) : IDisposable
    {
        public void Dispose() =>
            ((ICollection<KeyValuePair<string, ScriptOutputBinding>>)owner.scriptOutputs)
                .Remove(new(run, binding));
    }
    private sealed class TransferEntry
    {
        internal readonly object Gate = new();
        internal byte[]? Bytes;
        internal FileStream? Stream;
        internal bool Removed;
        internal bool Abandoned;
    }
    private readonly ConcurrentDictionary<string, TransferEntry> transfers = new();
    private const int MaxAbandonedTransfers = 1024;
    private static readonly long AbandonedTransferLeaseMs = (long)TimeSpan.FromMinutes(5).TotalMilliseconds;
    private readonly Lock abandonedGate = new();
    private readonly Dictionary<string, long> abandonedTransfers = new(StringComparer.Ordinal);
    private readonly Queue<(string Id, long Expires)> abandonedOrder = new();
    private static readonly byte[] Reserved = [];
    internal const int ChunkBytes = 64 * 1024;

    internal void CloseScriptIsolate(string isolate) => emit(new() { ["kind"] = "plugin_isolate_close", ["isolate"] = isolate });

    /// <summary>Routes console blocks emitted by one platform script run to its ordered exec output.</summary>
    internal IDisposable RegisterScriptOutput(string run, string isolate, ExecOutput output)
    {
        var binding = new ScriptOutputBinding(isolate, output);
        if (!scriptOutputs.TryAdd(run, binding))
            throw new InvalidOperationException("A script output is already registered for this run.");
        return new ScriptOutputRegistration(this, run, binding);
    }

    /// <summary>
    /// Receives a console block pushed by the platform isolate during synchronous
    /// guest execution. Transport dispatch calls this before the step reply, so
    /// host order matches print order.
    /// </summary>
    internal void ScriptOutput(JsonObject message)
    {
        var run = message.GetString("run");
        var isolate = message.GetString("isolate");
        if (!scriptOutputs.TryGetValue(run, out var binding) ||
            !string.Equals(binding.Isolate, isolate, StringComparison.Ordinal)) return;
        var text = message["text"] is JsonValue value && value.TryGetValue<string>(out var content) ? content : "";
        binding.Output.AppendLog(message.GetBoolean("stderr"), text);
    }

    internal string ReserveBinary()
    {
        var id = JsonValues.NewId();
        if (!transfers.TryAdd(id, new TransferEntry { Bytes = Reserved })) throw new InvalidOperationException("Duplicate binary transfer.");
        return id;
    }

    internal string StageBinary(byte[] bytes)
    {
        var id = ReserveBinary();
        WriteBinary(id, bytes);
        return id;
    }

    internal string StageStream(string path)
    {
        var id = JsonValues.NewId();
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkBytes,
            FileOptions.SequentialScan | FileOptions.Asynchronous);
        var entry = new TransferEntry { Stream = stream };
        if (!transfers.TryAdd(id, entry))
        {
            stream.Dispose();
            throw new InvalidOperationException("Duplicate binary transfer.");
        }
        return id;
    }

    public void WriteBinary(string id, byte[] bytes)
    {
        if (bytes.Length is 0 or > ChunkBytes) throw new InvalidOperationException("Invalid binary transfer.");
        if (!transfers.TryGetValue(id, out var entry))
        {
            // Only an upload explicitly abandoned by its owning call is
            // idempotent for a late frame. Unknown, completed or duplicate
            // writes still fail as protocol errors.
            if (IsAbandonedTransfer(id)) return;
            throw new InvalidOperationException("Invalid binary transfer.");
        }
        lock (entry.Gate)
        {
            if (entry.Abandoned) return;
            if (entry.Removed || entry.Stream is not null || !ReferenceEquals(entry.Bytes, Reserved))
                throw new InvalidOperationException("Invalid binary transfer.");
            entry.Bytes = bytes;
        }
    }

    internal void AbandonBinary(string id)
    {
        if (!transfers.ContainsKey(id)) return;
        var expires = Environment.TickCount64 + AbandonedTransferLeaseMs;
        lock (abandonedGate)
        {
            abandonedTransfers[id] = expires;
            abandonedOrder.Enqueue((id, expires));
            PruneAbandonedLocked(Environment.TickCount64);
        }
        if (!transfers.TryRemove(id, out var entry)) return;
        lock (entry.Gate)
        {
            entry.Abandoned = true;
            entry.Removed = true;
            var stream = entry.Stream;
            entry.Stream = null;
            entry.Bytes = null;
            stream?.Dispose();
        }
    }

    private bool IsAbandonedTransfer(string id)
    {
        var now = Environment.TickCount64;
        lock (abandonedGate)
        {
            PruneAbandonedLocked(now);
            return abandonedTransfers.ContainsKey(id);
        }
    }

    private void PruneAbandonedLocked(long now)
    {
        while (abandonedOrder.TryPeek(out var oldest) &&
               (oldest.Expires <= now || abandonedTransfers.Count > MaxAbandonedTransfers))
        {
            abandonedOrder.Dequeue();
            if (abandonedTransfers.TryGetValue(oldest.Id, out var expires) && expires == oldest.Expires)
                abandonedTransfers.Remove(oldest.Id);
        }
    }

    public byte[]? TakeBinary(string id)
    {
        if (!transfers.TryGetValue(id, out var entry)) return null;
        lock (entry.Gate)
        {
            if (entry.Removed || entry.Abandoned) return null;
            if (entry.Stream is { } stream)
            {
                var buffer = new byte[ChunkBytes];
                int read;
                try { read = stream.Read(buffer, 0, buffer.Length); }
                catch { ReleaseBinary(id); throw; }
                if (read <= 0)
                {
                    ReleaseBinary(id);
                    return null;
                }
                return read == buffer.Length ? buffer : buffer[..read];
            }
            entry.Removed = true;
            transfers.TryRemove(new KeyValuePair<string, TransferEntry>(id, entry));
            var value = entry.Bytes;
            return value is { Length: > 0 } ? value : null;
        }
    }

    internal void ReleaseBinary(string id)
    {
        if (!transfers.TryRemove(id, out var entry)) return;
        lock (entry.Gate)
        {
            entry.Removed = true;
            var stream = entry.Stream;
            entry.Stream = null;
            stream?.Dispose();
        }
    }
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
