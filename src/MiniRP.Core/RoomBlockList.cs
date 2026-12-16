using System.Collections;
using System.Globalization;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The room gate protects transcript reads and mutations. Keep the list identity
// stable when a write promotes a paged room to the editable transcript.
internal sealed class RoomBlockList : IList<JsonNode?>
{
    private readonly string path;
    private readonly string revision;
    private readonly int count;
    private readonly JsonArray summaries;
    private readonly JsonArray?[] pages;
    private JsonArray? materialized;

    internal RoomBlockList(string path, string revision, int count, JsonArray summaries)
    {
        if (count < 0 || summaries.Count != (count + (long)RoomLibrary.PageSize - 1) / RoomLibrary.PageSize)
            throw new InvalidDataException("Invalid room transcript page count.");
        this.path = path;
        this.revision = revision;
        this.count = count;
        this.summaries = summaries;
        pages = new JsonArray?[summaries.Count];
        for (var i = 0; i < summaries.Count; i++)
            if (summaries[i].GetString("panes").Length != PageLength(i))
                throw new InvalidDataException("Invalid room transcript index.");
    }

    private int PageLength(int page) => Math.Min(RoomLibrary.PageSize, count - page * RoomLibrary.PageSize);
    internal bool IsPaged => materialized is null;
    internal int LoadedPages => pages.Count(page => page is not null);
    public int Count => materialized?.Count ?? count;
    public bool IsReadOnly => true;

    private JsonArray Page(int index)
    {
        if (pages[index] is { } existing) return existing;
        var page = RoomLibrary.ReadPage(path, revision, "blocks", index);
        if (page.Count != PageLength(index)) throw new InvalidDataException("Incomplete room transcript page.");
        return pages[index] = page;
    }

    public JsonNode? this[int index]
    {
        get
        {
            if (materialized is not null) return materialized[index];
            if ((uint)index >= (uint)count) throw new ArgumentOutOfRangeException(nameof(index));
            return Page(index / RoomLibrary.PageSize)[index % RoomLibrary.PageSize];
        }
        set => throw new NotSupportedException();
    }

    internal JsonArray Materialize()
    {
        if (materialized is not null) return materialized;
        // Read and verify every page before detaching any nodes. A failed read
        // must not invalidate existing card/trace references or partial reads.
        if (pages.Any(page => page is null)) RoomLibrary.ReadMissingBlocks(path, revision, pages);
        var blocks = new JsonNode?[count];
        for (var i = 0; i < pages.Length; i++)
        {
            if (pages[i] is not { } page || page.Count != PageLength(i))
                throw new InvalidDataException("Incomplete room transcript page.");
            ((ICollection<JsonNode?>)page).CopyTo(blocks, i * RoomLibrary.PageSize);
        }
        foreach (var page in pages) page!.Clear();
        Array.Clear(pages);
        return materialized = new JsonArray(blocks);
    }

    internal static JsonObject Summarize(JsonArray blocks)
    {
        var panes = new char[blocks.Count];
        var rows = new JsonArray();
        var summary = new JsonObject { ["ruler"] = rows };
        var subagents = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        for (var i = 0; i < blocks.Count; i++)
        {
            panes[i] = '-';
            if (blocks[i] is not JsonObject block) continue;
            var pane = TranscriptProjection.TranscriptPane(block);
            if (pane == "preset") continue;
            panes[i] = pane[0];
            var agent = TranscriptProjection.Subagent(block);
            if (agent is not null || block.GetString("plugin_agent").Length != 0)
                summary[pane + "_first"] ??= i;
            if (agent is not null)
            {
                if (!subagents.TryGetValue(pane, out var ids)) subagents[pane] = ids = new(StringComparer.Ordinal);
                ids.Add(agent);
            }
            if (TranscriptProjection.RulerRow(block) is not { } row) continue;
            row["_offset"] = i;
            rows.AddNode(row);
        }
        summary["panes"] = new string(panes);
        foreach (var (pane, ids) in subagents)
            summary[pane] = new JsonArray(ids.Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
        return summary;
    }

    internal int Previous(string pane, int endExclusive)
    {
        if (!IsPaged) return endExclusive - 1;
        while (endExclusive > 0)
        {
            var page = (endExclusive - 1) / RoomLibrary.PageSize;
            var start = page * RoomLibrary.PageSize;
            var index = summaries[page].GetString("panes").LastIndexOf(pane[0], endExclusive - start - 1);
            if (index >= 0) return start + index;
            endExclusive = start;
        }
        return -1;
    }

    internal bool HasSubagents(string pane, int endExclusive)
    {
        var key = pane + "_first";
        for (var i = 0; i * RoomLibrary.PageSize < endExclusive; i++)
            if (summaries[i].GetInt32(key, RoomLibrary.PageSize) < Math.Min(RoomLibrary.PageSize, endExclusive - i * RoomLibrary.PageSize))
                return true;
        return false;
    }

    internal JsonArray Subagents(string pane)
    {
        var ids = summaries.SelectMany(page => page.GetArray(pane)).Select(node => JsonValues.GetText(node));
        return new JsonArray(ids.Distinct(StringComparer.Ordinal).Select(id => (JsonNode?)JsonValue.Create(id)).ToArray());
    }

    internal JsonArray Ruler(string pane, int endExclusive, string generation)
    {
        var rows = new JsonArray();
        var pageCount = (endExclusive + RoomLibrary.PageSize - 1) / RoomLibrary.PageSize;
        var ruler = RoomLibrary.ReadRuler(path, revision, pageCount);
        for (var i = 0; i < pageCount; i++)
        {
            var panes = summaries[i].GetString("panes");
            foreach (var entry in ruler[i])
            {
                var offset = entry.GetInt32("_offset", -1);
                if ((uint)offset >= (uint)panes.Length) throw new InvalidDataException("Invalid transcript ruler position.");
                var index = i * RoomLibrary.PageSize + offset;
                if (index >= endExclusive || panes[offset] != pane[0]) continue;
                var row = entry!.DeepClone().AsObject();
                row.Remove("_offset");
                row["id"] ??= generation + "-" + index.ToString(CultureInfo.InvariantCulture);
                rows.AddNode(row);
            }
        }
        return rows;
    }

    public IEnumerator<JsonNode?> GetEnumerator()
    {
        for (var i = 0; i < Count; i++) yield return this[i];
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    public int IndexOf(JsonNode? item)
    {
        for (var i = 0; i < Count; i++) if (ReferenceEquals(item, this[i])) return i;
        return -1;
    }
    public bool Contains(JsonNode? item) => IndexOf(item) >= 0;
    public void CopyTo(JsonNode?[] array, int arrayIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(arrayIndex);
        if (array.Length - arrayIndex < Count) throw new ArgumentException("Insufficient transcript buffer.", nameof(array));
        for (var i = 0; i < Count; i++) array[arrayIndex + i] = this[i];
    }
    public void Add(JsonNode? item) => throw new NotSupportedException();
    public void Insert(int index, JsonNode? item) => throw new NotSupportedException();
    public bool Remove(JsonNode? item) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
}
