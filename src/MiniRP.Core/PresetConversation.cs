using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PresetConversation(Workspace workspace)
{
    private readonly string root = SessionFiles.PresetDirectory(workspace.Root, workspace.PresetId);
    internal string PresetId { get; } = workspace.PresetId;

    public string Database => SessionFiles.PresetDatabase(root);
    private string Transcript => Path.Combine(root, "blocks.json");
    internal RunTraceJournal Journal { get; } = new(Path.Combine(SessionFiles.PresetDirectory(workspace.Root, workspace.PresetId), RunTraceJournal.FileName), workspace.Root);
    private string DraftPath => Path.Combine(root, "draft.json");
    public JsonArray Blocks { get; private set; } = new();
    public Dictionary<string, JsonObject> WorkerTrace { get; } = new(StringComparer.Ordinal);
    public JsonObject? LegacySession { get; private set; }
    public JsonObject? Draft { get; private set; }

    public void Load(Workspace workspace)
    {
        if (File.Exists(Transcript))
        {
            Blocks = JsonNode.Parse(AtomicFile.Read(Transcript)) as JsonArray ?? new();
            Journal.Restore(Blocks);
            if (File.Exists(DraftPath)) Draft = JsonValues.ParseObject(AtomicFile.Read(DraftPath));
            foreach (var block in Blocks.OfType<JsonObject>().Where(block => block.GetString("plugin_status") == "running"))
                block["plugin_status"] = "interrupted";
            return;
        }
        if (!File.Exists(Database) && FindLegacy(workspace) is { } seed)
        {
            Blocks = seed.Blocks;
            LegacySession = seed.Session;
            if (File.Exists(seed.Database))
            {
                Directory.CreateDirectory(root);
                using var legacy = MemoryDb.ReadOnly(seed.Database);
                legacy.Snapshot(Database);
            }
        }
        Save();
    }

    private static (JsonArray Blocks, JsonObject? Session, string Database)? FindLegacy(Workspace workspace)
    {
        var parent = Path.Combine(workspace.Root, "conversations", workspace.PresetId);
        if (!Directory.Exists(parent))
        {
            return null;
        }

        // Older versions had a separate preset session in every chat. Seed the shared one from
        // the most recent chat with preset activity, leaving all source records intact.
        foreach (var file in RoomLibrary.Files(parent).Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc))
        {
            try
            {
                var (blocks, session) = RoomLibrary.Project(file.FullName, (room, rows) =>
                    (new JsonArray(rows.Where(IsPreset).Select(JsonValues.Clone).ToArray()),
                        room["preset"]?.DeepClone() as JsonObject), default, presetBlocksOnly: true);
                var database = SessionFiles.Conversation(Path.Combine(parent, Path.GetFileNameWithoutExtension(file.Name)), "preset");
                if (session.GetArray("history").Count > 0 || blocks.Count > 0)
                {
                    return (blocks, session, database);
                }
                if (File.Exists(database))
                {
                    using var probe = MemoryDb.ReadOnly(database);
                    if (probe.HasEntriesTable() &&
                        probe.ListEntries(new() { ["notes_only"] = true, ["limit"] = 1 }).GetArray("entries").Count != 0)
                    {
                        return (blocks, session, database);
                    }
                }
            }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error))
            {
                // Malformed older conversations remain on disk and do not prevent opening a new one.
            }
        }
        return null;
    }

    public void Save()
    {
        AtomicFile.Write(Transcript, JsonValues.Serialize(Blocks));
        Journal.SnapshotWritten(Blocks);
    }

    public void ConsumeDraft()
    {
        if (Draft is null) return;
        File.Delete(DraftPath);
        Draft = null;
    }

    public static string Capture(Workspace workspace, AgentSession session, bool paused = false)
    {
        var id = JsonValues.NewId();
        var root = ConversationVersions.VersionRoot(workspace, id);
        Directory.CreateDirectory(root);
        ConversationStorage.Capture(session.Db, Path.Combine(root, "preset.sqlite"), paused: paused);
        new PresetKnowledge(workspace.Root, workspace.PresetId).Capture(Path.Combine(root, KnowledgeLibrary.FileName));
        ConversationStorage.WriteWorld(Path.Combine(root, "preset.json"), JsonValues.Serialize(workspace.Config));
        var templates = PresetTemplateStore.CaptureRunnables(workspace.Root, workspace.PresetId, workspace.Config);
        if (templates.Count > 0)
            ConversationStorage.WriteWorld(Path.Combine(root, "preset-templates.json"), JsonValues.Serialize(templates));
        ConversationStorage.MarkCompact(root);
        return id;
    }

    public async Task<(string Id, string Name, JsonObject? Input)> Fork(Workspace workspace, string blockId, bool reply,
        object traceGate, CancellationToken ct, string? nameOverride = null, Action<string>? registerRetry = null,
        HostPort? port = null, bool replay = false)
    {
        string version;
        JsonArray prefix;
        JsonObject? draft;
        lock (traceGate)
        {
            var marker = ConversationVersions.Find(Blocks, blockId, reply, "preset");
            version = marker.Version;
            prefix = new JsonArray(Blocks.Take(reply ? marker.Position + 1 : marker.Position).Select(JsonValues.Clone).ToArray());
            draft = reply ? null : ConversationVersions.Draft(Blocks[marker.Position], "preset");
        }
        var source = ConversationVersions.VersionRoot(workspace, version);
        var config = ConversationVersions.Read(Path.Combine(source, "preset.json"));
        var id = WorkspaceIds.New();
        var name = nameOverride ?? config.GetString("name", workspace.PresetId);
        config["name"] = name;
        config["id"] = id;
        config["parent_preset"] = workspace.PresetId;
        config["parent_message"] = blockId;
        config.Remove(PluginRuntime.LegacyOwners);
        // Installed background packages are signed for the original preset.
        if (config["appearance"] is JsonObject appearance) appearance.Remove("background_url");

        registerRetry?.Invoke(id);
        await WorkspaceTransfer.PublishPresetFork(workspace, source, config, prefix, replay ? null : draft, ct, port,
            retry: replay ? draft : null);
        return (id, name, draft);
    }

    public static bool IsPreset(JsonNode? node) => node.GetString("agent") is "preset" or "PresetAgent" or "PluginAgent";
}
