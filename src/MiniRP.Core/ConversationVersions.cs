using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ConversationVersions
{
    public static string Capture(Workspace workspace, IReadOnlyDictionary<string, AgentSession> sessions,
        AgentSession.ReplyCheckpoint? reply = null, bool paused = false)
    {
        var id = JsonValues.NewId();
        var root = VersionRoot(workspace, id);
        Directory.CreateDirectory(root);
        void CaptureSession(MemoryDb database, string path) =>
            ConversationStorage.Capture(database, path, reply?.Database == database.Path ? reply.Apply : null, paused);
        foreach (var (role, session) in sessions)
        {
            if (role != "preset")
            {
                CaptureSession(session.Db, Path.Combine(root, role + ".sqlite"));
            }
        }
        lock (workspace.RoomGate)
        {
            if (KnowledgeLibrary.Exists(workspace.ChatRoot))
                new KnowledgeLibrary(workspace).Capture(Path.Combine(root, KnowledgeLibrary.FileName));
            else RoomFacts.CaptureLegacy(workspace.ChatRoot, Path.Combine(root, RoomFacts.FileName));
            SearchCache.ForRoom(workspace).Capture(Path.Combine(root, SearchCache.FileName));
            new WorldLibrary(workspace).Capture(Path.Combine(root, WorldLibrary.FileName));
            ConversationStorage.WriteWorld(Path.Combine(root, "world.json"), JsonValues.Serialize(workspace.State));
            var pause = new JsonObject
            {
                ["paused_by_player"] = workspace.RoomInfo.GetBoolean("_paused_by_player"),
                ["question"] = workspace.Pacing.CaptureActiveQuestionRaw()
            };
            ConversationStorage.WriteWorld(Path.Combine(root, "pause.json"), JsonValues.Serialize(pause));
            if (ChatAvatars.Entry(workspace.Chat) is { } avatar)
                ConversationStorage.WriteWorld(Path.Combine(root, "avatar.json"), JsonValues.Serialize(avatar));
            if (workspace.Chat["ensemble"] is JsonObject ensemble)
            {
                var chats = new ChatsLibrary(workspace);
                if (File.Exists(chats.FilePath)) ChatsLibrary.CaptureEnsemble(ensemble, Path.Combine(root, ChatsLibrary.FileName), default);
                else ConversationStorage.WriteWorld(Path.Combine(root, "ensemble.json"), JsonValues.Serialize(ensemble));
                foreach (var member in ensemble.GetArray("agents"))
                foreach (var role in ActorRoles)
                {
                    var participant = PresetDesign.Id(member.GetString("id"));
                    var file = SessionFiles.Ensemble(workspace.ChatRoot, participant, role);
                    if (!File.Exists(file)) continue;
                    using var database = MemoryDb.OpenScratch(file);
                    if (database.HasEntriesTable())
                        CaptureSession(database, ActorFile(root, participant, role));
                }
            }
            if (workspace.Chat["_copilot"] is JsonObject player)
            {
                ConversationStorage.WriteWorld(Path.Combine(root, "copilot.json"), JsonValues.Serialize(player));
                foreach (var role in CopilotRoles)
                {
                    var file = SessionFiles.Conversation(workspace.ChatRoot, role);
                    if (!File.Exists(file)) continue;
                    using var database = MemoryDb.OpenScratch(file);
                    if (database.HasEntriesTable()) CaptureSession(database, Path.Combine(root, role + ".sqlite"));
                }
            }
        }
        ConversationStorage.MarkCompact(root);
        return id;
    }

    public static (string Id, string Input, JsonArray Attachments, JsonObject? OpenUiAction) Fork(
        Workspace workspace, string blockId, IEnumerable<string> roles, bool afterReply, bool seedDraft, string agent = "chat",
        JsonArray? sceneBlocks = null, string scene = "", CancellationToken ct = default, string? name = null, bool retry = false,
        Action<string>? registerRetry = null)
    {
        var blocks = workspace.Chat.GetArray("blocks");
        var source = sceneBlocks ?? blocks;
        var (position, version) = Find(source, blockId, afterReply, agent, sceneBlocks is not null);
        var marker = source[position]!;

        var root = VersionRoot(workspace, version);
        var id = WorkspaceIds.New();
        ct.ThrowIfCancellationRequested();
        using var stage = new WorkspaceTransfer.Staging(workspace.Root);
        var parent = Path.Combine(stage.Path, "conversations", workspace.PresetId);
        var target = SessionFiles.ConversationDirectory(Path.Combine(parent, id));
        Directory.CreateDirectory(target);
        void RestoreSession(string snapshot, string database)
        {
            ct.ThrowIfCancellationRequested();
            Restore(snapshot, database);
            stage.Include(database);
        }
        foreach (var role in roles)
        {
            var database = Path.Combine(target, role + ".sqlite");
            RestoreSession(Path.Combine(root, role + ".sqlite"), database);
            if (role == "env")
            {
                // This room's first-turn notification must not wake EnvAgent in
                // a newly opened fork. Preserve unrelated saved notifications.
                using var session = MemoryDb.OpenScratch(database);
                if (session.HasEntriesTable() && session.Get(SessionNotifications.NotificationPrefix + SessionNotifications.ConversationStartedId(workspace.ChatId)) is not null)
                    SessionNotifications.Discard(session, SessionNotifications.ConversationStartedId(workspace.ChatId));
            }
        }

        var prefix = new JsonArray();
        var sourceMessages = workspace.Chat.GetArray("messages");
        var messageOffsets = new int[sourceMessages.Count + 1];
        for (var i = 0; i < sourceMessages.Count; i++)
            messageOffsets[i + 1] = messageOffsets[i] + (PresetConversation.IsPreset(sourceMessages[i]) ? 0 : 1);
        foreach (var block in blocks.Take(sceneBlocks is null ? (afterReply ? position + 1 : position) : marker.GetInt32("room_block_index")).Where(block => !PresetConversation.IsPreset(block)))
        {
            var copy = (JsonObject)block!.DeepClone();
            if (copy.ContainsKey("message_index"))
            {
                copy["message_index"] = messageOffsets[Math.Clamp(copy.GetInt32("message_index"), 0, sourceMessages.Count)];
            }
            prefix.AddNode(copy);
        }
        var messages = new JsonArray();
        foreach (var message in sourceMessages.Take(marker.GetInt32("message_index")).Where(message => !PresetConversation.IsPreset(message)))
        {
            messages.AddNode(JsonValues.Clone(message));
        }
        var world = Read(Path.Combine(root, "world.json"));
        var knowledgeSnapshot = Path.Combine(root, KnowledgeLibrary.FileName);
        if (ConversationStorage.Exists(knowledgeSnapshot))
        {
            var branchRoot = Path.Combine(parent, id);
            Directory.CreateDirectory(branchRoot);
            var restoredKnowledge = KnowledgeLibrary.Location(branchRoot);
            Restore(knowledgeSnapshot, restoredKnowledge);
            KnowledgeLibrary.ResetObservation(restoredKnowledge);
            stage.Include(restoredKnowledge);
            world.Remove("canon");
        }
        var facts = Path.Combine(root, RoomFacts.FileName);
        if (ConversationStorage.Exists(facts))
        {
            var branchRoot = Path.Combine(parent, id);
            Directory.CreateDirectory(branchRoot);
            var restored = RoomFacts.LegacyLocation(branchRoot);
            Restore(facts, restored);
            using (var database = new LibraryDb(restored, true)) database.ResetObservation();
            stage.Include(restored);
            world.Remove("canon");
        }
        var cacheSnapshot = Path.Combine(root, SearchCache.FileName);
        if (ConversationStorage.Exists(cacheSnapshot))
        {
            var branchRoot = Path.Combine(parent, id);
            Directory.CreateDirectory(branchRoot);
            var restoredCache = Path.Combine(branchRoot, SearchCache.FileName);
            Restore(cacheSnapshot, restoredCache);
            SearchCache.ResetObservation(restoredCache);
            stage.Include(restoredCache);
        }
        var worldSnapshot = Path.Combine(root, WorldLibrary.FileName);
        string? restoredWorld = null;
        if (ConversationStorage.Exists(worldSnapshot))
        {
            var branchRoot = Path.Combine(parent, id);
            Directory.CreateDirectory(branchRoot);
            restoredWorld = Path.Combine(branchRoot, WorldLibrary.FileName);
            Restore(worldSnapshot, restoredWorld);
        }
        var branchName = name ?? "";
        var branchSource = retry ? workspace.RoomInfo.GetString("title_source") :
            name is not null ? "branch" : "";
        var branch = new JsonObject
        {
            ["id"] = id,
            ["name"] = branchName,
            ["parent_chat"] = workspace.ChatId,
            ["parent_message"] = blockId,
            ["mode"] = workspace.Mode,
            ["blocks"] = prefix,
            ["messages"] = messages,
            ["world"] = world
        };
        if (retry)
        {
            if (workspace.RoomInfo["title_source"] is { } sourceTitle) branch["title_source"] = sourceTitle.DeepClone();
        }
        else if (name is not null) branch["title_source"] = "branch";
        if (restoredWorld is not null)
        {
            // The world Library owns state and title; the branch starts a fresh
            // observation epoch with the branch title rather than the source title.
            WorldLibrary.SetTitleInFile(restoredWorld, branchName, branchSource);
            WorldLibrary.ResetObservation(restoredWorld);
            stage.Include(restoredWorld);
            branch.Remove("world");
        }
        var avatar = Path.Combine(root, "avatar.json");
        if (ConversationStorage.Exists(avatar)) branch[ChatAvatars.Key] = Read(avatar);
        var chatsSnapshot = Path.Combine(root, ChatsLibrary.FileName);
        var legacyEnsembleSnapshot = Path.Combine(root, "ensemble.json");
        var chatsSnapshotExists = ConversationStorage.Exists(chatsSnapshot);
        if (workspace.Mode == "ensemble" && (chatsSnapshotExists || ConversationStorage.Exists(legacyEnsembleSnapshot)))
        {
            var branchRoot = Path.Combine(parent, id);
            Directory.CreateDirectory(branchRoot);
            var branchChats = Path.Combine(branchRoot, ChatsLibrary.FileName);
            JsonObject ensemble;
            if (chatsSnapshotExists)
            {
                Restore(chatsSnapshot, branchChats);
                ensemble = ChatsLibrary.LoadEnsembleChecked(branchChats);
                File.Delete(branchChats);
            }
            else ensemble = Read(legacyEnsembleSnapshot);
            if (afterReply && sceneBlocks is not null)
            {
                // The reply was included before the snapshot ID itself was written onto the source message.
                foreach (var item in ensemble.GetArray("chats").Concat(ensemble.GetArray("archived_chats"))
                    .SelectMany(chat => chat.GetArray("blocks").Concat(chat.GetArray("messages")))
                    .OfType<JsonObject>().Where(item => item.GetString("id") == blockId))
                {
                    item["version"] = version;
                    item["room_block_index"] = marker.GetInt32("room_block_index");
                    item["message_index"] = marker.GetInt32("message_index");
                }
            }
            ChatsLibrary.CreateFromEnsemble(branchChats, ensemble, ct);
            ChatsLibrary.ResetObservation(branchChats);
            stage.Include(branchChats);
            if (!chatsSnapshotExists)
            {
                var legacyBackup = Path.Combine(branchRoot, "migration", ChatsLibrary.LegacyFileName);
                Directory.CreateDirectory(Path.GetDirectoryName(legacyBackup)!);
                if (!File.Exists(legacyBackup))
                    AtomicFile.Write(legacyBackup, JsonValues.Serialize(Read(legacyEnsembleSnapshot)));
                stage.Include(legacyBackup);
            }
            foreach (var member in ensemble.GetArray("agents"))
            foreach (var role in ActorRoles)
            {
                var participant = PresetDesign.Id(member.GetString("id"));
                var snapshot = ActorFile(root, participant, role);
                if (!ConversationStorage.Exists(snapshot)) continue;
                var database = SessionFiles.Ensemble(Path.Combine(parent, id), participant, role);
                RestoreSession(snapshot, database);
                if (afterReply && scene.Length > 0 && role == "chat" && participant == marker.GetString("participant"))
                {
                    using var copy = MemoryDb.OpenScratch(database);
                    AgentSession.RestoreLegacyRoomReply(copy, scene, marker);
                }
            }
        }
        var copilotSnapshot = Path.Combine(root, "copilot.json");
        if (ConversationStorage.Exists(copilotSnapshot))
        {
            branch["_copilot"] = Read(copilotSnapshot);
            foreach (var role in CopilotRoles)
            {
                var snapshot = Path.Combine(root, role + ".sqlite");
                if (ConversationStorage.Exists(snapshot))
                    RestoreSession(snapshot, Path.Combine(target, role + ".sqlite"));
            }
        }
        var pauseSnapshot = Path.Combine(root, "pause.json");
        if (ConversationStorage.Exists(pauseSnapshot))
        {
            var pause = Read(pauseSnapshot);
            if (pause.GetBoolean("paused_by_player")) branch["_paused_by_player"] = true;
            if (pause["question"] is JsonObject inherited)
            {
                var question = (JsonObject)inherited.DeepClone();
                var role = question.GetString("role", question.GetString("source"));
                var roleName = role == "env" ? "EnvAgent" : "CopilotAgent";
                var sessionId = WorkspaceIds.New();
                var taskId = WorkspaceIds.New();
                var roleDatabase = Path.Combine(target, (role == "env" ? "env" : "copilot") + ".sqlite");
                var existed = File.Exists(roleDatabase);
                if (!existed)
                {
                    using var created = new MemoryDb(roleDatabase);
                    created.WriteInternal((AgentRun.Prefix + "session", sessionId));
                    created.Execute("PRAGMA wal_checkpoint(TRUNCATE)");
                    stage.Include(roleDatabase);
                }
                else
                {
                    using var database = MemoryDb.OpenScratch(roleDatabase);
                    database.WriteInternal((AgentRun.Prefix + "session", sessionId));
                }
                question["task"] = taskId;
                question["session"] = sessionId;
                question["owner"] = HarnessExecution.Agent(sessionId, roleName).Subject;
                branch[RoomQuestionRecord.Key] = question;
                if (branch["_copilot"] is JsonObject copilotState)
                    copilotState.Remove(RoomQuestionRecord.LegacyCopilotQuestionKey);
            }
        }
        var input = marker.GetString("content");
        var attachments = (JsonArray)marker.GetArray("attachments").DeepClone();
        var action = JsonValues.Clone(marker["open_ui_action"]) as JsonObject;
        if (seedDraft)
        {
            var draft = Draft(marker, agent);
            if (scene.Length > 0) draft["conversation"] = scene;
            branch["draft"] = draft;
        }
        var document = Path.Combine(parent, id + ".json");
        RoomLibrary.Write(document, branch);
        stage.Include(Path.ChangeExtension(document, ".library"));
        registerRetry?.Invoke(id);
        stage.Publish(ct);
        return (id, input, attachments, action);
    }

    public static (int Position, string Version) Find(JsonArray blocks, string blockId, bool reply, string agent, bool scene = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockId);
        var expected = reply ? (scene ? "assistant" : "reply_end") : "user";
        for (var position = 0; position < blocks.Count; position++)
        {
            if (blocks[position] is not JsonObject marker || marker.GetString("id") != blockId) continue;
            var role = marker.GetString("role");
            var kind = marker.GetString("kind", role);
            var version = marker.GetString("version");
            if (marker.GetString("agent", "chat") == agent &&
                (kind == expected || scene && !reply && role == "system") &&
                version.Length > 0)
                return (position, version);
            break;
        }
        throw new InvalidOperationException("This message has no saved version for this agent.");
    }

    public static JsonObject Draft(JsonNode? block, string agent) => new()
    {
        ["agent"] = agent,
        ["text"] = block.GetString("content"),
        ["attachments"] = block.GetArray("attachments").DeepClone(),
        ["open_ui_action"] = JsonValues.Clone(block?["open_ui_action"])
    };

    public static string VersionRoot(Workspace workspace, string id) => Path.Combine(workspace.Root, "versions", Workspace.Safe(id));

    public static JsonObject Read(string path)
    {
        using var stream = ConversationStorage.Open(path);
        return JsonNode.Parse(stream) as JsonObject ?? throw new InvalidDataException("Invalid conversation snapshot.");
    }

    public static void Restore(string source, string target)
    {
        using var snapshot = ConversationStorage.Open(source);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var output = File.Create(target);
        snapshot.CopyTo(output);
    }

    private static readonly string[] ActorRoles = ["chat", "search", "direct-chat", "direct-search"];
    private static readonly string[] CopilotRoles = ["copilot", "copilot-search"];
    private static string ActorFile(string root, string member, string role) => Path.Combine(root, $"actor-{member}-{role}.sqlite");
}
