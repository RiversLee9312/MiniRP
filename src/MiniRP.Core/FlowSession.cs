using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

internal sealed record FlowGap(long Skipped);

// One in-memory source per signed installation, preset and exported field.
// Producers never run guest code or wait for a reader.
internal sealed class FlowTopic
{
    private enum SourceState { Open, Completed, Retired }

    internal const int SharedCapacity = 64;
    internal sealed record State(JsonNode? Value, PluginAsset? Asset, string? Revision);
    private readonly Lock gate = new();
    private readonly HashSet<Reader> readers = [];
    private State? latest;
    private SourceState state;

    internal sealed class Reader(FlowTopic topic, string mode, Action wake, Action<PluginAsset?> authorize,
        Predicate<PluginAsset?>? matches) : IDisposable
    {
        private readonly Queue<State> buffer = new();
        private State? previous;
        private long skipped;
        private bool faulted;
        internal void Offer(State value)
        {
            if (matches?.Invoke(value.Asset) == false) return;
            if (mode == "state")
            {
                buffer.Clear();
            }
            else if (mode == "shared")
            {
                // Keep the buffered prefix in order and remember every value
                // that cannot be appended. Reporting a gap is explicit; dropping
                // the oldest value would silently change the sequence.
                if (faulted) return;
                if (skipped != 0 || buffer.Count == SharedCapacity)
                {
                    skipped++;
                    return;
                }
            }
            else if (mode == "next" && buffer.Count != 0) return;
            buffer.Enqueue(value);
            wake();
        }

        internal bool Read(out State? value, out FlowGap? gap)
        {
            gap = null;
            FlowGap? pending = null;
            lock (topic.gate)
            {
                if (topic.state == SourceState.Retired) throw new InvalidOperationException("The source was unloaded.");
                if (mode == "shared" && buffer.Count == 0 && skipped != 0)
                {
                    pending = new FlowGap(skipped);
                    skipped = 0;
                    faulted = true;
                    value = null;
                }
                else if (!buffer.TryDequeue(out value) && mode != "current") return false;
            }
            if (pending is not null)
            {
                authorize(null);
                gap = pending;
                return true;
            }
            authorize(value?.Asset);
            if (mode == "state")
            {
                if (previous is not null && JsonNode.DeepEquals(previous.Value, value?.Value)) return false;
                previous = value;
            }
            return true;
        }

        internal bool Read(out State? value)
        {
            if (!Read(out value, out var gap)) return false;
            if (gap is not null) throw FlowGapException(gap);
            return true;
        }

        internal static InvalidOperationException FlowGapException(FlowGap gap) =>
            new($"The SharedFlow missed {gap.Skipped} value(s); resynchronize it.");

        internal void Cancel() => wake();
        internal bool Completed { get { lock (topic.gate) return (topic.state == SourceState.Completed && buffer.Count == 0 && skipped == 0) || faulted; } }
        public void Dispose() { lock (topic.gate) topic.readers.Remove(this); }
    }

    internal Reader Open(string mode, Action wake, Action<PluginAsset?> authorize, Predicate<PluginAsset?>? matches = null)
    {
        lock (gate)
        {
            if (state == SourceState.Retired) throw new InvalidOperationException("The source was unloaded.");
            var reader = new Reader(this, mode, wake, authorize, matches);
            if (mode is "current" or "state" && latest is not null) reader.Offer(latest);
            if (mode != "current") readers.Add(reader);
            return reader;
        }
    }

    internal void Emit(JsonNode? data, PluginAsset? asset, string? revision = null)
    {
        var value = new State(data?.DeepClone(), asset, revision);
        lock (gate)
        {
            if (state != SourceState.Open) return;
            latest = value;
            foreach (var reader in readers) reader.Offer(value);
        }
    }

    internal void Complete()
    {
        lock (gate)
        {
            if (state != SourceState.Open) return;
            state = SourceState.Completed;
            foreach (var reader in readers) reader.Cancel();
        }
    }

    internal void Retire()
    {
        lock (gate)
        {
            state = SourceState.Retired;
            latest = null;
            foreach (var reader in readers) reader.Cancel();
            readers.Clear();
        }
    }
}

// Readers are owned by one plugin invocation or Code Mode exec. Register before
// dispatching RPCs in the same batch, then wait only if no other reply can run.
internal sealed class FlowSession : IDisposable, IAsyncDisposable
{
    internal sealed record Binding(FlowTopic Topic, Action<PluginAsset?> Authorize, Action<string>? Admit = null,
        FlowOrigin? Durable = null, Predicate<PluginAsset?>? Matches = null, Func<FlowTopic.State?, JsonNode?>? Project = null);

