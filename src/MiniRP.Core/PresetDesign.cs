using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PresetDesign
{
    internal const string Interview = """
        Draft setup. Ask one question at a time, only about missing choices.
        Confirm play style (character, tabletop or ensemble), player control (manual or Copilot) and whether the preset can search the Web and fetch pages (search_enabled). Use choices the user has already made. If they ask you to create and finish with those choices and delegate any remaining details, proceed without another confirmation.
        In ensemble mode, put individual personalities in ensemble.agents[].prompt. If the user requests shared ChatAgent instructions, edit templates/chat.library using the role-template example in "Edit and complete". Before writing setup_status, verify the saved instructions, assignment and diagnostic for each requested role. Leave other roles' template assignments unchanged.
        """;

    public static JsonObject SetExperience(JsonObject config, JsonObject arguments, Func<bool> hasConversations)
    {
        var mode = arguments.GetString("mode");
        if (mode is not ("character" or "ensemble" or "tabletop"))
            throw new ArgumentException("Choose character, ensemble, or tabletop.");
        var mayChoose = config.GetString("setup_status") == "draft" && !config.ContainsKey("chat_mode") && !hasConversations();
        if (!mayChoose && (mode == "ensemble") != (config.GetString("chat_mode") == "ensemble"))
            throw new InvalidOperationException("An ensemble preset and a regular preset are separate. Create a new preset to use the other format.");
        if (arguments["search_enabled"] is not JsonValue search || !search.TryGetValue<bool>(out var searchEnabled))
            throw new ArgumentException("Set search_enabled to the user's choice.");
        if (mode == "ensemble")
        {
            if (arguments.ContainsKey("private_chat_group"))
                throw new ArgumentException("Put private_chat_group inside ensemble.");
            var proposed = (JsonObject)arguments.GetObject("ensemble").DeepClone();
            if (proposed["groups"] is not JsonArray) throw new ArgumentException("Declare the ensemble groups and assign each chat to one.");
            var existing = config.GetObject("ensemble");
            foreach (var key in new[] { "player", "private_chat_group", "loading_messages", "direct_messages_in_story" })
                if (!proposed.ContainsKey(key) && existing.TryGetPropertyValue(key, out var saved)) proposed[key] = JsonValues.Clone(saved);
            if (existing.Count == 0 && !proposed.ContainsKey("private_chat_group") && !proposed.ContainsKey("direct_messages_in_story"))
                proposed["private_chat_group"] = null;
            config["ensemble"] = EnsembleDefinition(proposed, assignDraftIds: mayChoose && existing.Count == 0);
        }
        config["chat_mode"] = mode;
        config["search_enabled"] = searchEnabled;
        var result = new JsonObject { ["staged"] = true, ["mode"] = mode, ["search_enabled"] = searchEnabled };
        if (mode == "ensemble") result["chats"] = new JsonArray(config.GetObject("ensemble").GetArray("chats")
            .Select(chat => (JsonNode?)new JsonObject { ["id"] = chat.GetString("id"), ["name"] = chat.GetString("name") }).ToArray());
        return result;
    }

    internal static void RequireSetupChoices(JsonObject config)
    {
        if (config.GetString("setup_status") != "draft" || !config.ContainsKey("chat_mode") ||
            !config.ContainsKey("search_enabled"))
            throw new InvalidOperationException("Confirm the experience and search choice in preset.library first.");
        if (config.GetString("chat_mode") == "ensemble" && config.GetObject("ensemble")["loading_messages"] is not JsonArray)
            throw new InvalidOperationException("Set ensemble.loading_messages in preset.library before finishing the ensemble preset.");
    }

    public static JsonObject EnsembleDefinition(JsonObject input, bool assignDraftIds = false)
    {
        var agents = input.GetArray("agents");
        var chats = input["chats"] is JsonArray configured ? configured : input.GetArray("rooms");
        if (agents.Count is < 2 or > 24 || chats.Count == 0)
            throw new ArgumentException("An ensemble needs 2–24 agents and at least one chat.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var agent in agents)
        {
            var id = Id(agent.GetString("id"));
            Name(agent.GetString("name"));
            if (!ids.Add(id)) throw new ArgumentException("Agent IDs must be unique.");
            if (agent.GetString("prompt").Length > 8000) throw new ArgumentException("Agent instructions exceed 8,000 characters.");
        }
        JsonObject? playerDefinition = null;
        if (input.ContainsKey("player"))
        {
            if (input["player"] is not JsonObject player) throw new ArgumentException("Define the player's character in ensemble.player.");
            var id = Id(player.GetString("id"));
            if (id is "EnvAgent" or "ChatAgent" or "CopilotAgent" || !ids.Add(id))
                throw new ArgumentException("Keep the player's ID in ensemble.player and give each character in ensemble.agents a different ID.");
            playerDefinition = new JsonObject
                { ["id"] = id, ["name"] = Name(player.GetString("name")), ["prompt"] = ReadPrompt(player, "ensemble.player.prompt") };
        }
        var channels = new HashSet<string>(StringComparer.Ordinal);
        var draftAliases = new HashSet<string>(StringComparer.Ordinal);
        var groups = EnsembleGroups(input);
        var groupIds = groups.Select(group => group.GetString("id")).ToHashSet(StringComparer.Ordinal);
        var definitions = new JsonArray();
        foreach (var chat in chats)
        {
            Name(chat.GetString("name"));
            var members = chat.GetArray("members").Select(item => JsonValues.GetText(item)).ToArray();
            if (members.Length == 0 || members.Distinct(StringComparer.Ordinal).Count() != members.Length || members.Any(member => !ids.Contains(member)))
                throw new ArgumentException("Each chat needs one or more unique known agent IDs.");
            var id = ChatId(chat, assignDraftIds, draftAliases);
            if (!channels.Add(id)) throw new ArgumentException("Chat IDs must be unique.");
            var group = chat.GetString("group", input["groups"] is null ? EnsembleConversation.DefaultGroup : "");
            if (!groupIds.Contains(group)) throw new ArgumentException("Each chat must reference a declared group ID.");
            definitions.AddNode(new JsonObject { ["id"] = id, ["name"] = chat.GetString("name"), ["group"] = group,
                ["members"] = chat.GetArray("members").DeepClone() });
        }
        var ensemble = new JsonObject { ["agents"] = agents.DeepClone(), ["groups"] = groups, ["chats"] = definitions };
        if (playerDefinition is not null) ensemble["player"] = playerDefinition;
        if (input.ContainsKey("private_chat_group"))
        {
            ensemble["private_chat_group"] = input["private_chat_group"] switch
            {
                null => null,
                JsonObject group => new JsonObject
                    { ["name"] = Name(group.GetString("name")), ["prompt"] = ReadPrompt(group, "ensemble.private_chat_group.prompt", required: true) },
                _ => throw new ArgumentException("Set ensemble.private_chat_group to {name,prompt} or pass null to disable it.")
            };
        }
        else if (input.ContainsKey("direct_messages_in_story"))
        {
            if (input["direct_messages_in_story"] is not JsonValue privateMode || !privateMode.TryGetValue<bool>(out var inStory))
                throw new ArgumentException("Set direct_messages_in_story to true or false.");
            ensemble["direct_messages_in_story"] = inStory;
        }
        if (input.ContainsKey("loading_messages"))
        {
            if (input["loading_messages"] is not JsonArray messages || messages.Count > 8)
                throw new ArgumentException("Provide up to eight loading messages.");
            var lines = messages.Select(message => JsonValues.GetText(message).Trim()).ToArray();
            if (lines.Any(line => line.Length is < 1 or > 120 || line.Any(char.IsControl)) ||
                lines.Distinct(StringComparer.Ordinal).Count() != lines.Length)
                throw new ArgumentException("Loading messages must be distinct single lines of up to 120 characters.");
            ensemble["loading_messages"] = new JsonArray(lines.Select(line => (JsonNode?)JsonValue.Create(line)).ToArray());
        }
        return ensemble;
    }

    private static string ChatId(JsonNode? chat, bool assignDraftIds, HashSet<string> draftAliases)
    {
        if (chat is not JsonObject definition || !definition.TryGetPropertyValue("id", out var supplied)) return WorkspaceIds.New();
        if (supplied is not JsonValue value || !value.TryGetValue<string>(out var id))
            throw ToolArguments.Invalid("ensemble.chats[].id", "a chat UUID string");
        if (id.Length == 0) return WorkspaceIds.New();
        if (WorkspaceIds.IsValid(id)) return id;
        if (!assignDraftIds)
            throw new ArgumentException("Use the existing chat's lowercase UUID from preset.library, or omit ensemble.chats[].id for a new chat.");
        if (Guid.TryParseExact(id, "D", out var uuid) && uuid != Guid.Empty) return uuid.ToString("D");
        if (!draftAliases.Add(Id(id))) throw new ArgumentException("Draft chat identifiers must be unique. Omit id to let MiniRP assign a UUID.");
        return WorkspaceIds.New();
    }

    private static JsonArray EnsembleGroups(JsonObject input)
    {
        if (input["groups"] is null) return new(EnsembleConversation.LegacyGroup());
        if (input["groups"] is not JsonArray { Count: > 0 } groups)
            throw new ArgumentException("Declare at least one chat group.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new JsonArray();
        foreach (var group in groups)
        {
            var id = Id(group.GetString("id"));
            if (!ids.Add(id)) throw new ArgumentException("Group IDs must be unique.");
            if (group?["singleThreaded"] is not JsonValue value || !value.TryGetValue<bool>(out var singleThreaded))
                throw new ArgumentException("Specify singleThreaded for each chat group.");
            result.AddNode(new JsonObject { ["id"] = id, ["name"] = Name(group.GetString("name")), ["singleThreaded"] = singleThreaded,
                ["prompt"] = ReadPrompt(group, "ensemble.groups[].prompt") });
        }
        return result;
    }

    private static string ReadPrompt(JsonNode? item, string field, bool required = false)
    {
        var prompt = item.GetString("prompt").Trim();
        if (required && prompt.Length == 0)
            throw new ArgumentException($"Set {field} to explain how the character debugging channel works.");
        if (prompt.Length > 8000) throw new ArgumentException($"Keep {field} to at most 8,000 characters.");
        return prompt;
    }

    public static string Id(string value) => value.Length <= 48 ? Workspace.Safe(value) : throw new ArgumentException("ID exceeds 48 characters.");
    public static string Name(string value) => value.Trim() is { Length: > 0 and <= 120 } name && !name.Any(char.IsControl) ?
        name : throw new ArgumentException("Provide a single-line name of up to 120 characters.");

    public static string ChatGuidance(string mode, bool configuredTabletopRole) => mode switch
    {
        "character" => "If the preset defines a character, speak from their perspective and keep the wider world consistent.",
        "ensemble" => "Stay in your character's perspective. Read activity from scenes you belong to and decide for yourself whether, where, and when you have something to say. Use the chat skill for visible messages. Respect who is present and what your character could know.",
        "tabletop" when configuredTabletopRole => "Follow the tabletop role and responsibilities assigned in your preset. Leave the player's decisions to the user. Coordinate with EnvAgent using sendMessage when needed.",
        "tabletop" => "Act as the tabletop game master. Set scenes, interpret the rules, explain consequences, and leave player decisions to the user. When the rules require a roll, use an available rules plugin or ask the user for the result.",
        _ => "",
    };

    public static string SearchGuidance(string mode) => mode switch
    {
        "ensemble" => "Serve the requesting character's perspective. Filter evidence by what the character can discover, and respect private information in other chats.",
        "tabletop" => "Help the game master find relevant rules and setting material. Distinguish actual rules, optional variants and claims made inside the game.",
        _ => "Respect the lead character's perspective, established facts, and what they could plausibly discover.",
    };
}
