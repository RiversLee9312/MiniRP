using System.IO.Compression;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorkspaceTransfer
{
    internal sealed record WorkspaceRevision(string Occurrence, JsonObject State);

    internal static async Task<(string Lineage, List<WorkspaceRevision> Revisions)> LayerHistory(
        string root, AgentContainer.Rooms.Selection selection, CancellationToken ct)
    {
        var contents = new Contents(selection.Preset);
        var lineage = selection.Room;
        if (selection.Room == selection.Preset)
        {
            var directory = SessionFiles.PresetDirectory(root, selection.Preset);
            foreach (var name in new[] { "blocks.json", "draft.json" })
            {
                var path = Path.Combine(directory, name);
                if (File.Exists(path))
                {
                    EnsureUnlinked(path, root);
                    contents.Collect(ReadJson(path));
                }
            }
        }
        else
        {
            var parent = Path.Combine(root, "conversations", selection.Preset);
            JsonObject? RoomRecord(string id)
            {
                WorkspaceIds.Require(id);
                var library = Path.Combine(parent, id + ".library");
                var json = Path.Combine(parent, id + ".json");
                EnsureUnlinked(library, root);
                EnsureUnlinked(json, root);
                if (File.Exists(library)) return RoomLibrary.Read(library);
                return File.Exists(json) ? ReadObject(json) : null;
            }
            if (RoomRecord(selection.Room) is { } room)
            {
                contents.Room(selection.Room, room);
                var visited = new HashSet<string>(StringComparer.Ordinal) { selection.Room };
                while (room.GetString("parent_chat") is { Length: > 0 } parentRoom)
                {
                    if (!WorkspaceIds.IsValid(parentRoom) || !visited.Add(parentRoom))
                        throw new InvalidDataException("Invalid workspace branch lineage.");
                    if (RoomRecord(parentRoom) is not { } ancestor) break;
                    if (ancestor.GetString("id", parentRoom) != parentRoom ||
                        ancestor.GetString("preset", selection.Preset) != selection.Preset)
                        throw new InvalidDataException("Invalid workspace branch scope.");
                    lineage = parentRoom;
                    room = ancestor;
                }
            }
        }

        var revisions = new List<WorkspaceRevision>();
        var observed = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var sessionFile = selection.Room == selection.Preset ? "preset.sqlite" : "chat.sqlite";
        void ReadState(string file, string occurrence)
        {
            EnsureUnlinked(file, root);
            using var database = MemoryDb.ReadOnly(file);
            if (database.HasEntriesTable() && database.Get(AgentContainer.StateKey) is { } stored)
            {
                var value = JsonValues.ParseObject(stored);
                if (observed.TryGetValue(occurrence, out var previous))
                {
                    if (!JsonNode.DeepEquals(previous, value))
                        throw new InvalidDataException("Conflicting historical workspace representations.");
                }
                else { observed.Add(occurrence, value); revisions.Add(new(occurrence, value)); }
            }
        }

        using var stage = new Staging(root);
        foreach (var version in contents.VersionOrder)
        {
            var directory = Path.Combine(root, "versions", version);
            EnsureUnlinked(directory, root);
            if (!Directory.Exists(directory)) throw new InvalidDataException("A workspace history snapshot is missing.");
            foreach (var file in Directory.EnumerateFiles(directory, "*", SafeFiles).Order(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(file);
                var logical = name.EndsWith(VersionBlocks.Extension, StringComparison.Ordinal) ? name[..^VersionBlocks.Extension.Length] :
                    name.EndsWith(".gz", StringComparison.Ordinal) ? name[..^3] : name;
                if (logical != sessionFile || !VersionFile(["versions", version, logical])) continue;
                var occurrence = version + "/" + logical;
                if (name == logical) ReadState(file, occurrence);
                else
                {
                    EnsureUnlinked(file, root);
                    var copy = Path.Combine(stage.Path, JsonValues.NewId() + ".sqlite");
                    try
                    {
                        await using (var output = File.Create(copy))
                        {
                            if (name.EndsWith(VersionBlocks.Extension, StringComparison.Ordinal))
                                await VersionBlocks.RestoreAsync(root, VersionBlocks.Read(file), output, ct);
                            else
                            {
                                await using var input = File.OpenRead(file);
                                await using var gzip = new GZipStream(input, CompressionMode.Decompress);
                                await gzip.CopyToAsync(output, ct);
                            }
                        }
                        ReadState(copy, occurrence);
                    }
                    finally { File.Delete(copy); }
                }
            }
        }
        if (File.Exists(selection.Database)) ReadState(selection.Database, "current/" + selection.Room);
        return (lineage, revisions);
    }
}
