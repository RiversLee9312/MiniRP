using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Read only the counters needed for the sheet. Never copy prompts, tool arguments,
// model endpoints or private message bodies into a details response.
internal sealed class ConversationDetails
{
    private readonly HashSet<string> requests = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonObject> linked = new(StringComparer.Ordinal);
    private readonly HashSet<string> blocks = new(StringComparer.Ordinal);
    private int messages, tools;
    private bool partial, estimated;
    private long? input, output, cached, reasoning, duration, firstText, context, window;
    private string model = "";
    private long latest;

    internal void ReadTranscript(IEnumerable<JsonObject> source, string target)
    {
        var items = source.Where(item => !item.GetBoolean("_harness_hidden")).ToArray();
        var begin = 0;
        var end = items.Length;
        if (target.Length > 0)
        {
            begin = Array.FindLastIndex(items, block => block.GetString("id") == target);
            if (begin < 0) throw new ArgumentException("The message is no longer available.");
            end = begin + 1;
            var marker = items[begin];
            if (marker.GetString("kind") == "reply_end" && marker.GetString("first_block") is { Length: > 0 } first)
            {
                var start = Array.FindLastIndex(items, begin, block => block.GetString("id") == first);
                if (start >= 0) begin = start;
                else partial = true;
            }
        }

        var prose = false;
        for (var i = begin; i < end; i++)
        {
            var item = items[i];
            var id = item.GetString("id");
            if (target.Length > 0 && id.Length > 0) blocks.Add(id);
            var kind = item.GetString("kind", item.GetString("role"));
            if (item.GetString("tool").Length > 0) tools++;
            else if (kind == "reply_end")
            {
                messages++;
                prose = false;
            }
            else if (kind is "user" or "system" or "assistant" or "copilot_status")
            {
                if (prose && !item.GetBoolean("interjection")) { messages++; prose = false; }
                messages++;
            }
            else if (!item.GetBoolean("interrupted") && !item.GetBoolean("retrying") &&
                (item.GetString("content").Length > 0 || item.ContainsKey("open_ui"))) prose = true;
            if (item["_measurement"] is JsonObject metric) linked.TryAdd(metric.GetString("id", id), metric);
            if (item.GetString("_request_block") is { Length: > 0 } request && target.Length > 0) blocks.Add(request);
        }
        if (prose) messages++;
        if (target.Length > 0) messages = 1;
    }

    // Older transcripts did not link tool-only turns to measurements. Match their
    // generated blocks to the execution log and include sibling calls in that run.
    internal void ReadJournal(string path, bool single)
    {
        if (!File.Exists(path)) return;
        using var db = MemoryDb.ReadOnly(path);
        db.Execute("BEGIN");
        // The key index is much smaller than the payloads. A single-reply query
        // never decodes measurements for the rest of a long conversation.
        if (single)
        {
            var runs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in db.Query("SELECT key FROM entries WHERE key GLOB ? ORDER BY rowid", AgentRun.Measurements + "*"))
            {
                var key = row["key"];
                var split = key.LastIndexOf('/');
                var id = key[(split + 1)..];
                if (blocks.Contains(id) || linked.ContainsKey(id)) runs.Add(key[..split]);
            }
            foreach (var run in runs)
                foreach (var row in db.Query("SELECT key,content FROM entries WHERE key >= ? AND key < ? ORDER BY rowid",
                    run + "/", run + "0")) Record(row);
        }
        else
        {
            long cursor = 0;
            do
            {
                var page = db.Query("SELECT rowid,key,content FROM entries WHERE rowid > ? AND key GLOB ? ORDER BY rowid LIMIT 256",
                    cursor, AgentRun.Measurements + "*");
                foreach (var row in page) Record(row);
                if (page.Count < 256) break;
                cursor = long.Parse(page[^1]["rowid"], System.Globalization.CultureInfo.InvariantCulture);
            } while (true);
        }
        db.Execute("COMMIT");

        void Record(Dictionary<string, string> row)
        {
            var key = row["key"];
            try { Measure(key[(key.LastIndexOf('/') + 1)..], JsonValues.ParseObject(row["content"])); }
            catch (System.Text.Json.JsonException) { partial = true; }
        }
    }

    internal void Measure(string id, JsonObject metric)
    {
        if (id.Length == 0 || !requests.Add(id)) return;
        var usage = metric.GetObject("usage");
        var sent = Count(usage, "input_tokens");
        var received = Count(usage, "output_tokens");
        partial |= sent is null || received is null;
        Add(ref input, sent);
        Add(ref output, received);
        Add(ref cached, Count(usage, "cached_input_tokens"));
        Add(ref reasoning, Count(usage, "reasoning_tokens"));
        Add(ref duration, Count(metric, "request_ms"));
        firstText ??= Count(metric, "first_text_ms");
        // Room and member projections combine independent transcripts, so iteration
        // order alone cannot tell us which model supplied the most recent context.
        if (long.TryParse(metric["finished_at_ms"]?.ToString(), out var finished))
        {
            if (finished < latest) return;
            latest = finished;
        }
        else if (latest != 0) return;
        context = sent ?? Count(metric, "estimated_input_tokens");
        estimated = context.HasValue && !sent.HasValue;
        window = Count(metric, "context_window");
        model = metric.GetString("model");
    }

    private static long? Count(JsonObject source, string key) =>
        long.TryParse(source[key]?.ToString(), out var count) && count is >= 0 and <= int.MaxValue ? count : null;

    private static void Add(ref long? sum, long? value)
    {
        if (value.HasValue) sum = (sum ?? 0) + value.Value;
    }

    internal JsonObject Describe(Provider? fallback = null)
    {
        foreach (var (id, metric) in linked) Measure(id, metric);
        var current = fallback is { Model.Length: > 0 } && (requests.Count == 0 || model == fallback.Model)
            ? fallback : null;
        return new()
        {
            ["messages"] = messages, ["tools"] = tools, ["requests"] = requests.Count,
            ["input_tokens"] = input, ["output_tokens"] = output, ["cached_tokens"] = cached,
            ["reasoning_tokens"] = reasoning, ["duration_ms"] = duration, ["first_text_ms"] = firstText,
            ["model"] = current?.Model ?? model, ["context_tokens"] = context, ["context_window"] = window ?? current?.ContextWindow,
            ["estimated"] = estimated, ["partial"] = partial
        };
    }
}
