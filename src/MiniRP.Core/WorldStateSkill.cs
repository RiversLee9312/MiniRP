using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class WorldStateSkill(Workspace world,
    Func<string, bool, CancellationToken, Task<JsonNode?>>? updateTitle)
{
    public AgentSkill Create() =>
        new("world-state", "Inspect and edit the current world state.", Definitions(), Apply, Required: true) { Behavior = static _ => new(SessionState: true), DataLibrary = DataLibrary };

    private JsonArray Definitions()
    {
        return new JsonArray();
    }

    private Task<JsonNode?> Apply(string name, JsonObject args, CancellationToken token)
    {
        lock (world.RoomGate)
        {
            token.ThrowIfCancellationRequested();
            throw new ArgumentException("Unknown world action.");
        }
    }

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
