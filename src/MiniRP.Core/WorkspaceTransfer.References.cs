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

    internal static void CopyPresetSessionResources(Workspace workspace, string target, JsonArray blocks, string database, CancellationToken ct)
    {
        var contents = new Contents(workspace.PresetId);
        contents.Collect(blocks);
        ReadSessionReferences(database, contents, ct);
        using var stage = new Staging(workspace.Root);
        foreach (var version in contents.Versions.ToArray())
        {
            var source = Path.Combine(ConversationVersions.VersionRoot(workspace, version), "preset.sqlite");
            if (!File.Exists(source) && !File.Exists(source + ".gz")) continue;
            var snapshot = Path.Combine(stage.Path, version + ".sqlite");
            ConversationVersions.Restore(source, snapshot);
            ReadSessionReferences(snapshot, contents, ct);
        }

        foreach (var hash in contents.ContainerChunks)
            CopyBlob(AgentContainer.Blob(workspace.Root, workspace.PresetId, hash), AgentContainer.Blob(workspace.Root, target, hash));
        foreach (var hash in contents.ResearchBlobs)
            CopyBlob(ResearchAssets.PathFor(workspace.Root, workspace.PresetId, hash), ResearchAssets.PathFor(workspace.Root, target, hash));

        void CopyBlob(string source, string destination)
        {
            ct.ThrowIfCancellationRequested();
            EnsureUnlinked(source, workspace.Root);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
        }
    }

    private static void ReadContainerReferences(string file, Contents contents)
    {
        using var db = MemoryDb.ReadOnly(file);
        if (db.HasEntriesTable()) ReadContainerReferences(db, contents);
    }

    private static void ReadContainerReferences(MemoryDb db, Contents contents)
    {
        if (db.Get(AgentContainer.StateKey) is not { } stored) return;
        foreach (var hash in AgentContainer.References(JsonValues.ParseObject(stored)))
            if (hash.Length > 0) contents.ContainerChunks.Add(hash);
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
        public HashSet<string> Attachments { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ContainerChunks { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ResearchBlobs { get; } = new(StringComparer.Ordinal);

        public void Research(JsonNode? world) => ResearchBlobs.UnionWith(ResearchAssets.Hashes(world));

        public void AddAttachment(string id)
        {
            if (Id(id)) Attachments.Add(id);
        }

        public void Room(string id, JsonObject document)
        {
            if (!WorkspaceIds.IsValid(id) || document.GetString("id", id) != id ||
                document["preset"] is JsonValue && document.GetString("preset") != Preset)
                throw new InvalidDataException("A Room identifier does not match the archive.");
            Rooms.Add(id);
            Research(document["world"]);
            var group = document.GetObject("ensemble");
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
            if (Id(version)) Versions.Add(version);
            foreach (var file in record.GetArray("attachments"))
                if (!MessageAttachments.IsQuote(file)) AddAttachment(file.GetString("id"));
            foreach (var (url, reference) in record.GetObject("asset_links"))
            {
                AddAttachment(reference.GetObject("attachment").GetString("id"));
                if (ResearchAssets.IsUrl(url) && reference?["research"] is JsonObject research)
                    ResearchBlobs.Add(research.GetString("hash"));
            }
            foreach (var (_, child) in record) Collect(child);
        }
    }
}
