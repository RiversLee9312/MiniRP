using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorldStateSkill(Workspace world,
    Func<string, bool, CancellationToken, Task<JsonNode?>>? updateTitle, bool titleOnly = false)
{
    public AgentSkill Create() =>
        new("WorldState", titleOnly ? "Read and update the current room title." : "Inspect and edit the current world state.", new(),
            (_, _, _) => throw new InvalidOperationException(), Required: true) { DataLibrary = DataLibrary };

    private JsonObject Inspect(JsonObject state) => new()
    {
        ["phase"] = state.GetString("phase"),
        ["sim_date"] = WorldCalendar.Render(WorldCalendar.Date(world.Config, state, WorldCalendar.Today)),
        ["date_mode"] = WorldCalendar.Mode(world.Config),
        ["title"] = world.Chat.GetString("name")
    };

    private JsonObject SetDate(JsonObject state, JsonObject args)
    {
        var date = WorldCalendar.RequireDate(args.GetString("date"));
        WorldCalendar.Set(world.Config, state, date, WorldCalendar.Today);
        return new() { ["committed"] = true, ["date"] = WorldCalendar.Render(date) };
    }

    private static string Required(JsonObject args, string key) =>
        args.GetString(key) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException(key + " required");
}
