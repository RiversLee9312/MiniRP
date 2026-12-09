using System.Text.Json.Nodes;

namespace MiniRP.Core;

// A resumed turn replaces the assistant span after the original accepted input.
internal sealed class TurnTranscript
{
    private readonly JsonArray blocks;
    private readonly object gate;

    public int Start { get; private set; }

    public TurnTranscript(JsonArray blocks, object gate)
    {
        this.blocks = blocks;
        this.gate = gate;
        lock (gate) Start = blocks.Count;
    }

    public bool FindAcceptedInput(string id)
    {
        lock (gate)
        {
            var existing = blocks.OfType<JsonObject>().FirstOrDefault(row => row.GetString("id") == id);
            if (existing is null) return false;
            Start = blocks.IndexOf(existing);
            return true;
        }
    }
}
