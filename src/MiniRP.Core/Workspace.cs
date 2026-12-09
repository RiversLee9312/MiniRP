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
    public JsonObject Config { get; private set; } = new();
    internal bool SetupPending => Config.GetString("setup_status") == "draft";
    public JsonObject State { get; private set; } = new();
    internal object RoomGate { get; } = new();
    internal RunTraceJournal? TraceJournal { get; private set; }
    private RoomPacing? pacing;
    internal RoomPacing Pacing => LazyInitializer.EnsureInitialized(ref pacing, () => new(this));
    public JsonObject Chat { get; private set; } = new();
    public bool AgenticSearch => Config.GetBoolean("agentic_search", true);
    internal bool CopilotEnabled => Config.GetObject("copilot").GetBoolean("enabled");
    public string Mode => Chat.GetString("mode", Config.GetString("chat_mode", "character"));
    internal string EnvironmentChatIdentity =>
        Config.GetObject("env_agent")["chat_identity"] is JsonValue value && value.TryGetValue<string>(out var identity) &&
        identity.Trim() is { Length: > 0 and <= 120 } name && !name.Any(char.IsControl) ? name : "";
    internal string RequireEnvironmentChatIdentity() => EnvironmentChatIdentity is { Length: > 0 } identity
        ? identity : throw new UnauthorizedAccessException("The preset has not enabled EnvAgent chat posts.");
    public string AgentPrompt(string role) => Config.GetObject("agentTemplateAssets")
        .GetObject(Config.GetObject("agentTemplates").GetString(role)).GetString("instructions",
            Config.GetObject(role + "_agent").GetString("system_prompt"));
    internal string ChatGreeting => Config.GetObject("chat_agent").GetString("greeting_system_message").Trim();
    public string ChatRoot => Path.Combine(Root, "conversations", PresetId, ChatId);
    public Workspace(string root, bool seedDefaultPreset = true)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Path.Combine(Root, "presets"));
        if (seedDefaultPreset && !Directory.EnumerateFiles(Path.Combine(Root, "presets"), "*.json").Any())
        {
            var id = WorkspaceIds.New();
            var preset = Default();
            preset["id"] = id;
            AgentTemplate.Migrate(preset);
            AtomicFile.Write(Path.Combine(Root, "presets", id + ".json"), JsonValues.Serialize(preset));
        }
    }
    public static JsonObject Default() => new() { ["name"] = "Default", ["date_mode"] = WorldCalendar.Real, ["phase"] = "", ["canon"] = new JsonArray(), ["world"] = new JsonObject { ["summary"] = "", ["rules"] = new JsonArray() }, ["chat_agent"] = new JsonObject(), ["search_editor"] = new JsonObject(), ["page_editor"] = new JsonObject(), ["page_generator"] = new JsonObject(), ["stage"] = new JsonObject() };
    public (string Id, string Name) InitialPreset()
    {
        var preset = PresetEntries().FirstOrDefault();
        return (preset.GetString("id"), preset.GetString("name"));
    }

    public JsonArray Presets() => new(PresetEntries().ToArray());

    internal IEnumerable<JsonNode> PresetEntries()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root, "presets"), "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (!WorkspaceIds.IsValid(id)) continue;
            JsonObject? config = null;
            try
            {
                config = JsonValues.ParseObject(AtomicFile.Read(file));
            }
            catch (System.Text.Json.JsonException) { }
            catch (FileNotFoundException) { }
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

        foreach (var file in Directory.EnumerateFiles(path, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(file);
            if (!WorkspaceIds.IsValid(id)) continue;
            JsonObject? chat = null;
            try
            {
                chat = JsonValues.ParseObject(AtomicFile.Read(file));
            }
            catch (System.Text.Json.JsonException) { }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            if (chat is not null)
            {
                ConversationTitle.ClearLegacyTitle(chat);
                if (query is not null && !MatchesChat(chat, query)) continue;
                yield return new JsonObject { ["id"] = id, ["name"] = ConversationTitle.Display(chat),
                    ["ensemble"] = chat.GetString("mode") == "ensemble" || chat["ensemble"] is JsonObject,
                    ["untitled_branch"] = chat.GetString("name").Length == 0 && chat.GetString("parent_chat").Length > 0,
                    ["updated_at"] = chat.GetString("updated_at", File.GetLastWriteTimeUtc(file).ToString("O")) };
            }
        }
    }
    private static bool MatchesChat(JsonObject chat, string query)
    {
        bool Contains(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
        bool MatchesMessage(JsonNode? item) => Contains(item.GetString("content")) || Contains(item.GetString("reply"));
        if (Contains(ConversationTitle.Display(chat)) || chat.GetArray("messages").Any(MatchesMessage)) return true;
        var room = chat.GetObject("ensemble");
        return new[] { "chats", "private_chats", "archived_chats" }.SelectMany(room.GetArray)
            .Any(scene => Contains(scene.GetString("name")) || scene.GetArray("messages").Any(MatchesMessage));
    }

    public void Select(string preset, string? chat)
    {
        UsePreset(preset);
        ChatId = string.IsNullOrEmpty(chat) ? WorkspaceIds.New() : WorkspaceIds.Require(chat);
        var file = Path.Combine(Root, "conversations", preset, ChatId + ".json");
        if (!string.IsNullOrEmpty(chat) && !File.Exists(file))
        {
            throw new FileNotFoundException("The requested conversation no longer exists.");
        }
        var source = File.Exists(file) ? AtomicFile.Read(file) : null;
        Chat = source is not null ? JsonValues.ParseObject(source) : new JsonObject { ["id"] = ChatId, ["name"] = "", ["messages"] = new JsonArray(), ["blocks"] = new JsonArray() };
        var legacy = Chat["chat"] is JsonObject && Chat["blocks"] is not JsonArray;
        if (legacy)
        {
            var backup = Path.Combine(ChatRoot, "migration", "python-v1.json");
            if (!File.Exists(backup)) AtomicFile.Write(backup, source!);
            LegacyImporter.ImportChat(Chat);
        }
        if (Chat["messages"] is not JsonArray) Chat["messages"] = new JsonArray();
        if (Chat["blocks"] is not JsonArray) Chat["blocks"] = new JsonArray();
        TraceJournal = new(Path.Combine(ChatRoot, RunTraceJournal.FileName), Root);
        TraceJournal.Restore(Chat);
        State = Chat["world"] as JsonObject is { } world ? (JsonObject)world.DeepClone()
            : (legacy ? LegacyImporter.World(Root, preset) : null)
            ?? InitialWorld();
        Directory.CreateDirectory(ChatRoot);
        if (legacy) Save();
    }

    public void UsePreset(string preset)
    {
        var config = ReadPreset(preset);
        PresetId = preset;
        var legacy = !config.ContainsKey("agentTemplates") || AgentTemplate.Roles.Any(role => config[role + "_agent"] is JsonObject settings && settings.ContainsKey("system_prompt"));
        AgentTemplate.Migrate(config);
        Config = config;
        if (legacy) AtomicFile.Write(Path.Combine(Root, "presets", preset + ".json"), config.ToJsonString());
    }

    internal bool PresetSetupPending(string preset) => preset.Length > 0 &&
        (preset == PresetId ? SetupPending : ReadPreset(preset).GetString("setup_status") == "draft");

    private JsonObject ReadPreset(string preset) =>
        JsonValues.ParseObject(AtomicFile.Read(Path.Combine(Root, "presets", WorkspaceIds.Require(preset) + ".json")));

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
            MoveFile(Path.Combine(Root, "presets", preset + ".json"), "preset.json");
            MoveDirectory(parent, "conversations");
            MoveDirectory(Path.Combine(Root, "preset_sessions", preset), "preset-session");
        }
        else
        {
            MoveFile(Path.Combine(parent, chat + ".json"), chat + ".json");
            MoveDirectory(Path.Combine(parent, chat), "session");
        }
    }
    public void Save()
    {
        lock (RoomGate)
        {
            if (ChatId.Length == 0) return;
            Chat["world"] = State.DeepClone();
            Chat["preset"] = PresetId;
            Chat["updated_at"] = DateTimeOffset.UtcNow.ToString("O");
            AtomicFile.Write(Path.Combine(Root, "conversations", PresetId, ChatId + ".json"), JsonValues.Serialize(Chat));
            TraceJournal?.SnapshotWritten(Chat);
        }
    }
    public void Commit(JsonObject state)
    {
        lock (RoomGate)
        {
            State = state;
            Save();
        }
    }
    public void CommitConfig(JsonObject config)
    {
        AgentTemplate.Migrate(config);
        AtomicFile.Write(Path.Combine(Root, "presets", WorkspaceIds.Require(PresetId) + ".json"), JsonValues.Serialize(config));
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
        AtomicFile.Write(Path.Combine(Root, "presets", id + ".json"), JsonValues.Serialize(config));
        return id;
    }
    internal JsonObject InitialWorld() => new()
    {
        ["sim_date"] = JsonValues.Clone(Config["sim_date"]), ["phase"] = Config.GetString("phase"),
        ["canon"] = JsonValues.Clone(Config["canon"]) ?? new JsonArray(), ["search_cache"] = new JsonObject(),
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
        ["instruction"] = "The timeline and phase describe the current room. Look up established facts with the library skill. Cached web documents are historical material.",
        ["current_state"] = new JsonObject
        {
            ["sim_date"] = WorldDate,
            ["date_mode"] = WorldCalendar.Mode(Config),
            ["phase"] = State.GetString("phase"),
            ["facts_library"] = RoomFacts.Library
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
