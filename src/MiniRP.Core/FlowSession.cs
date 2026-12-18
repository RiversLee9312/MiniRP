using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

// One in-memory source per signed installation, preset and exported field.
// Producers never run guest code or wait for a reader.
internal sealed class FlowTopic
{
    private enum SourceState { Open, Completed, Retired }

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
        internal void Offer(State value)
        {
            if (matches?.Invoke(value.Asset) == false) return;
            if (mode == "state")
            {
                buffer.Clear();
            }
            else if (mode == "shared" && buffer.Count == 64) buffer.Dequeue();
            else if (mode == "next" && buffer.Count != 0) return;
            buffer.Enqueue(value);
            wake();
        }

        internal bool Read(out State? value)
        {
            lock (topic.gate)
            {
                if (topic.state == SourceState.Retired) throw new InvalidOperationException("The source was unloaded.");
                if (!buffer.TryDequeue(out value) && mode != "current") return false;
            }
            authorize(value?.Asset);
            if (mode == "state")
            {
                if (previous is not null && JsonNode.DeepEquals(previous.Value, value?.Value)) return false;
                previous = value;
            }
            return true;
        }

        internal void Cancel() => wake();
        internal bool Completed { get { lock (topic.gate) return topic.state == SourceState.Completed && buffer.Count == 0; } }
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
internal sealed class FlowSession(Func<string, FlowSession.Binding> resolve,
    Func<string, FlowSession.Binding>? resolveShell = null,
    Func<string, FlowSession.Binding>? resolveLibrary = null,
    Func<string, FlowSession.Binding>? resolveSubagent = null,
    Func<string, FlowSession.Binding>? resolveCommand = null,
    Func<string, FlowSession.Binding>? resolveLifecycle = null,
    Func<string, CancellationToken, ValueTask<FlowSession.Binding>>? resolveProjectedLibrary = null) : IDisposable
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
                "shellJob" => new(type, WorkspaceIds.Require(source.GetString("id"))),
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
    private readonly Dictionary<int, Cursor> cursors = new();
    private readonly Channel<byte> changed = Channel.CreateBounded<byte>(1);

    internal async ValueTask<JsonArray> Register(JsonArray requests, CancellationToken token = default)
    {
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
                        "shellJob" => (resolveShell ?? throw new UnauthorizedAccessException("This Shell job is unavailable."))(source.Value),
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
            if (!cursor.Reader.Read(out var state))
            {
                if (cursor.Reader.Completed) Close(key, replies);
                return;
            }
            cursor.Waiting = null;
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
            foreach (var (key, cursor) in cursors) Collect(key, cursor, replies);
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

    public void Dispose()
    {
        foreach (var cursor in cursors.Values) cursor.Reader.Dispose();
        cursors.Clear();
        changed.Writer.TryComplete();
    }
}
