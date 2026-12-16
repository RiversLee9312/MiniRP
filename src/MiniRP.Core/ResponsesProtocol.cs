using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Streams OpenAI Responses and preserves encrypted reasoning for stateless replay.</summary>
internal sealed class ResponsesProtocol(Action<string, string> delta, Func<IOException>? incompleteCheckpoint)
{
    private readonly ResponsesText text = new(delta, incompleteCheckpoint);
    private readonly SortedDictionary<int, JsonObject> calls = new();
    private readonly Dictionary<int, JsonObject> pendingCalls = new();
    private readonly SortedDictionary<int, JsonObject> output = new();
    public string? FinishReason { get; private set; }
    public ModelUsage Usage { get; private set; }
    private bool awaitingCompletion;

    public void Read(JsonObject item)
    {
        var type = item.GetString("type");
        var response = item["response"] as JsonObject ?? item;
        if (response.ContainsKey("usage")) Usage = Usage.Observe("responses", response);
        var index = item.GetInt32("output_index");
        var block = item["item"] as JsonObject;
        switch (type)
        {
            case "error":
                throw new IOException(item.GetString("message", item.GetObject("error").GetString("message", "The model response failed.")));
            case "response.failed":
                FinishReason = "failed";
                throw new IOException(item.GetObject("response").GetObject("error").GetString("message", "The model response failed."));
            case "response.created":
            case "response.in_progress":
                awaitingCompletion = true;
                break;
            case "response.output_item.added" when block.GetString("type") == "function_call":
                pendingCalls[index] = block!;
                break;
            case "response.function_call_arguments.done":
                if (pendingCalls.TryGetValue(index, out var call) && item["arguments"] is JsonValue arguments)
                {
                    call["arguments"] = arguments.DeepClone();
                    call["status"] = "completed";
                    CompleteItem(call, index);
                }
                break;
            case "response.output_item.done":
                CompleteItem(block ?? new(), index);
                break;
            case "response.completed":
                CompleteResponse(item.GetObject("response"));
                break;
            case "response.incomplete":
                throw IncompleteResponse(item.GetObject("response"));
            default: text.Read(type, index, item); break;
        }
        // Some compatible providers ignore stream=true and return a complete response.
        if (type == "response" || item.GetString("object") == "response") CompleteResponse(item);
        else if (item["error"] is not null) throw new IOException(item.GetObject("error").GetString("message", "The model response failed."));
    }

    private void CompleteItem(JsonObject item, int index)
    {
        output[index] = (JsonObject)item.DeepClone();
        if (item.GetString("type") == "function_call")
        {
            if (item.GetString("status") == "incomplete") throw new IOException("The model did not finish the function call.");
            pendingCalls.Remove(index);
            calls[index] = FunctionCall(item);
        }
        text.Replay(item, index);
    }

    private void CompleteResponse(JsonObject response)
    {
        var status = response.GetString("status");
        FinishReason = response["error"] is not null ? "failed" : status;
        if (response["error"] is not null || status == "failed")
            throw new IOException(response.GetObject("error").GetString("message", "The model response failed."));
        if (status == "incomplete") throw IncompleteResponse(response);
        if (status is "queued" or "in_progress" or "cancelled")
            throw new IOException("The model response did not finish.");
        awaitingCompletion = false;
        var position = 0;
        foreach (var completed in response.GetArray("output").OfType<JsonObject>())
            CompleteItem(completed, position++);
    }

    private IOException IncompleteResponse(JsonObject response)
    {
        FinishReason = response.GetObject("incomplete_details").GetString("reason", "incomplete");
        return incompleteCheckpoint?.Invoke() ?? new IOException("The model response was incomplete: " + FinishReason);
    }

    public JsonObject Finish()
    {
        if (awaitingCompletion || pendingCalls.Count > 0)
            throw new ModelEvents.Interrupted(new HostPort.HttpTransportError("The Responses stream ended before completion."), responseStarted: true);
        var result = new JsonObject { ["role"] = "assistant", ["content"] = text.Content };
        if (text.Reasoning is { Length: > 0 } reasoning) result["reasoning_content"] = reasoning;

        if (calls.Count > 0)
        {
            var array = new JsonArray(); foreach (var call in calls.Values)
            {
                array.AddNode(call);
            }

            result["tool_calls"] = array;
        }
        if (output.Count > 0)
        {
            var array = new JsonArray(); foreach (var block in output.Values)
            {
                array.AddNode(block);
            }

            result["response_items"] = array;
        }
        return result;
    }

    private static JsonObject FunctionCall(JsonObject item) => new()
    {
        ["id"] = item.GetString("call_id"),
        ["type"] = "function",
        ["function"] = new JsonObject { ["name"] = item.GetString("name"), ["arguments"] = item.GetString("arguments") }
    };
}
