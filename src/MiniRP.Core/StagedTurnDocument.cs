using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class StagedTurnDocument
{
    private readonly JsonObject initial;
    public JsonObject Edited { get; }

    public StagedTurnDocument(JsonObject current, InteractiveRun? interaction)
    {
        var checkpoint = interaction?.ReadStage();
        initial = checkpoint?["initial"] as JsonObject ?? current;
        Edited = (JsonObject)(checkpoint?["staged"] as JsonObject ?? initial).DeepClone();
        if (interaction is not null)
            interaction.CaptureStage = () => new() { ["initial"] = initial.DeepClone(), ["staged"] = Edited.DeepClone() };
    }

    public bool Changed => !JsonNode.DeepEquals(initial, Edited);

    public JsonObject MergeInto(JsonObject current) => InteractiveRun.Merge(current, initial, Edited);
}
