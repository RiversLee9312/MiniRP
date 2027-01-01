using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed class Workspace
{
    public string Root
    {
        get;
    }
    public string PresetId { get; private set; } = "";
    public string ChatId { get; private set; } = "";
    private volatile JsonObject config = new();
    public JsonObject Config { get => config; private set => config = value; }
    internal PluginRuntime? UpgradePlugins { get; set; }
    internal bool UpgradeRequired => PresetId.Length > 0 && NeedsUpgrade(PresetId);

    internal bool NeedsUpgrade(string id)
    {
        if (id.Length == 0) return false;
        PluginProjects.EnsureLegacyRegistered(Root, id);
        var location = PresetLibrary.Location(Root, id);
        var legacyJson = File.Exists(Path.ChangeExtension(location, ".json"));
        var receipt = UpgradeReceipt(id);
        if (File.Exists(receipt))
        {
            if (AtomicFile.Read(receipt) != "1") return true;
            // A verified JSON migration does not guarantee that its plugins
            // are still installed or authorized on a later launch.
            legacyJson = false;
        }
        if (!legacyJson && UpgradePlugins?.HasLoadedCatalog != true) return false;
        var config = id == PresetId ? Config : ReadPreset(id);
        // JSON backups identify presets that still require the older format check.
        if (legacyJson && (config.ContainsKey("setup_status") || config.GetObject("appearance").ContainsKey("background_url") ||
            config.ContainsKey("agentTemplateAssets") || config.GetObject("agentTemplates").Any(item =>
                PresetLibrary.AssetReference(config.GetObject("agentTemplates"), item.Key) != AgentTemplate.BaseUrl(item.Key)) ||
            AgentTemplate.Roles.Any(role => config.GetObject(role + "_agent").ContainsKey("system_prompt"))))
            return true;

        // 1.5.0 already wrote preset Libraries. Gate those presets only when
        // their actual dependencies cannot run under the live contract.
        if (UpgradePlugins is not { HasLoadedCatalog: true } plugins || !plugins.PresetDependenciesNeedUpgrade(id, config)) return false;
        AtomicFile.Write(receipt, "0");
        return true;
    }

    private string UpgradeReceipt(string id) => Path.Combine(SessionFiles.PresetDirectory(Root, id), "verified-library-v1");

    internal async Task VerifyUpgrade(PluginRuntime plugins, CancellationToken ct)
    {
        foreach (var role in AgentTemplate.Roles)
        {
            var url = PresetLibrary.AssetReference(Config.GetObject("agentTemplates"), role, AgentTemplate.BaseUrl(role));
            if ((await AgentTemplate.Resolve(url, this, Config, plugins, ct)).Role != role)
                throw new InvalidDataException("Repair the assigned agent template before completing the upgrade.");
        }
        if (plugins.HasLegacyProject(PresetId, Config, Root))
            throw new InvalidDataException("Finish upgrading the preset’s disabled plugin project before starting a chat.");
        var background = PresetLibrary.AssetReference(Config.GetObject("appearance"), "background_url");
        if (background.Length > 0) plugins.RequirePresetBackground(background, PresetId);
        ct.ThrowIfCancellationRequested();
        AtomicFile.Write(UpgradeReceipt(PresetId), "1");
    }
    internal bool SetupPending => Config.GetString("setup_status") == "draft";
    public JsonObject State { get; private set; } = new();
    internal object RoomGate { get; } = new();
    private JsonObject? worldBaseline;
    private JsonObject? legacyWorldBaseline;
    private string legacyWorldTitle = "";
    private string legacyWorldSource = "";
    internal JsonObject? WorldBaseline => worldBaseline;
    internal JsonObject? LegacyWorldBaseline => legacyWorldBaseline;
    internal string LegacyWorldTitle => legacyWorldTitle;
    internal string LegacyWorldSource => legacyWorldSource;
    private JsonObject? chatsBaseline;
    internal JsonObject? ChatsBaseline => chatsBaseline;
    internal void SetChatsBaseline(JsonObject? baseline) => chatsBaseline = baseline is null ? null : (JsonObject)baseline.DeepClone();
    internal void SetWorldState(JsonObject state) => State = state;
    internal void SetWorldBaseline(JsonObject? record) => worldBaseline = (JsonObject?)record?.DeepClone();
    internal void SetLegacyWorldBaseline(JsonObject state, string title, string source)
    {
        legacyWorldBaseline = (JsonObject)state.DeepClone();
        legacyWorldTitle = title;
        legacyWorldSource = source;
    }
    internal RunTraceJournal? TraceJournal { get; private set; }
    private RoomPacing? pacing;
    internal RoomPacing Pacing => LazyInitializer.EnsureInitialized(ref pacing, () => new(this));
    internal JsonObject RoomInfo { get; private set; } = new();
    private RoomBlockList? storedBlocks;
    private Func<JsonArray>? readMessages;
    internal IList<JsonNode?> StoredBlocks => storedBlocks is null ? RoomInfo.GetArray("blocks") : storedBlocks;
    internal bool HistoryDeferred => readMessages is not null;
    public JsonObject Chat
    {
        get
        {
            if (readMessages is not null) lock (RoomGate)
            {
                if (readMessages is { } read)
                {
                    var messages = read();
                    RoomInfo["blocks"] = storedBlocks!.Materialize();
                    RoomInfo["messages"] = messages;
                    readMessages = null;
                }
            }
            return RoomInfo;
        }
    }
    public bool SearchEnabled => Config.GetBoolean("search_enabled", true);
    internal bool CopilotEnabled => Config.GetObject("copilot").GetBoolean("enabled");
    public string Mode => RoomMode(RoomInfo, Config.GetString("chat_mode", "character"));

    private static string RoomMode(JsonObject room, string presetMode) =>
        room.GetString("mode", room["ensemble"] is JsonObject ? "ensemble" : presetMode);
    internal string EnvironmentChatIdentity =>
        Config.GetObject("env_agent")["chat_identity"] is JsonValue value && value.TryGetValue<string>(out var identity) &&
        identity.Trim() is { Length: > 0 and <= 120 } name && !name.Any(char.IsControl) ? name : "";
    internal string RequireEnvironmentChatIdentity() => EnvironmentChatIdentity is { Length: > 0 } identity
        ? identity : throw new UnauthorizedAccessException("The preset has not enabled EnvAgent chat posts.");
    public string AgentPrompt(string role) => AgentTemplate.Prompt(this, Config, role);
    internal string ChatGreeting => Config.GetObject("chat_agent").GetString("greeting_system_message").Trim();
    public string ChatRoot => Path.Combine(Root, "conversations", PresetId, ChatId);
    public Workspace(string root, bool seedDefaultPreset = true)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Path.Combine(Root, "presets"));
        if (seedDefaultPreset && !PresetLibrary.Ids(Root).Any())
        {
            var id = WorkspaceIds.New();
            var preset = Default();
            preset["id"] = id;
            AgentTemplate.Migrate(preset);
            PresetLibrary.Write(Root, id, preset);
        }
    }
    public static JsonObject Default() => new() { ["name"] = "Default", ["date_mode"] = WorldCalendar.Real, ["phase"] = "", ["canon"] = new JsonArray(), ["world"] = new JsonObject { ["summary"] = "", ["rules"] = new JsonArray() }, ["chat_agent"] = new JsonObject(), ["search_editor"] = new JsonObject(), ["page_editor"] = new JsonObject(), ["page_generator"] = new JsonObject(), ["stage"] = new JsonObject(), ["search_enabled"] = true };
    public (string Id, string Name) InitialPreset(string preferred = "")
    {
        var ids = PresetLibrary.Ids(Root);
        if (WorkspaceIds.IsValid(preferred)) ids = ids.Where(id => id != preferred).Prepend(preferred);
        var preset = PresetEntries(ids).FirstOrDefault();
        return (preset.GetString("id"), preset.GetString("name"));
    }

    public JsonArray Presets() => new(PresetEntries().ToArray());

    internal IEnumerable<JsonNode> PresetEntries() => PresetEntries(PresetLibrary.Ids(Root));

    private IEnumerable<JsonNode> PresetEntries(IEnumerable<string> candidates)
    {
        foreach (var id in candidates)
        {
            JsonObject? config = null;
            try
            {
                config = ReadPreset(id);
            }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error))
            {
                // One damaged preset must not block startup or access to the other editors.
            }
            if (config is not null)
            {
                yield return new JsonObject { ["id"] = id, ["name"] = config.GetString("name", id) };
            }
        }
    }
    public JsonArray Chats(string preset) => new(ChatEntries(preset).OrderByDescending(item => item.GetString("updated_at")).ToArray());

    internal IEnumerable<JsonNode> ChatEntries(string preset, string? query = null, CancellationToken ct = default)
    {
        WorkspaceIds.Require(preset);
        var path = Path.Combine(Root, "conversations", preset);
        if (!Directory.Exists(path))
        {
            yield break;
        }

        string? presetMode = null;
        foreach (var file in RoomLibrary.Files(path))
        {
            ct.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(file);
            if (!WorkspaceIds.IsValid(id)) continue;
            JsonObject? chat = null;
            try
            {
                chat = RoomLibrary.Project(file, (room, messages) =>
                {
                    var roomRoot = Path.ChangeExtension(file, null);
                    if (!room.ContainsKey("ensemble") && ChatsLibrary.Exists(roomRoot))
                    {
                        var withChats = (JsonObject)room.DeepClone();
                        withChats["ensemble"] = ChatsLibrary.LoadEnsembleFile(ChatsLibrary.Location(roomRoot));
                        room = withChats;
                    }
                    RepairLegacyBranchTitle(preset, room, ct);
                    return query is null || MatchesChat(room, messages, query) ? room : null;
                }, ct);
            }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { }
            if (chat is not null)
            {
                if (!chat.ContainsKey("mode") && chat["ensemble"] is not JsonObject && presetMode is null)
                {
                    try { presetMode = ReadPreset(preset).GetString("chat_mode", "character"); }
                    catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { presetMode = "character"; }
                }
                yield return new JsonObject { ["id"] = id, ["name"] = ConversationTitle.Name(chat),
                    ["avatar"] = ChatAvatars.Entry(chat),
                    ["ensemble"] = RoomMode(chat, presetMode ?? "character") == "ensemble",
                    ["untitled_branch"] = ConversationTitle.IsUntitledBranch(chat),
                    ["updated_at"] = chat.GetString("updated_at", File.GetLastWriteTimeUtc(file).ToString("O")) };
            }
        }
    }
    private static bool MatchesChat(JsonObject chat, IEnumerable<JsonNode?> messages, string query)
    {
        bool Contains(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool MatchesMessage(JsonNode? item) => Contains(item.GetString("content")) || Contains(item.GetString("reply"));
        if (Contains(ConversationTitle.Name(chat)) || messages.Any(MatchesMessage)) return true;
        var room = chat.GetObject("ensemble");
        return new[] { "chats", "private_chats", "archived_chats", "rooms" }.SelectMany(room.GetArray)
            .Any(scene => Contains(scene.GetString("name")) || scene.GetArray("messages").Any(MatchesMessage));
    }

    private bool RepairLegacyBranchTitle(string preset, JsonObject room, CancellationToken ct) =>
        ConversationTitle.RepairLegacyBranch(room, parent =>
        {
            var path = Path.Combine(Root, "conversations", preset, parent + ".json");
            if (!RoomLibrary.Exists(path)) return null;
            try { return RoomLibrary.Project(path, (head, _) => head, ct); }
            catch (Exception error) when (PresetLibrary.IsUnreadable(error)) { return null; }
        }, (parent, child, block) => WorkspaceCatalog.IsRetryFork(Root, preset, parent, child, block));

    // Storage-only conversion. Trace recovery belongs to the selected room, never to startup.
    internal static void MigrateRoom(string root, string preset, string room, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var directory = Path.Combine(root, "conversations", WorkspaceIds.Require(preset), WorkspaceIds.Require(room));
        var file = directory + ".json";
        var target = directory + ".library";
        if (File.Exists(target) || !File.Exists(file)) return;

        var modified = File.GetLastWriteTimeUtc(file);
        var source = AtomicFile.Read(file);
        token.ThrowIfCancellationRequested();
        var document = StrictJson.Parse(source) as JsonObject
            ?? throw new InvalidDataException("Expected a room document.");
        // Python transcripts can contain a stale non-array block cache. Rebuild it
        // only when there is a real legacy history and no malformed message store.
        if (document["chat"] is not JsonObject legacy || legacy["history"] is not JsonArray || document["messages"] is not (null or JsonArray))
            RoomLibrary.ValidateHistory(document);
        var backups = Path.Combine(directory, "migration");
        if (document["chat"] is JsonObject && document["blocks"] is not JsonArray)
        {
            var original = Path.Combine(backups, "python-v1.json");
            if (!File.Exists(original)) AtomicFile.Write(original, source);
            LegacyImporter.ImportChat(document);
            if (document["world"] is not JsonObject)
                document["world"] = LegacyImporter.World(root, preset) ?? InitialWorld(PresetLibrary.Read(root, preset));
            document["preset"] = preset;
        }
        document["messages"] ??= new JsonArray();
        document["blocks"] ??= new JsonArray();
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(backups);
        RoomLibrary.Write(file, document);
        File.SetLastWriteTimeUtc(target, modified);
        var backup = Path.Combine(backups, "room-v1.json");
        if (!File.Exists(backup)) File.Move(file, backup);
    }

    public void Select(string preset, string? chat)
    {
        UsePreset(preset);
        ChatId = string.IsNullOrEmpty(chat) ? WorkspaceIds.New() : WorkspaceIds.Require(chat);
        storedBlocks = null;
        readMessages = null;
        MigrateRoom(Root, preset, ChatId, CancellationToken.None);
        if (File.Exists(ChatRoot + ".library"))
            (RoomInfo, storedBlocks, readMessages) = RoomLibrary.Open(ChatRoot + ".json");
        else if (!string.IsNullOrEmpty(chat))
            throw new FileNotFoundException("The requested conversation no longer exists.");
        else
        {
            var defaultName = Config.GetString("default_room_name").Trim();
            RoomInfo = new JsonObject { ["id"] = ChatId, ["name"] = defaultName, ["messages"] = new JsonArray(), ["blocks"] = new JsonArray() };
            if (defaultName.Length > 0) RoomInfo["title_source"] = "default";
        }
        if (RoomInfo.TryGetPropertyValue("ensemble", out var rawEnsemble) && rawEnsemble is not null && rawEnsemble is not JsonObject)
            throw new InvalidDataException("Invalid legacy ensemble state.");
        var chats = new ChatsLibrary(this);
        if (ChatsLibrary.Exists(ChatRoot) || RoomInfo["ensemble"] is JsonObject)
        {
            chats.EnsureMigrated();
            if (File.Exists(chats.FilePath))
            {
                var ensemble = chats.LoadEnsemble();
                RoomInfo["ensemble"] = ensemble;
                SetChatsBaseline(ensemble);
            }
            else if (RoomInfo["ensemble"] is JsonObject legacy) SetChatsBaseline(legacy);
            AgentMessageAttachments.MigrateStoredRoom(RoomInfo);
        }

        var journal = Path.Combine(ChatRoot, RunTraceJournal.FileName);
        TraceJournal = new(journal, Root);
        CopilotHistory.RepairSplitToolResults(RoomInfo);
        if (File.Exists(journal)) TraceJournal.Restore(Chat);
        if (WorldLibrary.Exists(ChatRoot))
        {
            var record = new WorldLibrary(this).ReadRecordForWorkspace();
            State = WorldLibrary.ToState(record);
            RoomInfo["name"] = record.GetString("title");
            RoomInfo["title_source"] = record.GetString("title_source");
            RoomInfo.Remove("world");
            SetWorldBaseline(record);
        }
        else
        {
            if (RoomInfo.TryGetPropertyValue("world", out var raw) && raw is not JsonObject && raw is not null)
                throw new InvalidDataException("Invalid world state.");
            State = RoomInfo["world"] as JsonObject is { } worldState ? (JsonObject)worldState.DeepClone() : InitialWorld();
            SetWorldBaseline(null);
        }
        if (File.Exists(RoomFacts.Location(ChatRoot))) State.Remove("canon");
        Directory.CreateDirectory(ChatRoot);
        var repaired = RepairLegacyBranchTitle(preset, RoomInfo, CancellationToken.None);
        RoomInfo["name"] ??= ConversationTitle.Name(RoomInfo);
        var questionMigrated = Pacing.MigrateLegacyQuestion();
        if (repaired || questionMigrated) Save(touch: false);
        if (!WorldLibrary.Exists(ChatRoot))
            SetLegacyWorldBaseline(State, ConversationTitle.Name(RoomInfo), RoomInfo.GetString("title_source"));
    }

    public void UsePreset(string preset)
    {
        var config = ReadPreset(preset);
        var legacy = !config.ContainsKey("agentTemplates") || AgentTemplate.Roles.Any(role => config[role + "_agent"] is JsonObject settings && settings.ContainsKey("system_prompt"));
        AgentTemplate.Migrate(config);
        if (legacy) PresetLibrary.Write(Root, preset, config);
        PluginProjects.EnsureLegacyRegistered(Root, preset);
        PresetId = preset;
        Config = config;
    }

    internal bool PresetSetupPending(string preset) => preset.Length > 0 &&
        (preset == PresetId ? SetupPending : ReadPreset(preset).GetString("setup_status") == "draft");

    private JsonObject ReadPreset(string preset) =>
        PresetLibrary.Read(Root, preset);

    internal void Trash(string preset, string? chat)
    {
        var target = Path.Combine(Root, "trash", JsonValues.NewId());
        Directory.CreateDirectory(target);
        var parent = Path.Combine(Root, "conversations", preset);
        void MoveFile(string path, string name)
        {
            if (File.Exists(path)) File.Move(path, Path.Combine(target, name));
        }
        void MoveDirectory(string path, string name)
        {
            if (Directory.Exists(path)) Directory.Move(path, Path.Combine(target, name));
        }
        if (chat is null)
        {
            PresetLibrary.Trash(Root, preset, target);
            MoveDirectory(parent, "conversations");
            MoveDirectory(Path.Combine(Root, "preset_sessions", preset), "preset-session");
        }
        else
        {
            MoveFile(Path.Combine(parent, chat + ".library"), chat + ".library");
            MoveFile(Path.Combine(parent, chat + ".json"), chat + ".json");
            MoveDirectory(Path.Combine(parent, chat), "session");
        }
    }
    public void Save(bool touch = true)
    {
        lock (RoomGate)
        {
            if (ChatId.Length == 0) return;
            RoomLibrary.CheckWritable(ChatRoot + ".json");
            var worldExists = WorldLibrary.Exists(ChatRoot);
            if (HistoryDeferred && worldExists)
            {
                // This snapshot never loaded its history, so it has no room edits
                // to publish. The world Library is authoritative and can be merged
                // without touching a room head that another writer may have moved.
                if (File.Exists(RoomFacts.Location(ChatRoot))) State.Remove("canon");
                new WorldLibrary(this).SyncFromWorkspace();
                return;
            }
            // Materialize and validate the room before committing the world so a
            // stale room history or invalid record cannot leave a half write.
            var chat = Chat;
            RoomLibrary.ValidateHistory(chat);
            AgentMessageAttachments.MigrateStoredRoom(chat);
            if (File.Exists(RoomFacts.Location(ChatRoot))) State.Remove("canon");
            if (worldExists)
            {
                new WorldLibrary(this).SyncFromWorkspace();
                chat.Remove("world");
            }
            else chat["world"] = State.DeepClone();
            chat["preset"] = PresetId;
            if (touch) chat["updated_at"] = DateTimeOffset.UtcNow.ToString("O");
            var persistedEnsemble = chat.TryGetPropertyValue("ensemble", out var ensembleNode) && ensembleNode is JsonObject ensemble
                ? ensemble : null;
            if (persistedEnsemble is not null)
            {
                var chats = new ChatsLibrary(this);
                if (!File.Exists(chats.FilePath)) chats.EnsureMigrated();
                if (File.Exists(chats.FilePath)) chats.SaveEnsemble(persistedEnsemble);
            }
            // A new room freezes the preset knowledge seed in the same
            // persistence step that creates the room. Existing legacy rooms
            // still migrate their old material on first knowledge access.
            var newRoom = !RoomLibrary.Exists(ChatRoot + ".json");
            var knowledgePath = KnowledgeLibrary.Location(ChatRoot);
            var backupPath = KnowledgeLibrary.LegacyBackupLocation(ChatRoot);
            var backupExisted = File.Exists(backupPath);
            var knowledgeExisted = File.Exists(knowledgePath);
            var hadCanon = State.TryGetPropertyValue("canon", out var originalCanon);
            var originalCanonCopy = originalCanon?.DeepClone();
            void RollBackNewKnowledge()
            {
                var knowledgeCreated = !knowledgeExisted && File.Exists(knowledgePath);
                if (knowledgeCreated)
                {
                    try { File.Delete(knowledgePath); } catch { }
                    if (!backupExisted)
                    {
                        try { File.Delete(backupPath); } catch { }
                    }
                }
                if (hadCanon) State["canon"] = originalCanonCopy;
                else if (knowledgeCreated) State.Remove("canon");
            }
            if (newRoom)
            {
                try { new KnowledgeLibrary(this).EnsureMigrated(preserveCanon: true); }
                catch { RollBackNewKnowledge(); throw; }
            }
            (string Revision, RoomLibraryView[] Changes, string[] ChatChanges) written;
            try
            {
                written = RoomLibrary.Write(ChatRoot + ".json", chat, ["ensemble", "chatObservations"]);
            }
            catch
            {
                if (!RoomLibrary.Exists(ChatRoot + ".json")) RollBackNewKnowledge();
                throw;
            }
            var (revision, changes, chatChanges) = written;
            if (!WorldLibrary.Exists(ChatRoot))
                SetLegacyWorldBaseline(State, ConversationTitle.Name(RoomInfo), RoomInfo.GetString("title_source"));
            foreach (var view in changes) LibraryChanges.Publish(RoomLibrary.Observation(ChatRoot, view), revision);
            foreach (var observation in chatChanges) LibraryChanges.Publish(RoomLibrary.ChatObservationPath(ChatRoot, observation), revision);
            if (changes.Length != 0 || chatChanges.Length != 0) UpgradePlugins?.WakeLocalFlows(PresetId);
            TraceJournal?.SnapshotWritten(chat);
        }
    }
    public void Commit(JsonObject state)
    {
        lock (RoomGate)
        {
            if (ChatId.Length == 0)
            {
                State = state;
                return;
            }
            var library = new WorldLibrary(this);
            RoomLibrary.CheckWritable(ChatRoot + ".json");
            if (!HistoryDeferred)
            {
                var chat = Chat;
                RoomLibrary.ValidateHistory(chat);
                AgentMessageAttachments.MigrateStoredRoom(chat);
            }
            var previousState = State;
            var previousBaseline = WorldBaseline;
            var hadName = RoomInfo.ContainsKey("name");
            var previousName = RoomInfo.GetString("name");
            var hadSource = RoomInfo.ContainsKey("title_source");
            var previousSource = RoomInfo.GetString("title_source");
            try
            {
                library.EnsureMigrated();
                library.CommitState(state);
                // A deferred room has not been read into this snapshot; the world
                // Library owns state and title, so there is nothing safe to write back.
                if (!HistoryDeferred) Save();
            }
            catch
            {
                State = previousState;
                SetWorldBaseline(previousBaseline);
                if (hadName) RoomInfo["name"] = previousName; else RoomInfo.Remove("name");
                if (hadSource) RoomInfo["title_source"] = previousSource; else RoomInfo.Remove("title_source");
                throw;
            }
        }
    }
    public void CommitConfig(JsonObject config)
    {
        AgentTemplate.Migrate(config);
        PresetLibrary.Write(Root, PresetId, config);
        Config = config;
        Save();
    }
    public string CreatePreset(string name, bool interview = false)
    {
        var config = Default();
        config["name"] = name;
        if (interview) config["setup_status"] = "draft";
        var id = WorkspaceIds.New();
        config["id"] = id;
        AgentTemplate.Migrate(config);
        PresetLibrary.Write(Root, id, config);
        return id;
    }
    internal JsonObject InitialWorld() => InitialWorld(Config);

    private static JsonObject InitialWorld(JsonObject config) => new()
    {
        ["sim_date"] = JsonValues.Clone(config["sim_date"]), ["phase"] = config.GetString("phase"),
        ["canon"] = JsonValues.Clone(config["canon"]) ?? new JsonArray(), ["search_cache"] = new JsonObject(),
        ["pages"] = new JsonObject()
    };

    internal string WorldDate => WorldCalendar.Render(WorldCalendar.Date(Config, State, WorldCalendar.Today));

    internal static void StampMessage(JsonObject block)
    {
        block["sent_at_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    public string WorldText => JsonValues.Serialize(new JsonObject
    {
        ["preset"] = Config.GetString("name"),
        ["world"] = JsonValues.Clone(Config["world"]),
        ["instruction"] = "The timeline and phase describe the current room. Use api.Storage.getLibraryAssetURL('knowledge', {context:'room'}) and api.Library.read to consult the room knowledge Library. The brief introduction is only an index. Cached web documents are historical material.",
        ["current_state"] = new JsonObject
        {
            ["sim_date"] = WorldDate,
            ["date_mode"] = WorldCalendar.Mode(Config),
            ["phase"] = State.GetString("phase"),
            ["knowledge_library_brief_intro"] = WorkspaceIds.IsValid(PresetId)
                ? KnowledgeLibrary.LibraryUrl(PresetId) : KnowledgeLibrary.LegacyFactsUrl
        }
    });
    public string Conversation
    {
        get { lock (RoomGate) return JsonValues.Serialize(Chat.GetArray("messages")); }
    }
    public string RecentConversation(int maxCharacters)
    {
        var excerpts = new Stack<string>();
        foreach (var message in Chat.GetArray("messages").Reverse())
        {
            var content = message.GetString("content");
            if (content.Length == 0) continue;
            var role = message.GetString("role");
            var length = Math.Min(content.Length, maxCharacters - role.Length - 4);
            if (length <= 0) break;
            excerpts.Push(role + ": " + content[..length]);
            maxCharacters -= length + role.Length + 3;
        }
        return string.Join('\n', excerpts);
    }
    public static string Safe(string id)
    {
        if (id.Length == 0 || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
        {
            throw new ArgumentException("Invalid identifier");
        }

        return id;
    }
}
