using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentContainer
{
    internal const string LayerMigrationArea = "layerfs-migration";
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> MigrationGates = new(StringComparer.Ordinal);

    internal static string DiskIdentity(JsonObject state)
    {
        var (size, block, chunks) = Layout(state);
        var index = new JsonObject();
        foreach (var (position, hash) in chunks.OrderBy(pair => pair.Key))
            index[position.ToString(CultureInfo.InvariantCulture)] = hash;
        return Hash(Encoding.UTF8.GetBytes(JsonValues.Serialize(new JsonObject
        { ["bytes"] = size, ["block"] = block, ["chunks"] = index })));
    }

    internal static string MigrationPath(string root, string preset, string lineage) =>
        Path.Combine(root, LayerMigrationArea, WorkspaceIds.Require(preset), WorkspaceIds.Require(lineage) + ".json");

    // The source VersionBlocks and all raw checkpoint blobs remain untouched.
    // A shared snapshot occurrence resolves to its immutable LayerFS revision
    // even after a different Room has advanced its own Branch.
    internal static async Task<LayerReference> OpenLayerWorkspace(HostPort port, string root, Rooms.Selection selection,
        JsonObject? checkpoint, CancellationToken ct)
    {
        var store = new LayerStore(port, selection.Preset);
        await store.Ensure(ct);
        if (checkpoint is not null && IsLayerCheckpoint(checkpoint))
        {
            var saved = LayerState(checkpoint);
            _ = OriginalLayerDisk(checkpoint);
            await store.Verify(saved, ct);
            return checkpoint.GetString("workspace") == selection.Room ? saved : await store.Fork(saved, WorkspaceIds.New(), ct);
        }

        var (lineage, history) = await WorkspaceTransfer.LayerHistory(root, selection, ct);
        if (checkpoint is not null && !history.Any(item => item.Occurrence == "current/" + selection.Room))
            history.Add(new("current/" + selection.Room, checkpoint));
        else if (checkpoint is not null && !history.Any(item => item.Occurrence == "current/" + selection.Room &&
                     JsonNode.DeepEquals(item.State, checkpoint)))
            throw new IOException("The workspace checkpoint changed during migration.");
        var mapPath = MigrationPath(root, selection.Preset, lineage);
        var gate = MigrationGates.GetOrAdd(mapPath, _ => new(1));
        await gate.WaitAsync(ct);
        try
        {
            WorkspaceTransfer.EnsureUnlinked(mapPath, root);
            var map = File.Exists(mapPath) ? JsonValues.ParseObject(await File.ReadAllTextAsync(mapPath, ct)) : new JsonObject();
            if (map.Count > 0 && (map.GetInt32("version") != 1 || map["base"] is not JsonObject || map["revisions"] is not JsonObject))
                throw new InvalidDataException("Invalid workspace migration record.");
            var imported = new Dictionary<string, LayerReference>(StringComparer.Ordinal);
            LayerReference? importedBase = null;
            var importedPath = Path.Combine(root, LayerMigrationArea, selection.Preset, "imported", lineage);
            WorkspaceTransfer.EnsureUnlinked(importedPath, root);
            if (Directory.Exists(importedPath))
            {
                var occurrences = history.Where(item => !IsLayerCheckpoint(item.State))
                    .Select(item => item.Occurrence + "/" + DiskIdentity(item.State)).ToHashSet(StringComparer.Ordinal);
                foreach (var rollback in history.Where(item => !IsLayerCheckpoint(item.State))
                             .Select(item => LegacyRollback(item.State)).OfType<JsonObject>())
                    occurrences.Add("rollback/" + DiskIdentity(rollback));
                foreach (var file in Directory.EnumerateFiles(importedPath, "*.json"))
                {
                    ct.ThrowIfCancellationRequested();
                    WorkspaceTransfer.EnsureUnlinked(file, root);
                    var bytes = await File.ReadAllBytesAsync(file, ct);
                    if (Path.GetFileNameWithoutExtension(file) != Hash(bytes))
                        throw new InvalidDataException("Invalid imported workspace migration record.");
                    var candidate = JsonValues.ParseObject(Encoding.UTF8.GetString(bytes));
                    if (candidate.GetInt32("version") != 1) throw new InvalidDataException("Invalid imported migration version.");
                    foreach (var (key, node) in candidate.GetObject("revisions"))
                    {
                        if (!occurrences.Contains(key)) continue;
                        var importedBasis = LayerReference.Read(candidate.GetObject("base"));
                        if (importedBase is not null && importedBase != importedBasis)
                            throw new InvalidDataException("Imported workspace history has conflicting roots.");
                        importedBase = importedBasis;
                        var value = LayerReference.Read(node?.AsObject() ?? throw new InvalidDataException("Missing imported workspace revision."));
                        if (value.Project != importedBasis.Project || (imported.TryGetValue(key, out var previousValue) && previousValue != value))
                            throw new InvalidDataException("Imported workspace history has conflicting revisions.");
                        imported[key] = value;
                    }
                }
            }
            var initial = map["base"] is JsonObject basis ? LayerReference.Read(basis) :
                importedBase ?? await store.Create(WorkspaceIds.New(), WorkspaceIds.New(), null, ct);
            if (importedBase is not null && importedBase.Project != initial.Project)
                throw new InvalidDataException("Imported migration belongs to another workspace project.");
            await store.Verify(initial, ct);
            var known = map.GetObject("revisions");
            var originals = map.GetObject("legacy");
            foreach (var (fingerprint, saved) in originals)
                if (saved is not JsonObject disk || DiskIdentity(disk) != fingerprint)
                    throw new InvalidDataException("Invalid legacy backup reference.");
            LayerReference? previous = null;
            string? previousDisk = null;
            var writing = false;

            async Task<LayerReference> Import(LayerReference parent, JsonObject disk)
            {
                var run = JsonValues.NewId();
                var directory = Path.Combine(root, "container-runs", run);
                WorkspaceTransfer.EnsureUnlinked(directory, root);
                Directory.CreateDirectory(directory);
                ActiveRuns.TryAdd(directory, 0);
                try
                {
                    var source = Path.Combine(directory, "legacy.raw");
                    await Restore(root, selection.Preset, source, disk, ct);
                    var importedReference = await store.ImportLegacy(parent, run, ct);
                    await VerifyRestoredDisk(source, disk, ct);
                    return importedReference;
                }
                finally
                {
                    ActiveRuns.TryRemove(directory, out _);
                    try { Directory.Delete(directory, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }

            async Task<LayerReference> ProveImported(LayerReference candidate, JsonObject disk)
            {
                await store.Verify(candidate, ct);
                var proof = await Import(await store.Fork(initial, WorkspaceIds.New(), ct), disk);
                if (proof.Tree != candidate.Tree)
                    throw new InvalidDataException("The archived migration tree did not match the original legacy disk.");
                return candidate;
            }

            // Version 4 states can each reference the same pre-ARM64 disk.
            // Preserve that rollback on a separate Branch, not as a repeated
            // artificial change in the current workspace's chronological line.
            var disks = history.Where(revision => !IsLayerCheckpoint(revision.State)).ToArray();
            foreach (var rollback in disks.Select(revision => LegacyRollback(revision.State)).OfType<JsonObject>())
            {
                var fingerprint = DiskIdentity(rollback);
                originals[fingerprint] = rollback.DeepClone();
                var key = "rollback/" + fingerprint;
                if (known[key] is JsonObject saved)
                {
                    var reference = LayerReference.Read(saved);
                    if (reference.Project != initial.Project) throw new InvalidDataException("Invalid rollback migration scope.");
                    await store.Verify(reference, ct);
                }
                else if (imported.TryGetValue(key, out var archived)) known[key] = (await ProveImported(archived, rollback)).Write();
                else known[key] = (await Import(await store.Fork(initial, WorkspaceIds.New(), ct), rollback)).Write();
            }

            foreach (var revision in disks)
            {
                ct.ThrowIfCancellationRequested();
                var fingerprint = DiskIdentity(revision.State);
                originals[fingerprint] = revision.State.DeepClone();
                var key = revision.Occurrence + "/" + fingerprint;
                if (known[key] is JsonObject existing)
                {
                    var reference = LayerReference.Read(existing);
                    if (reference.Project != initial.Project) throw new InvalidDataException("Invalid workspace migration scope.");
                    await store.Verify(reference, ct);
                    previous = reference;
                    previousDisk = fingerprint;
                    writing = false;
                    continue;
                }
                if (imported.TryGetValue(key, out var archived))
                {
                    previous = await ProveImported(archived, revision.State);
                    previousDisk = fingerprint;
                    known[key] = previous.Write();
                    writing = false;
                    continue;
                }
                // An unchanged filesystem can be referenced by multiple
                // historical conversation checkpoints without inventing a
                // new LayerFS change for an identical tree.
                if (previous is not null && previousDisk == fingerprint)
                {
                    known[key] = previous.Write();
                    continue;
                }
                if (!writing)
                {
                    previous = await store.Fork(previous ?? initial, WorkspaceIds.New(), ct);
                    writing = true;
                }
                previous = await Import(previous!, revision.State);
                previousDisk = fingerprint;
                known[key] = previous.Write();
            }

            // Publish the mapping only after every accessible old snapshot in
            // this workspace has been restored and committed successfully.
            ct.ThrowIfCancellationRequested();
            map["version"] = 1;
            map["base"] = initial.Write();
            if (!ReferenceEquals(map["revisions"], known)) map["revisions"] = known;
            if (!ReferenceEquals(map["legacy"], originals)) map["legacy"] = originals;
            Directory.CreateDirectory(Path.GetDirectoryName(mapPath)!);
            AtomicFile.Write(mapPath, JsonValues.Serialize(map));
            var target = checkpoint is null ? initial : previous ?? throw new InvalidDataException("Missing migrated workspace checkpoint.");
            return await store.Fork(target, WorkspaceIds.New(), ct);
        }
        finally { gate.Release(); }
    }
}
