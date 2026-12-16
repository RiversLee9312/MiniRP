using System.Text.Json;
using System.Text.Json.Nodes;
using RetryPoint = MiniRP.Core.WorkspaceCatalog.RetryPoint;

namespace MiniRP.Core;

internal sealed partial class WorkspaceTransfer
{
    // A save carries exactly one preset. Standalone rooms and preset packages
    // have no siblings, so neither can supply navigation authority.
    private const string RetryFile = "retry-branches.json";
    private const int MaxRetryBytes = 16 * 1024 * 1024;

    internal static void RequireRetrySize(long bytes)
    {
        if (bytes > MaxRetryBytes) throw new InvalidDataException("Too many retry branches for this save.");
    }

    private static RetryArchive ReadRetries(string path, string preset, CancellationToken ct)
    {
        using var stream = File.OpenRead(path);
        using var document = Parse(stream);
        if (document.RootElement.ValueKind != JsonValueKind.Array) throw InvalidRetry();
        var groups = new List<RetryPoint[]>();
        var seen = new HashSet<RetryPoint>();
        foreach (var group in document.RootElement.EnumerateArray())
        {
            ct.ThrowIfCancellationRequested();
            if (group.ValueKind != JsonValueKind.Array || group.GetArrayLength() < 2) throw InvalidRetry();
            var owners = new HashSet<string>(StringComparer.Ordinal);
            var members = new List<RetryPoint>();
            foreach (var item in group.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Array || item.GetArrayLength() != 4) throw InvalidRetry();
                var point = new RetryPoint(preset, Field(item[0]), Field(item[1]), Field(item[2]), Field(item[3]));
                if (!WorkspaceIds.IsValid(point.Owner) || point.Agent is not ("chat" or "env") ||
                    point.Scene.Length > 0 && (point.Agent != "chat" || !WorkspaceIds.IsValid(point.Scene)) ||
                    !Id(point.Block) || !owners.Add(point.Owner) || !seen.Add(point) ||
                    members.Count > 0 && (members[0].Agent != point.Agent || members[0].Scene != point.Scene))
                    throw InvalidRetry();
                members.Add(point);
            }
            groups.Add(members.ToArray());
        }
        return new(groups);

        static string Field(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : throw InvalidRetry();

        static JsonDocument Parse(Stream stream)
        {
            try { return JsonDocument.Parse(stream, new() { MaxDepth = 4 }); }
            catch (JsonException error) { throw new InvalidDataException("Invalid retry branch metadata.", error); }
        }
    }

    private static InvalidDataException InvalidRetry() => new("Invalid retry branch reference in this save.");

    private sealed class RetryArchive(List<RetryPoint[]> groups)
    {
        public List<RetryPoint[]> Groups => groups;
        private readonly Dictionary<string, HashSet<RetryPoint>> pending = groups.SelectMany(group => group)
            .GroupBy(point => point.Owner).ToDictionary(group => group.Key, group => group.ToHashSet());

        // Reuse the room parse already required for asset discovery. No disk
        // lookup of an archive-provided ID and no transcript scan per sibling.
        public void Observe(string owner, JsonObject room)
        {
            if (!pending.TryGetValue(owner, out var points)) return;
            // A switch resolves the first block with this ID, regardless of its
            // role. A later matching user block cannot legitimize a duplicate.
            var candidates = points.Select(p => (p.Scene, p.Block)).ToHashSet();
            var matches = new Dictionary<(string, string), JsonNode?>();
            Check(room.GetArray("blocks"), "");
            var ensemble = room.GetObject("ensemble");
            foreach (var collection in new[] { "chats", "private_chats", "archived_chats" })
                foreach (var scene in ensemble.GetArray(collection))
                    Check(scene.GetArray("blocks"), scene.GetString("id"));
            points.RemoveWhere(point =>
            {
                if (!matches.TryGetValue((point.Scene, point.Block), out var block) || block == null ||
                    block.GetString("agent", "chat") != point.Agent || !Id(block.GetString("version"))) return false;
                var role = block.GetString("role");
                return block.GetString("kind", role) == "user" || point.Scene.Length > 0 && role == "system";
            });
            if (points.Count == 0) pending.Remove(owner);

            void Check(JsonArray blocks, string scene)
            {
                foreach (var block in blocks)
                {
                    var key = (scene, block.GetString("id"));
                    if (candidates.Contains(key) && !matches.TryAdd(key, block)) matches[key] = null;
                }
            }
        }

        public void Validate()
        {
            if (pending.Count != 0) throw InvalidRetry();
        }

        public void Write(string directory, ExportEntries entries, CancellationToken ct)
        {
            var path = Path.Combine(directory, RetryFile);
            var included = false;
            using (var stream = File.Create(path))
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartArray();
                foreach (var group in groups)
                {
                    ct.ThrowIfCancellationRequested();
                    var members = group.Where(p => !pending.TryGetValue(p.Owner, out var missing) || !missing.Contains(p)).ToArray();
                    if (members.Length < 2) continue;
                    included = true;
                    writer.WriteStartArray();
                    foreach (var member in members)
                    {
                        writer.WriteStartArray();
                        writer.WriteStringValue(member.Owner);
                        writer.WriteStringValue(member.Agent);
                        writer.WriteStringValue(member.Scene);
                        writer.WriteStringValue(member.Block);
                        writer.WriteEndArray();
                        RequireRetrySize(writer.BytesCommitted + writer.BytesPending);
                        ct.ThrowIfCancellationRequested();
                    }
                    writer.WriteEndArray();
                }
                writer.WriteEndArray();
                writer.Flush();
                RequireRetrySize(stream.Length);
            }
            if (included) entries.Add(RetryFile, path);
        }
    }
}
