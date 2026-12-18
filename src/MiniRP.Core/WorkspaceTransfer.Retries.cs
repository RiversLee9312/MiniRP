using System.Text.Json;
using System.Text.Json.Nodes;
using RetryPoint = MiniRP.Core.WorkspaceCatalog.RetryPoint;
using RetryLineage = MiniRP.Core.WorkspaceCatalog.RetryLineage;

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
        var root = document.RootElement;
        var lineage = new List<RetryLineage>();
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.EnumerateObject().Count() != 2 || !root.TryGetProperty("groups", out var groupArray) ||
                !root.TryGetProperty("lineage", out var edges) || edges.ValueKind != JsonValueKind.Array) throw InvalidRetry();
            var children = new HashSet<string>(StringComparer.Ordinal);
            foreach (var edge in edges.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                if (edge.ValueKind != JsonValueKind.Array || edge.GetArrayLength() != 2) throw InvalidRetry();
                var parent = Field(edge[0]); var child = Field(edge[1]);
                if (!WorkspaceIds.IsValid(parent) || !WorkspaceIds.IsValid(child) || parent == child || !children.Add(child)) throw InvalidRetry();
                lineage.Add(new(parent, child));
            }
            root = groupArray;
        }
        if (root.ValueKind != JsonValueKind.Array) throw InvalidRetry();
        var groups = new List<RetryPoint[]>();
        var seen = new HashSet<RetryPoint>();
        foreach (var group in root.EnumerateArray())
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
        return new(groups, lineage);

        static string Field(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : throw InvalidRetry();

        static JsonDocument Parse(Stream stream)
        {
            try { return JsonDocument.Parse(stream, new() { MaxDepth = 5 }); }
            catch (JsonException error) { throw new InvalidDataException("Invalid retry branch metadata.", error); }
        }
    }

    private static InvalidDataException InvalidRetry() => new("Invalid retry branch reference in this save.");

    private sealed class RetryArchive(List<RetryPoint[]> groups, List<RetryLineage> lineage)
    {
        public List<RetryPoint[]> Groups => groups;
        public List<RetryLineage> Lineage => lineage;
        private readonly Dictionary<string, string> expectedParents = lineage.ToDictionary(edge => edge.Child, edge => edge.Parent);
        private readonly HashSet<string> observed = new(StringComparer.Ordinal);
        private readonly HashSet<string> verifiedChildren = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<RetryPoint>> pending = groups.SelectMany(group => group)
            .GroupBy(point => point.Owner).ToDictionary(group => group.Key, group => group.ToHashSet());

        // Reuse the room parse already required for asset discovery. No disk
        // lookup of an archive-provided ID and no transcript scan per sibling.
        public void Observe(string owner, JsonObject room)
        {
            observed.Add(owner);
            if (expectedParents.TryGetValue(owner, out var parent) && room.GetString("parent_chat") == parent)
                verifiedChildren.Add(owner);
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
            if (pending.Count != 0 || lineage.Any(edge => !observed.Contains(edge.Parent) || !verifiedChildren.Contains(edge.Child)))
                throw InvalidRetry();
            var remaining = expectedParents.Keys.ToHashSet(StringComparer.Ordinal);
            while (remaining.Count > 0)
            {
                var path = new HashSet<string>(StringComparer.Ordinal);
                var child = remaining.First();
                while (remaining.Remove(child))
                {
                    path.Add(child);
                    child = expectedParents[child];
                }
                if (path.Contains(child)) throw InvalidRetry();
            }
        }

        public void Write(string directory, ExportEntries entries, CancellationToken ct)
        {
            var path = Path.Combine(directory, RetryFile);
            var edges = lineage.Where(edge => observed.Contains(edge.Parent) && verifiedChildren.Contains(edge.Child)).ToArray();
            var included = edges.Length > 0;
            using (var stream = File.Create(path))
            using (var writer = new Utf8JsonWriter(stream))
            {
                if (edges.Length > 0)
                {
                    writer.WriteStartObject();
                    writer.WritePropertyName("groups");
                }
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
                if (edges.Length > 0)
                {
                    writer.WritePropertyName("lineage");
                    writer.WriteStartArray();
                    foreach (var edge in edges)
                    {
                        ct.ThrowIfCancellationRequested();
                        writer.WriteStartArray();
                        writer.WriteStringValue(edge.Parent);
                        writer.WriteStringValue(edge.Child);
                        writer.WriteEndArray();
                        RequireRetrySize(writer.BytesCommitted + writer.BytesPending);
                    }
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
                writer.Flush();
                RequireRetrySize(stream.Length);
            }
            if (included) entries.Add(RetryFile, path);
        }
    }
}
