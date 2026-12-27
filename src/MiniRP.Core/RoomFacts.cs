using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Compatibility facade for the former world-facts Library. New rooms store the
// merged knowledge Library at knowledge.library; old facts.library files stay
// untouched and are frozen into the room snapshot on first access.
internal sealed class RoomFacts(Workspace world)
{
    internal const string Key = "world-facts";
    internal const string Library = KnowledgeLibrary.LegacyFactsUrl;
    internal const string FileName = KnowledgeLibrary.LegacyFactsFileName;
    internal const string LegacyFileName = KnowledgeLibrary.LegacyFileName;
    internal const string Store = KnowledgeLibrary.Store;
    private const string EntryPrefix = Library + ".";
    private const string DefaultCategory = KnowledgeLibrary.DefaultCategory;

    internal static string Location(string roomRoot) => KnowledgeLibrary.LegacyFactsLocation(roomRoot);
    internal static string LegacyLocation(string roomRoot) => KnowledgeLibrary.LegacyFactsLocation(roomRoot);
    internal string LibraryPath => KnowledgeLibrary.Location(world.ChatRoot);

    internal static bool CanAccess(Workspace room, string role, bool write = false) =>
        KnowledgeLibrary.CanAccess(role, write, preset: false);

    internal static bool IsUrl(string url) => KnowledgeLibrary.IsLegacyFactsUrl(url);

    internal void EnsureMigrated(CancellationToken ct = default) => new KnowledgeLibrary(world).EnsureMigrated(ct);

    internal void Capture(string versionPath)
    {
        if (File.Exists(LibraryPath)) new KnowledgeLibrary(world).Capture(versionPath);
        else CaptureLegacy(world.ChatRoot, versionPath);
    }

    internal static void CaptureLegacy(string roomRoot, string versionPath)
    {
        var path = LegacyLocation(roomRoot);
        if (!File.Exists(path)) return;
        var snapshot = versionPath + ".tmp";
        try
        {
            using (var database = MemoryDb.ReadOnly(path)) database.Snapshot(snapshot);
            using var input = File.OpenRead(snapshot);
            VersionBlocks.Save(versionPath, input);
        }
        finally { File.Delete(snapshot); }
    }

    internal void ObserveLibrary(LibraryDb db) => new KnowledgeLibrary(world).ObserveLibrary(db);

    internal IEnumerable<PresetKnowledge.Entry> Entries(CancellationToken ct = default) =>
        new KnowledgeLibrary(world).Entries(ct);

    internal static IEnumerable<(string Id, JsonObject Record)> Records(string path, CancellationToken ct) =>
        IsLegacyFactsLibrary(path) ? ReadLegacyFactsRecords(path, ct) : KnowledgeLibrary.ReadRecordsFile(path, ct);

    internal static bool Matches(string first, string second, CancellationToken ct)
    {
        var left = Records(first, ct).ToList();
        var right = Records(second, ct).ToList();
        return left.Count == right.Count && left.Zip(right).All(pair =>
            pair.First.Id == pair.Second.Id && JsonNode.DeepEquals(pair.First.Record, pair.Second.Record));
    }

    internal static bool LegacyMatches(string first, string second, CancellationToken ct)
    {
        if (!File.Exists(first) || !File.Exists(second)) return false;
        var left = ReadLegacyFactsRecords(first, ct);
        var right = ReadLegacyFactsRecords(second, ct);
        return left.Count == right.Count && left.Zip(right).All(pair =>
            pair.First.Id == pair.Second.Id && JsonNode.DeepEquals(pair.First.Record, pair.Second.Record));
    }

    private static bool IsLegacyFactsLibrary(string path)
    {
        LibraryDb db;
        try { db = new LibraryDb(path, false); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid facts Library.", error); }
        catch (InvalidDataException error) { throw new InvalidDataException("Invalid facts Library.", error); }
        using (db)
        {
            var schema = db.Schema().GetObject("stores");
            if (schema.ContainsKey("facts") && !schema.ContainsKey(KnowledgeLibrary.Store)) return true;
            if (schema.ContainsKey(KnowledgeLibrary.Store) && !schema.ContainsKey("facts")) return false;
            throw new InvalidDataException("Invalid knowledge Library schema.");
        }
    }

    internal static List<(string Id, JsonObject Record)> ReadLegacyFactsRecords(string path, CancellationToken ct,
        bool requireObservation = true)
    {
        LibraryDb db;
        try { db = new LibraryDb(path, false); }
        catch (InvalidOperationException error) { throw new InvalidDataException("Invalid facts Library.", error); }
        catch (InvalidDataException error) { throw new InvalidDataException("Invalid facts Library.", error); }
        using (db)
        {
            try
            {
                if (db.Version != 1) throw new InvalidDataException("Unsupported facts Library version.");
                var schema = db.Schema().GetObject("stores");
                if (!schema.ContainsKey("facts") || schema.Count != 1)
                    throw new InvalidDataException("Invalid facts Library schema.");
                if (requireObservation && db.ReadObservation() is null)
                    throw new InvalidDataException("Missing facts Library observation journal.");
                db.Begin(["facts"], "readonly");
                var result = new List<(string Id, JsonObject Record)>();
                var options = new JsonObject { ["limit"] = 128, ["lowerOpen"] = true };
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    var rows = db.Scan("facts", options, ct: ct);
                    foreach (var row in rows)
                    {
                        ct.ThrowIfCancellationRequested();
                        string id;
                        try { id = WorkspaceIds.Require(row.GetString("primaryKey")); }
                        catch (ArgumentException error) { throw new InvalidDataException("Invalid facts Library key.", error); }
                        var record = row["value"] as JsonObject ??
                            throw new InvalidDataException("Invalid facts Library record.");
                        if (record["title"] is not JsonValue title || !title.TryGetValue<string>(out var titleText) ||
                            record["body"] is not JsonValue body || !body.TryGetValue<string>(out var bodyText))
                            throw new InvalidDataException("Invalid facts Library record.");
                        if (record["category"] is not null &&
                            (record["category"] is not JsonValue category || !category.TryGetValue<string>(out _)))
                            throw new InvalidDataException("Invalid facts Library record.");
                        result.Add((id, new JsonObject
                        {
                            ["title"] = titleText,
                            ["category"] = record.GetString("category", DefaultCategory),
                            ["body"] = bodyText
                        }));
                        options["lower"] = row["primaryKey"]?.DeepClone();
                    }
                    if (rows.Count < 128) break;
                }
                db.Commit();
                return result;
            }
            catch (ArgumentException error)
            {
                db.Abort();
                throw new InvalidDataException("Invalid facts Library.", error);
            }
            catch
            {
                db.Abort();
                throw;
            }
        }
    }

