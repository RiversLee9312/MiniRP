using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class Engine
{
    private void ReadCopilotHistory(JsonObject command)
    {
        RequireActiveChat(command);
        RequirePreset(command);
        var player = Volatile.Read(ref copilot) ?? throw new InvalidOperationException("Copilot is unavailable.");
        player.ReadHistory(command);
    }

    private sealed partial class RoomCopilot
    {
        public void ReadHistory(JsonObject command)
        {
            lock (world.RoomGate)
            {
                if (closed || command.GetString("chat") != Room)
                    throw new InvalidOperationException("The active Copilot room has changed.");
                engine.events.Enqueue(history.ReadPage(command, engine.pluginCommands.LocaleFor(command), working));
            }
        }
    }
}
