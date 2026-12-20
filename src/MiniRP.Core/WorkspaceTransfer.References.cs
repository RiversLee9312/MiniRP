using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorkspaceTransfer
{
    private static void ReadSessionReferences(string file, Contents contents, CancellationToken ct)
    {
        using var db = MemoryDb.ReadOnly(file);
        if (!db.HasEntriesTable()) return;
        ReadContainerReferences(db, contents);
        ReadPresetResearchReferences(db, contents);
        foreach (var owned in AgentAssetStorage.Files(db))
        {
            ct.ThrowIfCancellationRequested();
            contents.AddAttachment(owned);
        }
        foreach (var row in db.Query("SELECT content FROM entries WHERE key='_context/history' OR key GLOB '_archive/history/*' OR key GLOB '_archive/public/history/*'"))
        {
            ct.ThrowIfCancellationRequested();
            try { contents.Collect(JsonNode.Parse(row["content"])); }
            catch (JsonException) { }
        }
    }

    internal static async Task PublishPresetFork(Workspace workspace, string versionRoot, JsonObject config,
        JsonArray blocks, JsonObject? draft, CancellationToken ct, HostPort? port = null)
    {
        ct.ThrowIfCancellationRequested();
        var target = WorkspaceIds.Require(config.GetString("id"));
        using var stage = new Staging(workspace.Root);
        var session = SessionFiles.PresetDirectory(stage.Path, target);
        var database = SessionFiles.PresetDatabase(session);
        ConversationVersions.Restore(Path.Combine(versionRoot, "preset.sqlite"), database);
        var contents = new Contents(workspace.PresetId);
        contents.Collect(blocks);
        ReadSessionReferences(database, contents, ct);
        stage.Include(database);
        foreach (var version in contents.Versions.ToArray())
        {
            var source = Path.Combine(ConversationVersions.VersionRoot(workspace, version), "preset.sqlite");
            if (!ConversationStorage.Exists(source)) continue;
            var snapshot = Path.Combine(stage.Path, version + ".sqlite");
            ConversationVersions.Restore(source, snapshot);
            ReadSessionReferences(snapshot, contents, ct);
        }

        foreach (var (hash, size) in contents.ContainerChunks)
        {
            ct.ThrowIfCancellationRequested();
            var source = AgentContainer.Blob(workspace.Root, workspace.PresetId, hash);
            EnsureUnlinked(source, workspace.Root);
            if (new FileInfo(source).Length > AgentContainer.MaxChunkFileBytes)
                throw new InvalidDataException("A container checkpoint is too large.");
            var snapshot = AgentContainer.Blob(stage.Path, target, hash);
            Directory.CreateDirectory(Path.GetDirectoryName(snapshot)!);
            File.Copy(source, snapshot);
            await AgentContainer.ValidateChunk(snapshot, hash, ct, size);
            stage.Include(snapshot);
        }
        if (contents.LayerRoots.Count != 0)
        {
            if (port is null) throw new IOException("LayerFS branch transfer is unavailable.");
            var source = new AgentContainer.LayerStore(port, workspace.PresetId);
            await source.Archive("backup", stage.Path, workspace.PresetId, contents.LayerRoots, ct);
            await source.Archive("verify-backup", stage.Path, workspace.PresetId, contents.LayerRoots, ct);
            await new AgentContainer.LayerStore(port, target).Archive("restore", stage.Path, workspace.PresetId, contents.LayerRoots, ct);
        }
        var research = new ResearchLibrary(workspace.Root, workspace.PresetId);
        var targetResearch = new ResearchLibrary(stage.Path, target);
        foreach (var hash in contents.ResearchBlobs)
        {
            var snapshot = Path.Combine(stage.Path, "research-" + hash);
            research.Copy(hash, snapshot, ct);
            targetResearch.Import(hash, snapshot, ct);
        }

        if (contents.ResearchBlobs.Count > 0) stage.Include(ResearchLibrary.Location(stage.Path, target));

        void Write(string name, JsonNode value)
        {
            var file = Path.Combine(session, name);
            AtomicFile.Write(file, JsonValues.Serialize(value));
            stage.Include(file);
        }
        Write("blocks.json", blocks);
        if (draft is not null) Write("draft.json", draft);

        // Only the Library makes a new preset discoverable. Publish it last, with
        // the same cancellation and rollback boundary as an archive import.
        ct.ThrowIfCancellationRequested();
        var library = PresetLibrary.Location(stage.Path, target);
        Directory.CreateDirectory(Path.GetDirectoryName(library)!);
        PresetLibrary.Create(library, config);
        stage.Include(library);
        stage.Publish(ct);
    }

    internal static long ExpandedSize(long previous, string path, long length)
    {
        if (path.EndsWith(".json", StringComparison.Ordinal) && length > MaxJsonBytes)
            throw new InvalidDataException("Oversized expanded snapshot.");
        return ArchiveSize(previous, length);
    }

    // Scan identical versions once, using a bounded block cache and at most
    // one temporary SQLite file. Never materialize the whole history on disk.
    private sealed class SnapshotReferences(string stage, Contents contents, CancellationToken ct)
    {
        private readonly HashSet<(string Kind, string Fingerprint)> scanned = [];
        private readonly Dictionary<string, byte[]> verified = new(StringComparer.Ordinal);

        internal async Task Scan(string path, string storage, VersionBlocks.Manifest layout)
        {
            var kind = path.EndsWith(".sqlite", StringComparison.Ordinal) ? "sqlite" :
                Path.GetFileName(path);
            if (!scanned.Add((kind, layout.Fingerprint))) return;
            if (kind != "sqlite" && kind != RoomFacts.FileName)
            {
                using var snapshot = new MemoryStream(checked((int)layout.Length));
                await VersionBlocks.RestoreAsync(storage, layout, snapshot, ct, verified);
                JsonNode? document;
                try { document = StrictJson.Parse(snapshot.GetBuffer().AsSpan(0, (int)snapshot.Length)); }
                catch (JsonException error) { throw new InvalidDataException("Invalid workspace record.", error); }
                contents.Collect(document);
                contents.Snapshot(kind, document);
                return;
            }
            var temp = Path.Combine(stage, JsonValues.NewId() + ".sqlite");
            try
            {
                await using (var output = File.Create(temp, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    await VersionBlocks.RestoreAsync(storage, layout, output, ct, verified);
                if (kind == RoomFacts.FileName)
                    foreach (var (_, record) in RoomFacts.Records(temp, ct)) contents.Collect(record);
                else ReadSessionReferences(temp, contents, ct);
            }
            finally { File.Delete(temp); }
        }
    }

    private static void ReadContainerReferences(MemoryDb db, Contents contents)
    {
        if (db.Get(AgentContainer.StateKey) is not { } stored) return;
        var state = JsonValues.ParseObject(stored);
        if (AgentContainer.IsLayerCheckpoint(state))
        {
            contents.LayerRoots.Add(AgentContainer.LayerState(state));
            if (AgentContainer.OriginalLayerDisk(state) is { } original) AddLegacyDisk(contents, original);
        }
        else AddLegacyDisk(contents, state);
        foreach (var (hash, size) in AgentContainer.ChunkReferences(state))
        {
            if (contents.ContainerChunks.TryGetValue(hash, out var previous) && previous != size)
                throw new InvalidDataException("Conflicting workspace block sizes.");
            contents.ContainerChunks[hash] = size;
        }
    }

    private static void ReadPresetResearchReferences(MemoryDb db, Contents contents)
    {
        if (db.Get(PresetResearch.StateKey) is { } stored)
            contents.Research(JsonValues.ParseObject(stored));
    }

    private sealed class Contents(string preset)
    {
        public string Preset { get; } = preset;
        public HashSet<string> Rooms { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, HashSet<string>> Children { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Versions { get; } = new(StringComparer.Ordinal);
        public List<string> VersionOrder { get; } = [];
        public HashSet<string> Attachments { get; } = new(StringComparer.Ordinal);
        public HashSet<AgentContainer.LayerReference> LayerRoots { get; } = [];
        public Dictionary<string, JsonObject> LegacyDisks { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> ContainerChunks { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ResearchBlobs { get; } = new(StringComparer.Ordinal);

        public void Research(JsonNode? world) => ResearchBlobs.UnionWith(ResearchAssets.Hashes(world));

        public Dictionary<string, string> ChatImages { get; } = new(StringComparer.Ordinal);

        private void Avatar(JsonNode? node)
        {
            if (node is null) return;
            if (node is not JsonObject entry || !ChatAvatars.Valid(entry))
                throw new InvalidDataException("Invalid chat avatar reference.");
            var id = entry.GetString("id");
            var mime = entry.GetString("mime");
            if (ChatImages.TryGetValue(id, out var previous) && previous != mime)
                throw new InvalidDataException("Conflicting chat avatar types.");
            ChatImages[id] = mime;
            AddAttachment(id);
        }

        private void SceneAvatars(JsonObject group)
        {
            foreach (var scene in group.GetArray("chats").Concat(group.GetArray("private_chats")).Concat(group.GetArray("archived_chats")).OfType<JsonObject>())
                Avatar(scene[ChatAvatars.Key]);
        }

        public void Snapshot(string name, JsonNode? document)
        {
            if (name == "world.json") Research(document);
            if (name == "ensemble.json") SceneAvatars(document as JsonObject ?? throw new InvalidDataException("Invalid ensemble snapshot."));
            if (name == "avatar.json") Avatar(document ?? throw new InvalidDataException("Missing chat avatar."));
        }

        public void AddAttachment(string id)
        {
            if (Id(id)) Attachments.Add(id);
        }

        public RetryArchive? Retries { get; set; }

        public void Room(string id, JsonObject document)
        {
            if (!WorkspaceIds.IsValid(id) || document.GetString("id", id) != id ||
                document["preset"] is JsonValue && document.GetString("preset") != Preset)
                throw new InvalidDataException("A Room identifier does not match the archive.");
            Rooms.Add(id);
            Retries?.Observe(id, document);
            Research(document["world"]);
            var group = document.GetObject("ensemble");
            Avatar(document[ChatAvatars.Key]);
            SceneAvatars(group);
            Children[id] = group.GetArray("chats").Concat(group.GetArray("private_chats")).Concat(group.GetArray("archived_chats"))
                .Select(chat => WorkspaceIds.Require(chat.GetString("id"))).ToHashSet(StringComparer.Ordinal);
            Collect(document);
        }

        public void Collect(JsonNode? node)
        {
            if (node is JsonArray array)
                foreach (var child in array) Collect(child);
            if (node is not JsonObject record) return;
            var version = record.GetString("version");
            if (Id(version) && Versions.Add(version)) VersionOrder.Add(version);
            foreach (var file in record.GetArray("attachments"))
                if (!MessageAttachments.IsQuote(file)) AddAttachment(file.GetString("id"));
            foreach (var (url, reference) in record.GetObject("asset_links"))
            {
                AddAttachment(reference.GetObject("attachment").GetString("id"));
                if (ResearchAssets.IsUrl(url) && reference?["research"] is JsonObject research)
                    ResearchBlobs.Add(ResearchAssets.ValidHash(research.GetString("hash")));
            }
            foreach (var (_, child) in record) Collect(child);
        }
    }
}