    internal sealed record Source(string Type, string Value)
    {
        internal static Source Read(JsonNode? value)
        {
            if (value is not JsonObject { Count: 2 } source) throw new ArgumentException("Expected an authorized Flow source.");
            var type = source.GetString("type");
            var href = source.GetString("href");
            return type switch
            {
                "actionFlow" => new(type, WorkspaceIds.Require(source.GetString("id"))),
                "subagentRun" => new(type, WorkspaceIds.Require(source.GetString("id"))),
                "sessionCommand" => new(type, WorkspaceIds.Require(source.GetString("id"))),
                "roomLifecycle" => new(type, WorkspaceIds.Require(source.GetString("id"))),
                "asset" => new(type, AssetUrlValue.Read(source)),
                "library" => new(type, AssetUrlValue.Read(source["url"])),
                "hook" when href.StartsWith("minirp://hooks/", StringComparison.Ordinal) && PluginActions.Parse(href).Url == href => new(type, href),
                _ => throw new ArgumentException("Expected an authorized Flow source.")
            };
        }
    }

    private sealed record Cursor(Source Input, string Mode, FlowTopic.Reader Reader, Binding Binding)
    {
        internal int? Waiting;
    }

    private static readonly AsyncLocal<FlowSession?> current = new();
    internal static FlowSession? Current => current.Value is { disposed: false } session ? session : null;

    private readonly Func<string, Binding> resolve;
    private readonly Func<string, Binding>? resolveLibrary;
    private readonly Func<string, Binding>? resolveSubagent;
    private readonly Func<string, Binding>? resolveCommand;
    private readonly Func<string, Binding>? resolveLifecycle;
    private readonly Func<string, CancellationToken, ValueTask<Binding>>? resolveProjectedLibrary;
    private readonly Dictionary<int, Cursor> cursors = new();
    private readonly ConcurrentDictionary<string, Binding> actionFlows = new(StringComparer.Ordinal);
    private readonly List<Func<CancellationToken, Task>> cleanups = [];
    private readonly Lock cleanupGate = new();
    private readonly Channel<byte> changed = Channel.CreateBounded<byte>(1);
    private readonly FlowSession? previous;
    private Task? disposing;
    private bool disposed;

    public FlowSession(Func<string, Binding> resolve,
        Func<string, Binding>? resolveLibrary = null,
        Func<string, Binding>? resolveSubagent = null,
        Func<string, Binding>? resolveCommand = null,
        Func<string, Binding>? resolveLifecycle = null,
        Func<string, CancellationToken, ValueTask<Binding>>? resolveProjectedLibrary = null)
    {
        this.resolve = resolve;
        this.resolveLibrary = resolveLibrary;
        this.resolveSubagent = resolveSubagent;
        this.resolveCommand = resolveCommand;
        this.resolveLifecycle = resolveLifecycle;
        this.resolveProjectedLibrary = resolveProjectedLibrary;
        previous = current.Value;
        current.Value = this;
    }

    internal string Export(FlowTopic topic, string mode, Action<PluginAsset?>? authorize = null, Action? authorizeRead = null)
    {
        if (disposed) throw new InvalidOperationException("The execution has ended.");
        var id = WorkspaceIds.New();
        Action<string> admit = mode switch
        {
            "state" => value =>
            {
                if (value is not ("state" or "current" or "next"))
                    throw new ArgumentException("An Action state Flow uses StateFlow.");
            },
            "shared" => value =>
            {
                if (value is not ("shared" or "next"))
                    throw new ArgumentException("An Action shared Flow uses SharedFlow.");
            },
            _ => throw new ArgumentException("Invalid Flow mode.")
        };
        var binding = new Binding(topic, authorize ?? (_ => { }), value =>
        {
            admit(value);
            authorizeRead?.Invoke();
        });
        if (!actionFlows.TryAdd(id, binding)) throw new InvalidOperationException("The Flow is unavailable.");
        return id;
    }

    private Binding ResolveActionFlow(string id) =>
        actionFlows.TryGetValue(id, out var binding) && !disposed
            ? binding : throw new UnauthorizedAccessException("This Flow is unavailable.");

    internal void RegisterCleanup(Func<CancellationToken, Task> cleanup)
    {
        lock (cleanupGate)
        {
            if (disposed) throw new InvalidOperationException("The execution has ended.");
            cleanups.Add(cleanup);
        }
    }

