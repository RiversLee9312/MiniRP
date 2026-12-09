using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class WorldStateSkill(Workspace world, JsonObject state, bool legacyFacts,
    Func<string, bool, CancellationToken, Task<JsonNode?>>? updateTitle)
{
    public AgentSkill Create() =>
        new("world-state", "Inspect and edit the staged world state.", Definitions(), Apply, Required: true) { UsesSessionState = true };

    private JsonArray Definitions()
    {
        var tools = new JsonArray(
            Tools.Define("inspect_world", "Inspect the phase and room calendar. Look up established facts with search_library."),
            Tools.Define("set_phase", "Set current world state.", new()
            {
                ["phase"] = Tools.String()
            }, "phase"),
            Tools.Define("set_date", "Manually set the room date when explicitly requested. Use YYYY-MM-DD. In real date mode this override lasts until the next local day.", new()
            {
                ["date"] = Tools.String()
            }, "date"));
        if (updateTitle is not null)
            tools.AddNode(Tools.Define("set_room_title",
                "Set the current room's concise display title in the user's language. Set replace_manual only when the user explicitly asks to rename or regenerate a manually chosen title.",
                new() { ["title"] = Tools.String(), ["replace_manual"] = Tools.Boolean() }, "title"));
        if (legacyFacts)
            foreach (var tool in RoomFacts.CompatibilityTools()) tools.AddNode(tool);
        if (!world.AgenticSearch)
        {
            tools.AddNode(Tools.Define("set_chat_search_guidance", "Replace session-local ChatAgent search guidance for this world. Use an empty string to clear it.", new()
            {
                ["guidance"] = Tools.String()
            }, "guidance"));
        }
        return tools;
    }

    private Task<JsonNode?> Apply(string name, JsonObject args, CancellationToken token)
    {
        if (name == "set_room_title" && updateTitle is not null)
            return updateTitle(Required(args, "title"), args.GetBoolean("replace_manual"), token);
        return Task.FromResult<JsonNode?>(name switch
        {
            "inspect_world" => Inspect(),
            "set_chat_search_guidance" when !world.AgenticSearch => Set("chat_search_guidance", args.GetString("guidance")),
            "add_fact" or "replace_fact" or "remove_fact" when legacyFacts => EditFact(name, args),
            "set_phase" => Set("phase", Required(args, "phase")),
            "set_date" => SetDate(args),
            _ => throw new ArgumentException("unknown tool")
        });
    }

    private JsonObject Inspect() => new()
    {
        ["phase"] = state.GetString("phase"),
        ["sim_date"] = WorldCalendar.Render(WorldCalendar.Date(world.Config, state, WorldCalendar.Today)),
        ["date_mode"] = WorldCalendar.Mode(world.Config),
        ["title"] = world.Chat.GetString("name"),
        ["facts_library"] = RoomFacts.Library
    };

    private JsonObject Set(string key, string value)
    {
        state[key] = value;
        return new() { ["staged"] = true };
    }

    private JsonObject SetDate(JsonObject args)
    {
        var date = WorldCalendar.RequireDate(args.GetString("date"));
        WorldCalendar.Set(world.Config, state, date, WorldCalendar.Today);
        return new() { ["staged"] = true, ["date"] = WorldCalendar.Render(date) };
    }

    private JsonNode? EditFact(string name, JsonObject args)
    {
        if (!PluginRuntime.CanUseCoreLibrary(RoomFacts.Key, "env", write: true))
            throw new UnauthorizedAccessException("World facts are read-only for this Agent.");
        return new RoomFacts(state).LegacyEdit(name, args);
    }

    private static string Required(JsonObject args, string key) =>
        args.GetString(key) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException(key + " required");
}