    internal static List<(string Id, JsonObject Record)> LegacyCanonRecords(JsonArray facts,
        IReadOnlySet<string> reserved, CancellationToken ct)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var existing = reserved.ToHashSet(StringComparer.Ordinal);
        foreach (var node in facts)
        {
            ct.ThrowIfCancellationRequested();
            if (node is not JsonObject entry) continue;
            if (entry.TryGetPropertyValue("id", out var idNode))
            {
                if (idNode is null) continue;
                if (idNode is not JsonValue idValue || !idValue.TryGetValue<string>(out var id))
                    throw new InvalidDataException("Invalid legacy world fact identifier.");
                if (WorkspaceIds.IsValid(id)) existing.Add(id);
            }
        }
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<(string Id, JsonObject Record)>(facts.Count);
        foreach (var node in facts)
        {
            ct.ThrowIfCancellationRequested();
            var body = Body(node);
            var occurrence = occurrences.GetValueOrDefault(body);
            occurrences[body] = occurrence + 1;
            var rawId = "";
            var title = "";
            var category = DefaultCategory;
            if (node is JsonObject entry)
            {
                if (entry.TryGetPropertyValue("id", out var idNode) && idNode is not null)
                {
                    if (idNode is not JsonValue idValue || !idValue.TryGetValue<string>(out rawId))
                        throw new InvalidDataException("Invalid legacy world fact identifier.");
                }
                if (entry.TryGetPropertyValue("title", out var titleNode) && titleNode is not null)
                {
                    if (titleNode is not JsonValue titleValue || !titleValue.TryGetValue<string>(out title))
                        throw new InvalidDataException("Invalid legacy world fact title.");
                }
                if (entry.TryGetPropertyValue("category", out var categoryNode) && categoryNode is not null)
                {
                    if (categoryNode is not JsonValue categoryValue || !categoryValue.TryGetValue<string>(out category))
                        throw new InvalidDataException("Invalid legacy world fact category.");
                }
            }
            var id = rawId;
            if (!WorkspaceIds.IsValid(id) || !assigned.Add(id))
            {
                id = LegacyId(body, occurrence);
                while (existing.Contains(id) || !assigned.Add(id)) id = LegacyId(body, ++occurrence);
            }
            if (title.Length == 0)
            {
                title = body.Split('\n', 2)[0].Trim();
                if (title.Length > 120) title = title[..(char.IsHighSurrogate(title[119]) ? 119 : 120)] + "…";
                if (title.Length == 0) title = DefaultCategory;
            }
            result.Add((id, new JsonObject
            {
                ["title"] = title,
                ["category"] = category,
                ["body"] = body
            }));
        }
        return result;
    }

    internal static IEnumerable<(string Id, JsonObject Record)> LegacyEntries(JsonArray facts) =>
        LegacyCanonRecords(facts, new HashSet<string>(StringComparer.Ordinal), default);

    private static string Body(JsonNode? fact)
    {
        if (fact is JsonObject entry)
        {
            if (!entry.TryGetPropertyValue("body", out var body) || body is null) return "";
            if (body is not JsonValue value || !value.TryGetValue<string>(out var text))
                throw new InvalidDataException("Invalid legacy world fact body.");
            return text;
        }
        if (fact is JsonValue scalar && scalar.TryGetValue<string>(out var textValue)) return textValue;
        throw new InvalidDataException("Invalid legacy world fact.");
    }

    private static string LegacyId(string fact, int occurrence)
    {
        var bytes = Encoding.UTF8.GetBytes(fact + "\0" + occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var hash = ContentHash.Compute(bytes);
        return new Guid(hash.AsSpan(0, 16)).ToString("D");
    }

    internal static JsonObject Normalize(JsonObject record)
    {
        PresetKnowledge.Validate(record);
        return new() { ["title"] = record.GetString("title").Trim(),
            ["category"] = record.GetString("category", DefaultCategory).Trim(), ["body"] = record.GetString("body").Trim() };
    }

    internal bool Contains(string url) => new KnowledgeLibrary(world).ContainsReference(url);

    internal PluginRuntime.AssetContent Open(string url) => new KnowledgeLibrary(world).Open(url);
}
