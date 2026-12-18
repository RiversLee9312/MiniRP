using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class RoomFacts(JsonObject state)
{
    internal const string Key = "world-facts";
    internal const string Library = PresetKnowledge.Prefix + Key;
    private const string EntryPrefix = Library + ".";
    private const string DefaultCategory = "World facts";

    private JsonArray Facts => state.GetArray("canon");

    internal static bool IsUrl(string url) => url == Library || url.StartsWith(EntryPrefix, StringComparison.Ordinal);

    internal IEnumerable<PresetKnowledge.Entry> Entries()
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var node in Facts)
        {
            var body = Body(node);
            var occurrence = occurrences.GetValueOrDefault(body);
            occurrences[body] = occurrence + 1;
            var id = node.GetString("id");
            if (!WorkspaceIds.IsValid(id)) id = LegacyId(body, occurrence);
            var title = node.GetString("title");
            if (title.Length == 0)
            {
                title = body.Split('\n', 2)[0].Trim();
                if (title.Length > 120) title = title[..(char.IsHighSurrogate(title[119]) ? 119 : 120)] + "…";
                if (title.Length == 0) title = DefaultCategory;
            }
            yield return new(EntryPrefix + id, title, node.GetString("category", DefaultCategory), body);
        }
    }

    internal bool Contains(string url) => url == Library || Entries().Any(entry => entry.Url == url);

    internal PluginRuntime.AssetContent Open(string url)
    {
        if (url == Library)
        {
            var contents = string.Join('\n', Entries().Select(entry => $"- {entry.Title}: {entry.Url}"));
            return PresetKnowledge.TextAsset("# World facts\n\n" + contents, "world-facts.md");
        }
        var fact = Entry(url);
        return PresetKnowledge.TextAsset(fact.Body, fact.Title + ".md");
    }

    private PresetKnowledge.Entry Entry(string url) => Entries().FirstOrDefault(entry => entry.Url == url)
        ?? throw new FileNotFoundException("This world fact is unavailable in the current room.");

    private static string Body(JsonNode? fact) => fact is JsonObject ? fact.GetString("body") : JsonValues.GetText(fact);

    private static string LegacyId(string fact, int occurrence)
    {
        var bytes = Encoding.UTF8.GetBytes(fact + "\0" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var hash = ContentHash.Compute(bytes);
        return new Guid(hash.AsSpan(0, 16)).ToString("D");
    }
}
