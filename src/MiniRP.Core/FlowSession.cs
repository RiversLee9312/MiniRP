using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace MiniRP.Core;

// One in-memory source per signed installation, preset and exported field.
// Producers never run guest code or wait for a reader.
internal sealed class FlowTopic
{
    internal sealed record State(JsonNode? Value, PluginAsset? Asset);
    private readonly Lock gate = new();
    private readonly HashSet<Reader> readers = [];
    private State? latest;
    private bool retired;

    internal sealed class Reader(FlowTopic topic, string mode, Action wake, Action<PluginAsset?> authorize) : IDisposable
    {
        private readonly Queue<State> buffer = new();
        private State? previous;
        internal void Offer(State value)
        {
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
                if (topic.retired) throw new InvalidOperationException("The source was unloaded.");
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
        public void Dispose() { lock (topic.gate) topic.readers.Remove(this); }
    }

    internal Reader Open(string mode, Action wake, Action<PluginAsset?> authorize)
    {
        lock (gate)
        {
            if (retired) throw new InvalidOperationException("The source was unloaded.");
            var reader = new Reader(this, mode, wake, authorize);
            if (mode is "current" or "state" && latest is not null) reader.Offer(latest);
            if (mode != "current") readers.Add(reader);
            return reader;
        }
    }

    internal void Emit(JsonNode? data, PluginAsset? asset)
    {
        var state = new State(data?.DeepClone(), asset);
        lock (gate)
        {
            if (retired) return;
            latest = state;
            foreach (var reader in readers) reader.Offer(state);
        }
    }

    internal void Retire()
    {
        lock (gate)
        {
            retired = true;
            latest = null;
            foreach (var reader in readers) reader.Cancel();
            readers.Clear();
        }
    }
}

// Readers are owned by one plugin invocation or Code Mode exec. Register before
// dispatching RPCs in the same batch, then wait only if no other reply can run.
internal sealed class FlowSession(Func<string, FlowSession.Binding> resolve) : IDisposable
{
    internal sealed record Binding(FlowTopic Topic, Action<PluginAsset?> Authorize, Action<string>? Admit = null);
    private sealed record Cursor(string Url, string Mode, FlowTopic.Reader Reader, Action<string>? Admit)
    {
        internal int? Waiting;
    }
    private readonly Dictionary<int, Cursor> cursors = new();
    private readonly Channel<byte> changed = Channel.CreateBounded<byte>(1);

    internal JsonArray Register(JsonArray requests)
    {
        var replies = new JsonArray();
        foreach (var item in requests)
        {
            var id = item.GetInt32("id");
            var key = item.GetInt32("reader");
            var mode = item.GetString("mode");
            var url = item.GetString("url");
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
                if (!cursors.TryGetValue(key, out var cursor))
                {
                    if (cursors.Count >= 128) throw new InvalidOperationException("Too many concurrent flow readers.");
                    var binding = resolve(url);
                    binding.Admit?.Invoke(mode);
                    cursor = new(url, mode, binding.Topic.Open(mode, () => changed.Writer.TryWrite(1), binding.Authorize), binding.Admit);
                    cursors.Add(key, cursor);
                }
                else
                {
                    if (cursor.Url != url || cursor.Mode != mode || cursor.Waiting is not null)
                        throw new InvalidOperationException("Await the pending read first.");
                    cursor.Admit?.Invoke(mode);
                }
                cursor.Waiting = id;
                // Capture current at the point of the peek, before the next Action.
                if (mode == "current") Collect(key, cursor, replies);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or UnauthorizedAccessException)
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
            if (!cursor.Reader.Read(out var state)) return;
            cursor.Waiting = null;
            replies.AddNode(new JsonObject { ["flow"] = id, ["present"] = state is not null, ["value"] = state?.Value?.DeepClone() });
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