    internal async ValueTask<JsonArray> Register(JsonArray requests, CancellationToken token = default)
    {
        if (disposed) throw new InvalidOperationException("The execution has ended.");
        var replies = new JsonArray();
        foreach (var item in requests)
        {
            var id = item.GetInt32("id");
            var key = item.GetInt32("reader");
            var mode = item.GetString("mode");
            try
            {
                if (mode == "close")
                {
                    Close(key, replies);
                    replies.AddNode(new JsonObject { ["flow"] = id });
                    continue;
                }
                if (mode is not ("current" or "next" or "state" or "shared") || key <= 0 || id <= 0)
                    throw new ArgumentException("Invalid flow read.");
                var source = Source.Read(item?["source"]);
                if (!cursors.TryGetValue(key, out var cursor))
                {
                    if (cursors.Count >= 128) throw new InvalidOperationException("Too many concurrent flow readers.");
                    var binding = source.Type switch
                    {
                        "actionFlow" => ResolveActionFlow(source.Value),
                        "library" => resolveProjectedLibrary is not null ? await resolveProjectedLibrary(source.Value, token) :
                            (resolveLibrary ?? throw new UnauthorizedAccessException("This Library Flow is unavailable."))(source.Value),
                        "subagentRun" => (resolveSubagent ?? throw new UnauthorizedAccessException("This subagent run is unavailable."))(source.Value),
                        "sessionCommand" => (resolveCommand ?? throw new UnauthorizedAccessException("This workspace command is unavailable."))(source.Value),
                        "roomLifecycle" => (resolveLifecycle ?? throw new UnauthorizedAccessException("This lifecycle request is unavailable."))(source.Value),
                        _ => resolve(source.Value)
                    };
                    binding.Admit?.Invoke(mode);
                    cursor = new(source, mode, binding.Topic.Open(mode, () => changed.Writer.TryWrite(1),
                        binding.Authorize, binding.Matches), binding);
                    cursors.Add(key, cursor);
                }
                else
                {
                    if (cursor.Input != source || cursor.Mode != mode || cursor.Waiting is not null)
                        throw new InvalidOperationException("Await the pending read first.");
                    cursor.Binding.Admit?.Invoke(mode);
                }
                cursor.Waiting = id;
                // Capture current at the point of the peek, before the next Action.
                if (mode == "current") Collect(key, cursor, replies);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or UnauthorizedAccessException or IOException)
            {
                replies.AddNode(new JsonObject { ["flow"] = id, ["error"] = e.Message });
            }
        }
        return replies;
    }

    private void Close(int key, JsonArray replies)
    {
        if (!cursors.Remove(key, out var cursor)) return;
        cursor.Reader.Dispose();
        if (cursor.Waiting is int waiting)
            replies.AddNode(new JsonObject { ["flow"] = waiting, ["closed"] = true });
    }

    private void Collect(int key, Cursor cursor, JsonArray replies)
    {
        if (cursor.Waiting is not int id) return;
        try
        {
            if (!cursor.Reader.Read(out var state, out var gap))
            {
                if (cursor.Reader.Completed) Close(key, replies);
                return;
            }
            cursor.Waiting = null;
            if (gap is not null)
            {
                Close(key, replies);
                replies.AddNode(new JsonObject
                {
                    ["flow"] = id,
                    ["present"] = false,
                    ["gap"] = new JsonObject { ["skipped"] = gap.Skipped },
                    ["needsResync"] = true
                });
                return;
            }
            var value = cursor.Binding.Project is { } project ? project(state) : state?.Value?.DeepClone();
            replies.AddNode(new JsonObject { ["flow"] = id, ["present"] = state is not null, ["value"] = value });
            if (cursor.Mode is "current" or "next") Close(key, replies);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            cursor.Waiting = null;
            Close(key, replies);
            replies.AddNode(new JsonObject { ["flow"] = id, ["error"] = e.Message });
        }
    }

    internal async Task Drain(JsonArray replies, CancellationToken ct, List<Task<JsonNode?>>? actions = null)
    {
        while (true)
        {
            foreach (var (key, cursor) in cursors.ToArray()) Collect(key, cursor, replies);
            if (actions is not null)
            {
                var retained = 0;
                for (var i = 0; i < actions.Count; i++)
                {
                    var action = actions[i];
                    if (action.IsCompleted) replies.Add(await action);
                    else actions[retained++] = action;
                }
                actions.RemoveRange(retained, actions.Count - retained);
            }
            if (replies.Count != 0) return;
            var reading = cursors.Values.Any(c => c.Waiting.HasValue);
            if (actions is not { Count: > 0 })
            {
                if (!reading) return;
                await changed.Reader.ReadAsync(ct);
                continue;
            }
            // Resume a ready Promise even if another one depends on its continuation.
            // Never leave a competing reader behind when the action wins.
            if (!reading) await Task.WhenAny(actions).WaitAsync(ct);
            else
            {
                using var read = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var signal = changed.Reader.ReadAsync(read.Token).AsTask();
                await Task.WhenAny(actions.Cast<Task>().Append(signal));
                await read.CancelAsync();
                ct.ThrowIfCancellationRequested();
            }
        }
    }

    private Task BeginDispose()
    {
        lock (cleanupGate)
        {
            if (disposing is not null) return disposing;
            disposed = true;
            if (ReferenceEquals(current.Value, this)) current.Value = previous;
            return disposing = DisposeCoreAsync();
        }
    }

    private async Task DisposeCoreAsync()
    {
        Func<CancellationToken, Task>[] tasks;
        lock (cleanupGate)
        {
            tasks = cleanups.ToArray();
            cleanups.Clear();
        }
        foreach (var cleanup in tasks)
        {
            try { await cleanup(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceError("Flow cleanup failed: {0}", error.Message);
            }
        }
        foreach (var (_, binding) in actionFlows) binding.Topic.Retire();
        actionFlows.Clear();
    }

    public void Dispose() => BeginDispose().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync() => await BeginDispose().ConfigureAwait(false);
}
