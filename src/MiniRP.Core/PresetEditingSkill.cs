using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class PresetEditingSkill(Workspace world, AgentSession session, PluginRuntime? plugins, JsonObject config)
{
    private static readonly HashSet<string> Editable = ["name", "subtitle", "sim_date", "phase", "world.summary", "chat_agent.system_prompt", "chat_agent.greeting_system_message", "search_agent.system_prompt", "env_agent.system_prompt", "preset_agent.system_prompt", "fetch_agent.system_prompt", "title_agent.system_prompt", "search_editor.relevance", "search_editor.scope", "search_editor.credibility", "search_editor.add_guidance", "page_editor.guidance", "page_generator.guidance", "stage.guidance", "search_editor.max_results", "search_editor.max_visible", "search_editor.max_added"];

    public AgentSkill Create(bool setupPending) =>
        new("preset-editing", "Inspect and edit the staged preset.", Definitions(setupPending), Apply, Required: true)
        { UsesSessionState = true };

    private static JsonArray Definitions(bool setupPending)
    {
        var tools = new JsonArray(Tools.Define("inspect_preset", "Inspect current staged preset."), Tools.Define("set_value", "Set one supported dot path, including name, chat_agent.greeting_system_message and agentic_search (true or false). An empty greeting disables the opening message.", new()
        {
            ["path"] = Tools.String(),
            ["value"] = Tools.String()
        }, "path", "value"), Tools.Define("append_item", "Append a world.rules item. Use the library skill for setting facts and detailed rules.", new()
        {
            ["path"] = Tools.String(),
            ["value"] = Tools.String()
        }, "path", "value"), Tools.Define("remove_item", "Remove a world.rules item by zero-based index. Use the library skill to edit knowledge entries.", new()
        {
            ["path"] = Tools.String(),
            ["index"] = Tools.Integer()
        }, "path", "index"));
        tools.AddNode(ExperienceDefinition());
        tools.AddNode(Tools.Define("list_chat_backgrounds", "List image, GIF and video Asset URLs declared by installed plugins belonging to this preset."));
        tools.AddNode(Tools.Define("set_character_avatar", "Set an ensemble character's avatar, including the player character. Use a PNG, JPEG or WebP image Asset URL from this session, up to 4 MiB. Pass an empty avatar_url to remove it.", new()
        {
            ["character"] = Tools.String(), ["avatar_url"] = Tools.String()
        }, "character", "avatar_url"));
        tools.AddNode(Tools.Define("configure_copilot", "Enable automatic play for the player character in this preset. Supply the player's role and knowledge in player_prompt. Copilot asks the player before decisions that change the story's direction.", new()
        {
            ["enabled"] = Tools.Boolean(), ["player_prompt"] = Tools.String()
        }, "enabled"));
        tools.AddNode(Tools.Define("configure_env_chat", "Set EnvAgent's display identity for visible chat posts. It may be a game master, narrator, or status announcer. Set identity to an empty string to disable posting.", new()
        {
            ["identity"] = Tools.String()
        }, "identity"));
        tools.AddNode(Tools.Define("configure_date", "Choose the calendar source for this preset. Real follows the device's local date. Plugin lets a plugin advance each room's date. Optionally set initial_date for new plugin-managed rooms in YYYY-MM-DD format.", new()
        {
            ["mode"] = WorldCalendar.ModeSchema(), ["initial_date"] = Tools.String(),
        }, "mode"));
        tools.AddNode(Tools.Define("configure_chat_appearance", "Change the preset's chat and home appearance. Use a URL from list_chat_backgrounds. Set background_url to an empty string to remove it. Chat background blur defaults to true. Set theme_color to #RRGGBB or an empty string to use the background color. Omit fields you want to keep.", new()
        {
            ["background_url"] = Tools.String(), ["background_blur"] = Tools.Boolean(), ["theme_color"] = Tools.String(),
        }));
        if (setupPending)
            tools.AddNode(Tools.Define("finish_preset_setup", "Complete setup after the user confirms the experience and search choice. For ensemble presets, set ensemble.loading_messages with configure_experience before finishing."));
        return tools;
    }

    private static JsonObject ExperienceDefinition() =>
        Tools.Define("configure_experience", "Set the agreed mode and delegated search. Put the player character in ensemble.player and the supporting cast in ensemble.agents. Supply ensemble.groups, ensemble.chats and loading_messages in the user's language. Use ensemble.private_chat_group {name,prompt} for character debugging and explain the out-of-character system messages. Pass null to disable it or omit it to keep the existing choice. Leave out the retired direct_messages_in_story flag when copying an older definition. The app assigns chat UUIDs when omitted.", new()
        {
            ["mode"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("character", "ensemble", "tabletop") },
            ["agentic_search"] = Tools.Boolean(),
            ["ensemble"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = true,
                ["properties"] = new JsonObject {
                    ["loading_messages"] = new JsonObject { ["type"] = "array", ["maxItems"] = 8,
                        ["items"] = new JsonObject { ["type"] = "string", ["minLength"] = 1, ["maxLength"] = 120 },
                        ["description"] = "Three to six short, distinct, spoiler-free scenes from the preset shown during room loading. Use an empty list only if the user wants no captions." },
                    ["player"] = new JsonObject { ["type"] = "object",
                        ["description"] = "The same player identity for manual play and Copilot. Reserve its ID for the player.",
                        ["properties"] = new JsonObject { ["id"] = Tools.String(), ["name"] = Tools.String(), ["prompt"] = Tools.String() },
                        ["required"] = new JsonArray("id", "name") },
                    ["agents"] = new JsonObject { ["type"] = "array", ["minItems"] = 2, ["maxItems"] = 24,
                        ["items"] = new JsonObject { ["type"] = "object",
                            ["properties"] = new JsonObject { ["id"] = Tools.String(), ["name"] = Tools.String(), ["prompt"] = Tools.String() },
                            ["required"] = new JsonArray("id", "name") } },
                    ["chats"] = new JsonObject { ["type"] = "array", ["minItems"] = 1,
                        ["items"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject
                            { ["id"] = Tools.String("Existing chat ID from inspect_preset. Omit for a new chat; the tool returns the assigned UUID."),
                                ["name"] = Tools.String(), ["group"] = Tools.String(),
                                ["members"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["uniqueItems"] = true, ["items"] = Tools.String(),
                                    ["description"] = "Supporting cast IDs. The room manages the player's membership and presence." } },
                            ["required"] = new JsonArray("name", "group", "members") } },
                    ["private_chat_group"] = new JsonObject { ["type"] = new JsonArray("object", "null"),
                        ["properties"] = new JsonObject { ["name"] = Tools.String(), ["prompt"] = Tools.String() },
                        ["required"] = new JsonArray("name", "prompt") },
                    ["groups"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object",
                        ["properties"] = new JsonObject { ["id"] = Tools.String(), ["name"] = Tools.String(), ["singleThreaded"] = Tools.Boolean(), ["prompt"] = Tools.String() },
                        ["required"] = new JsonArray("id", "name", "singleThreaded") } } } }
        }, "mode", "agentic_search");

    private Task<JsonNode?> Apply(string name, JsonObject args, CancellationToken token)
    {
        if (name == "set_character_avatar") return SetAvatar(args, token);
        return Task.FromResult<JsonNode?>(name switch
        {
            "configure_experience" => PresetDesign.SetExperience(config, args, () => world.ChatEntries(world.PresetId).Any()),
            "list_chat_backgrounds" => plugins?.PresetBackgroundAssets(world.PresetId) ?? new JsonArray(),
            "configure_copilot" => ConfigureCopilot(args),
            "configure_env_chat" => ConfigureEnvironment(args),
            "configure_date" => ConfigureDate(args),
            "configure_chat_appearance" => ConfigureAppearance(args),
            "finish_preset_setup" => FinishSetup(),
            "inspect_preset" => config.DeepClone(),
            _ => EditValue(name, args)
        });
    }

    private JsonObject ConfigureCopilot(JsonObject a)
    {
        if (a["enabled"] is not JsonValue value || !value.TryGetValue<bool>(out var enabled))
            throw new ArgumentException("Set enabled to true or false.");
        var copilot = (JsonObject)config.GetObject("copilot").DeepClone();
        if (a.ContainsKey("player_prompt"))
        {
            var prompt = a.GetString("player_prompt");
            if (prompt.Length > 16000) throw new ArgumentException("Use player instructions of up to 16,000 characters.");
            copilot["player_prompt"] = prompt;
        }
        copilot["enabled"] = enabled;
        config["copilot"] = copilot;
        return new JsonObject { ["staged"] = true, ["enabled"] = enabled };
    }

    private JsonObject ConfigureEnvironment(JsonObject a)
    {
        if (a["identity"] is not JsonValue value || !value.TryGetValue<string>(out var identity))
            throw new ArgumentException("Provide a display name or an empty string.");
        var env = config.GetObject("env_agent");
        if (identity.Trim().Length == 0) env.Remove("chat_identity");
        else env["chat_identity"] = PresetDesign.Name(identity);
        if (env.Parent is null) config["env_agent"] = env;
        return new JsonObject { ["staged"] = true, ["identity"] = env.GetString("chat_identity") };
    }

    private JsonObject ConfigureDate(JsonObject a)
    {
        var mode = a.GetString("mode");
        var initial = a.ContainsKey("initial_date") ? WorldCalendar.RequireDate(a.GetString("initial_date")) : (DateOnly?)null;
        WorldCalendar.Configure(config, mode, WorldCalendar.Today);
        if (initial is { } date) config["sim_date"] = WorldCalendar.Render(date);
        return new JsonObject { ["staged"] = true, ["mode"] = mode };
    }

    private JsonObject FinishSetup()
    {
        PresetDesign.RequireSetupChoices(config);
        config["setup_status"] = "complete";
        return new JsonObject { ["completed"] = true };
    }

    private JsonObject EditValue(string name, JsonObject a)
    {
        var path = a.GetString("path");
        var bits = path.Split('.');
        JsonObject target = config;
        if (name == "set_value" && path != "agentic_search" && !Editable.Contains(path))
        {
            throw new ArgumentException("unsupported path");
        }

        if (name is "append_item" or "remove_item" && path is not ("canon" or "world.rules"))
        {
            throw new ArgumentException("unsupported list");
        }

        foreach (var bit in bits[..^1])
        {
            if (target[bit] is null)
            {
                target[bit] = new JsonObject();
            }

            target = target[bit]!.AsObject();
        }
        var key = bits[^1];
        if (name == "set_value")
        {
            if (path == "sim_date") _ = WorldCalendar.RequireDate(a.GetString("value"));

            if (path == "agentic_search")
            {
                target[key] = bool.Parse(a.GetString("value"));
            }
            else if (key.StartsWith("max_", StringComparison.Ordinal))
            {
                target[key] = int.Parse(a.GetString("value"));
            }
            else
            {
                var value = a.GetString("value");
                if ((key is "system_prompt" or "greeting_system_message") && value.Length > 16000)
                    throw new ArgumentException("A system prompt or greeting can contain up to 16,000 characters.");
                if (path == "name")
                {
                    value = value.Trim();
                    if (value.Length is 0 or > 140 || value.Any(char.IsControl))
                        throw new ArgumentException("Provide a single-line name of up to 140 characters.");
                }
                target[key] = value;
            }
        }
        else if (name == "append_item")
        {
            if (target[key] is null)
            {
                target[key] = new JsonArray();
            }

            var list = target[key]!.AsArray();
            if (a.GetString("value").Length == 0 || list.Any(n => JsonValues.GetText(n) == a.GetString("value")))
            {
                throw new ArgumentException("empty or duplicate item");
            }

            list.AddNode(a.GetString("value"));
        }
        else if (name == "remove_item")
        {
            target[key]!.AsArray().RemoveAt(a.GetInt32("index", -1));
        }
        else
        {
            throw new ArgumentException("unknown tool");
        }

        return new JsonObject { ["staged"] = true };
    }

    private async Task<JsonNode?> SetAvatar(JsonObject args, CancellationToken token)
    {
        if (args["avatar_url"] is not JsonValue value || !value.TryGetValue<string>(out var url))
            throw new ArgumentException("Provide an image Asset URL or an empty string.");
        return await PresetAvatars.Set(world, config, args.GetString("character"), url,
            source => (session.Assets ?? throw new InvalidOperationException("Preset assets are unavailable.")).Open(source, new()), token);
    }

    private JsonObject ConfigureAppearance(JsonObject args)
    {
        var appearance = (JsonObject)config.GetObject("appearance").DeepClone();
        if (args.ContainsKey("background_url"))
        {
            if (args["background_url"] is not JsonValue value || !value.TryGetValue<string>(out var url))
                throw new ArgumentException("Provide an Asset URL or an empty string.");
            if (url.Length == 0) appearance.Remove("background_url");
            else
            {
                (plugins ?? throw new InvalidOperationException("Preset assets are unavailable.")).RequirePresetBackground(url, world.PresetId);
                appearance["background_url"] = url;
            }
        }
        if (args.ContainsKey("background_blur"))
        {
            if (args["background_blur"] is not JsonValue value || !value.TryGetValue<bool>(out var blur))
                throw new ArgumentException("background_blur must be true or false.");
            appearance["background_blur"] = blur;
        }
        if (args.ContainsKey("theme_color"))
        {
            if (args["theme_color"] is not JsonValue value || !value.TryGetValue<string>(out var color) ||
                color.Length > 0 && (color.Length != 7 || color[0] != '#' || !color[1..].All(char.IsAsciiHexDigit)))
                throw new ArgumentException("Provide a #RRGGBB theme color or an empty string.");
            if (color.Length == 0) appearance.Remove("theme_color");
            else appearance["theme_color"] = color.ToUpperInvariant();
        }
        config["appearance"] = appearance;
        return (JsonObject)appearance.DeepClone();
    }
}
