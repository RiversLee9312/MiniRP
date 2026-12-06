using System.Text;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Digests;

namespace MiniRP.Core;

internal sealed class RoomFacts(JsonObject state)
{
    internal const string Key = "world-facts";
    internal const string Library = PresetKnowledge.Prefix + Key;
    private const string EntryPrefix = Library + ".";
    private const string DefaultCategory = "World facts";

    private JsonArray Facts => state.GetArray("canon");

    internal static bool IsUrl(string url) => url == Library || url.StartsWith(EntryPrefix, StringComparison.Ordinal);

    internal static IEnumerable<JsonObject> CompatibilityTools()
    {
        yield return Tools.Define("add_fact", "Compatibility tool. Prefer write_library_entry with the World facts library URL.",
            new() { ["fact"] = Tools.String() }, "fact");
        yield return Tools.Define("replace_fact", "Compatibility tool. Prefer write_library_entry with the fact Asset URL.",
            new() { ["old"] = Tools.String(), ["new"] = Tools.String() }, "old", "new");
        yield return Tools.Define("remove_fact", "Compatibility tool. Prefer delete_library_entry with the fact Asset URL.",
            new() { ["fact"] = Tools.String() }, "fact");
    }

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

    internal JsonObject Read(string url) => PresetKnowledge.ReadResult(Entry(url), Library);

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

    internal JsonObject Write(JsonObject args)
    {
        var target = args.GetString("asset_url");
        var existing = target.Length > 0 ? Entry(target) : null;
        var facts = Facts;
        var index = Index(target);
        var id = index < 0 ? WorkspaceIds.New() : target[EntryPrefix.Length..];
        var fact = new JsonObject { ["id"] = id, ["title"] = args.GetString("title", existing?.Title ?? "").Trim(),
            ["category"] = args.GetString("category", existing?.Category ?? DefaultCategory).Trim(), ["body"] = args.GetString("body").Trim() };
        PresetKnowledge.Validate(fact);
        Stabilize(facts);
        if (fact.GetString("category").Length == 0) fact["category"] = DefaultCategory;
        if (index < 0) facts.AddNode(fact);
        else facts[index] = fact;
        if (state["canon"] is null) state["canon"] = facts;
        return new() { ["asset_url"] = EntryPrefix + id, ["library"] = Library,
            ["title"] = fact.GetString("title"), ["category"] = fact.GetString("category") };
    }

    internal JsonObject Delete(string url)
    {
        if (url.Length == 0) throw new ArgumentException("Choose a world fact Asset URL.");
        var index = Index(url);
        var facts = Facts;
        Stabilize(facts);
        facts.RemoveAt(index);
        return new() { ["deleted"] = true };
    }

    internal JsonObject LegacyEdit(string tool, JsonObject args)
    {
        string Required(string key) => string.IsNullOrWhiteSpace(args.GetString(key))
            ? throw new ArgumentException(key + " required") : args.GetString(key);
        var facts = Facts;
        var text = Required(tool == "replace_fact" ? "old" : "fact");
        var matches = Enumerable.Range(0, facts.Count).Where(index => Body(facts[index]) == text).ToArray();
        if (tool == "add_fact")
        {
            if (matches.Length > 0) throw new ArgumentException("duplicate fact");
            facts.AddNode(text);
        }
        else
        {
            if (matches.Length != 1) throw new ArgumentException("fact not unique or missing");
            if (tool == "remove_fact") facts.RemoveAt(matches[0]);
            else if (facts[matches[0]] is JsonObject entry) entry["body"] = Required("new");
            else facts[matches[0]] = Required("new");
        }
        if (state["canon"] is null) state["canon"] = facts;
        return new() { ["staged"] = true };
    }

    private int Index(string url)
    {
        if (url.Length == 0) return -1;
        var index = 0;
        foreach (var entry in Entries())
        {
            if (entry.Url == url) return index;
            index++;
        }
        throw new FileNotFoundException("This world fact is unavailable in the current room.");
    }

    private void Stabilize(JsonArray facts)
    {
        var entries = Entries().ToArray();
        for (var i = 0; i < entries.Length; i++)
        {
            if (WorkspaceIds.IsValid(facts[i].GetString("id"))) continue;
            var entry = entries[i];
            facts[i] = new JsonObject { ["id"] = entry.Url[EntryPrefix.Length..],
                ["title"] = entry.Title, ["category"] = entry.Category, ["body"] = entry.Body };
        }
    }

    private PresetKnowledge.Entry Entry(string url) => Entries().FirstOrDefault(entry => entry.Url == url)
        ?? throw new FileNotFoundException("This world fact is unavailable in the current room.");

    private static string Body(JsonNode? fact) => fact is JsonObject ? fact.GetString("body") : JsonValues.GetText(fact);

    private static string LegacyId(string fact, int occurrence)
    {
        var bytes = Encoding.UTF8.GetBytes(fact + "\0" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var digest = new Sha256Digest();
        digest.BlockUpdate(bytes, 0, bytes.Length);
        var hash = new byte[digest.GetDigestSize()];
        digest.DoFinal(hash, 0);
        return new Guid(hash.AsSpan(0, 16)).ToString("D");
    }
}
