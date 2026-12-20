using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorkspaceTransfer
{
    private static void AddLegacyDisk(Contents contents, JsonObject disk)
    {
        var key = AgentContainer.DiskIdentity(disk);
        if (!contents.LegacyDisks.TryGetValue(key, out var previous) ||
            string.CompareOrdinal(JsonValues.Serialize(disk), JsonValues.Serialize(previous)) < 0) contents.LegacyDisks[key] = disk;
        if (AgentContainer.LegacyRollback(disk) is { } rollback) AddLegacyDisk(contents, rollback);
    }

    private static bool MigrationOccurrence(Contents contents, string occurrence, bool save)
    {
        var parts = occurrence.Split('/');
        if (parts.Length < 2 || !contents.LegacyDisks.ContainsKey(parts[^1])) return false;
        if (parts is ["rollback", _]) return true;
        if (parts is ["current", var room, _]) return contents.Rooms.Contains(room) || (save && room == contents.Preset);
        return parts.Length == 3 && contents.Versions.Contains(parts[0]) && Part(parts[1]);
    }

    // Only mappings for raw checkpoints actually referenced by the exported
    // conversation/session files are admitted to the archive and Store roots.
    private static JsonObject? ScopedMigrationMap(JsonObject map, Contents contents, bool save)
    {
        if (map.GetInt32("version") != 1 || map["base"] is not JsonObject basis || map["revisions"] is not JsonObject revisions)
            throw new InvalidDataException("Invalid workspace migration metadata.");
        var filtered = new JsonObject();
        var originals = new JsonObject();
        var roots = new List<AgentContainer.LayerReference>();
        foreach (var (occurrence, value) in revisions)
        {
            if (!MigrationOccurrence(contents, occurrence, save)) continue;
            if (value is not JsonObject record) throw new InvalidDataException("Invalid migrated workspace reference.");
            var reference = AgentContainer.LayerReference.Read(record);
            roots.Add(reference);
            filtered[occurrence] = reference.Write();
            var fingerprint = occurrence.Split('/')[^1];
            originals[fingerprint] = contents.LegacyDisks[fingerprint].DeepClone();
        }
        if (filtered.Count == 0) return null;
        var initial = AgentContainer.LayerReference.Read(basis);
        if (roots.Any(root => root.Project != initial.Project)) throw new InvalidDataException("Invalid migration project scope.");
        contents.LayerRoots.Add(initial);
        contents.LayerRoots.UnionWith(roots);
        return new() { ["version"] = 1, ["base"] = initial.Write(), ["revisions"] = filtered, ["legacy"] = originals };
    }

    private static void ExportMigrationMaps(string root, string stage, Contents contents, bool save, ExportEntries output)
    {
        var directory = Path.Combine(root, AgentContainer.LayerMigrationArea, contents.Preset);
        EnsureUnlinked(directory, root);
        if (!Directory.Exists(directory)) return;
        var candidates = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        void Collect(string lineage, string file)
        {
            if (!WorkspaceIds.IsValid(lineage)) return;
            EnsureUnlinked(file, root);
            var map = ScopedMigrationMap(ReadObject(file), contents, save);
            if (map is null) return;
            if (!candidates.TryGetValue(lineage, out var previous))
            {
                candidates[lineage] = map;
                return;
            }
            if (!JsonNode.DeepEquals(previous["base"], map["base"]))
                throw new InvalidDataException("Conflicting workspace migration roots.");
            foreach (var (key, revision) in map.GetObject("revisions"))
            {
                var existing = previous.GetObject("revisions")[key];
                if (existing is not null && !JsonNode.DeepEquals(existing, revision))
                    throw new InvalidDataException("Conflicting workspace migration revisions.");
                previous.GetObject("revisions")[key] = revision?.DeepClone();
            }
            foreach (var (key, original) in map.GetObject("legacy"))
                previous.GetObject("legacy")[key] = original?.DeepClone();
        }
        foreach (var file in Directory.EnumerateFiles(directory, "*.json", SafeFiles))
            Collect(Path.GetFileNameWithoutExtension(file), file);
        var imported = Path.Combine(directory, "imported");
        EnsureUnlinked(imported, root);
        if (Directory.Exists(imported))
            foreach (var folder in Directory.EnumerateDirectories(imported, "*", SafeFiles))
            foreach (var file in Directory.EnumerateFiles(folder, "*.json", SafeFiles))
                Collect(Path.GetFileName(folder), file);
        foreach (var (lineage, map) in candidates)
        {
            var relative = AgentContainer.LayerMigrationArea + "/" + contents.Preset + "/" + lineage + ".json";
            var target = Path.Combine(stage, Path.Combine(relative.Split('/')));
            AtomicFile.Write(target, JsonValues.Serialize(map));
            output.Add(relative, target);
        }
    }
    private static void ValidateMigrationMaps(Dictionary<string, string> entries, Contents contents, bool save)
    {
        foreach (var (path, file) in entries.Where(pair => pair.Key.StartsWith(AgentContainer.LayerMigrationArea + "/", StringComparison.Ordinal)))
        {
            var supplied = ReadObject(file);
            var expected = ScopedMigrationMap(supplied, contents, save);
            if (expected is null || !JsonNode.DeepEquals(expected, supplied))
                throw new InvalidDataException("The archive contains unauthorized workspace migration metadata.");
        }
    }

    // Imported mappings remain immutable evidence until the original disk
    // can independently reproduce the referenced LayerFS tree. They cannot
    // overwrite a local migration record merely by naming the same lineage.
    private static string ImportedMigrationPath(string root, string entry, string file)
    {
        var parts = entry.Split('/');
        var hash = AgentContainer.Hash(File.ReadAllBytes(file));
        return Path.Combine(root, AgentContainer.LayerMigrationArea, WorkspaceIds.Require(parts[1]),
            "imported", WorkspaceIds.Require(Path.GetFileNameWithoutExtension(parts[2])), hash + ".json");
    }
}
