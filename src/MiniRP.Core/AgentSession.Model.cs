using System.Text.Json.Nodes;

namespace MiniRP.Core;

public sealed partial class AgentSession
{
    private async Task<JsonObject> Complete(ModelClient model, JsonArray messages, AgentSkill.Turn? skills,
        Action<string, string> delta, ModelRequestMetrics metrics, CancellationToken ct, bool requireComplete)
    {
        var provider = model.SelectedProvider;
        if (provider.Url.Length == 0 || provider.Model.Length == 0)
        {
            throw new InvalidOperationException("Configure a provider and model first.");
        }

        var request = model.Request(provider, messages, skills, openCodeSession.Value);
        Func<IOException>? incompleteCheckpoint = requireComplete ? IncompleteCheckpoint : null;
        metrics.Dispatch();
        if (provider.Protocol == "responses")
            return await CompleteResponses(model.Port, request, delta, metrics, ct, incompleteCheckpoint);

        var stream = new ChatCompletionStream(provider.Protocol, delta, incompleteCheckpoint);
        try
        {
            await foreach (var data in ModelEvents.Read(model.Port, request, provider.Protocol == "ollama", ct))
                stream.Read(data);
            return stream.Finish();
        }
        finally
        {
            metrics.EndRequest();
            metrics.Usage = stream.Usage;
        }
    }

    private static async Task<JsonObject> CompleteResponses(HostPort port, JsonObject request, Action<string, string> delta,
        ModelRequestMetrics metrics, CancellationToken ct, Func<IOException>? incompleteCheckpoint)
    {
        var stream = new ResponsesProtocol(delta, incompleteCheckpoint);
        try
        {
            await foreach (var item in ModelEvents.Read(port, request, false, ct))
                stream.Read(item);
            return stream.Finish();
        }
        finally
        {
            metrics.EndRequest();
            metrics.Usage = stream.Usage;
        }
    }

    private static IOException IncompleteCheckpoint() =>
        new("The model did not finish generating the context checkpoint; original history is retained.");
}
