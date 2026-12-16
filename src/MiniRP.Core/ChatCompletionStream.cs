using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class ChatCompletionStream(string protocol, Action<string, string> delta, Func<IOException>? incompleteCheckpoint)
{
    private readonly StringBuilder content = new();
    private readonly StringBuilder reasoning = new();
    private readonly SortedDictionary<int, JsonObject> calls = new();
    private readonly SortedDictionary<int, JsonObject> thinkingBlocks = new();
    private readonly JsonArray geminiParts = new();
    public string? FinishReason { get; private set; }
    public ModelUsage Usage { get; private set; }

    public void Read(JsonObject data)
    {
        Usage = Usage.Observe(protocol, data);
        if (data["error"] is not null)
        {
            throw new IOException(JsonValues.Serialize(data["error"]));
        }
        switch (protocol)
        {
            case "anthropic": ReadAnthropic(data); break;
            case "gemini": ReadGemini(data); break;
            default: ReadChat(data); break;
        }
    }

    private void ReadAnthropic(JsonObject data)
    {
        var reason = data.GetObject("delta").GetString("stop_reason", data.GetString("stop_reason"));
        if (reason.Length > 0) FinishReason = reason;
        if (reason is "max_tokens" or "model_context_window_exceeded" or "refusal")
            throw Incomplete(reason);
        var index = data.GetInt32("index");
        ReadAnthropicStart(index, data.GetObject("content_block"));
        ReadAnthropicDelta(index, data.GetObject("delta"));
        var blocks = data.GetArray("content");
        for (var position = 0; position < blocks.Count; position++)
            ReadAnthropicCompleteBlock(position, blocks[position]);
    }

    private void ReadAnthropicStart(int index, JsonObject block)
    {
        switch (block.GetString("type"))
        {
            case "thinking" or "redacted_thinking":
                thinkingBlocks[index] = (JsonObject)block.DeepClone();
                break;
            case "tool_use":
                var initial = block.GetObject("input");
                calls[index] = Call(block.GetString("id"), block.GetString("name"),
                    initial.Count > 0 ? JsonValues.Serialize(initial) : "");
                break;
            case "text":
                Feed("content", block.GetString("text"));
                break;
        }
    }

    private void ReadAnthropicDelta(int index, JsonObject change)
    {
        var type = change.GetString("type");
        if (thinkingBlocks.TryGetValue(index, out var block))
        {
            if (type == "thinking_delta") Append(block, "thinking", change.GetString("thinking"));
            if (type == "signature_delta") Append(block, "signature", change.GetString("signature"));
        }
        if (type == "input_json_delta" && calls.TryGetValue(index, out var call))
            Append(call.GetObject("function"), "arguments", change.GetString("partial_json"));
        if (type == "thinking_delta") Feed("reasoning", change.GetString("thinking"));
        else Feed("content", change.GetString("text"));
    }

    private void ReadAnthropicCompleteBlock(int index, JsonNode? block)
    {
        switch (block.GetString("type"))
        {
            case "text": Feed("content", block.GetString("text")); break;
            case "tool_use":
                calls[index] = Call(block.GetString("id"), block.GetString("name"), JsonValues.Serialize(block?["input"]));
                break;
            case "thinking" or "redacted_thinking" when block is JsonObject thought:
                thinkingBlocks[index] = (JsonObject)thought.DeepClone();
                Feed("reasoning", thought.GetString("thinking"));
                break;
        }
    }

    private void ReadGemini(JsonObject data)
    {
        foreach (var candidate in data.GetArray("candidates"))
        {
            var reason = candidate.GetString("finishReason");
            if (reason.Length > 0) FinishReason = reason;
            if (reason.Length > 0 && reason != "STOP" &&
                (incompleteCheckpoint != null || reason is "MAX_TOKENS" or "SAFETY" or "RECITATION"))
                throw Incomplete(reason);
            foreach (var part in candidate.GetObject("content").GetArray("parts"))
            {
                geminiParts.AddNode(JsonValues.Clone(part));
                Feed(part.GetBoolean("thought") ? "reasoning" : "content", part.GetString("text"));
                if (part?["functionCall"] is JsonObject fn)
                {
                    var call = Call(JsonValues.NewId(), fn.GetString("name"), JsonValues.Serialize(fn["args"]));
                    if (part?["thoughtSignature"] is not null)
                    {
                        call["thoughtSignature"] = JsonValues.Clone(part["thoughtSignature"]);
                    }

                    calls[calls.Count] = call;
                }
            }
        }
    }

    private IOException Incomplete(string reason) =>
        incompleteCheckpoint?.Invoke() ?? new IOException($"Model response incomplete (finish_reason={reason}).");

    private void ReadChat(JsonObject data)
    {
        var choice = protocol == "ollama" ? data : data.GetArray("choices").FirstOrDefault() as JsonObject ?? new();
        var reason = choice.GetString("finish_reason", choice.GetString("done_reason"));
        if (reason.Length > 0) FinishReason = reason;
        if (reason is "length" or "content_filter")
            throw Incomplete(reason);
        var d = choice["delta"] as JsonObject ?? choice["message"] as JsonObject ?? new();
        var refusal = d.GetString("refusal");
        if (incompleteCheckpoint is not null && refusal.Length > 0) throw incompleteCheckpoint();
        Feed("content", d.GetString("content", refusal));
        Feed("reasoning", d.GetString("reasoning_content", d.GetString("reasoning", d.GetString("thinking"))));
        ReadChatCalls(d.GetArray("tool_calls"));
    }

    private void ReadChatCalls(JsonArray fragments)
    {
        var position = 0;
        foreach (var fragment in fragments)
        {
            var function = fragment.GetObject("function");
            var arguments = function["arguments"] is JsonObject structured
                ? JsonValues.Serialize(structured) : function.GetString("arguments");
            if (protocol == "ollama" && function["arguments"] is JsonObject)
            {
                calls[calls.Count] = Call(fragment.GetString("id", JsonValues.NewId()), function.GetString("name"), arguments);
                continue;
            }
            var index = fragment.GetInt32("index", position++);
            if (!calls.TryGetValue(index, out var call))
                calls[index] = call = Call(fragment.GetString("id", JsonValues.NewId()), "");
            var assembled = call.GetObject("function");
            if (function.GetString("name") is { Length: > 0 } name) Append(assembled, "name", name);
            Append(assembled, "arguments", arguments);
        }
    }

    private static void Append(JsonObject item, string key, string fragment) => item[key] = item.GetString(key) + fragment;

    private void Feed(string type, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        (type == "reasoning" ? reasoning : content).Append(text);
        delta(type, text);
    }

    public JsonObject Finish()
    {
        var result = new JsonObject { ["role"] = "assistant", ["content"] = content.ToString() };
        if (geminiParts.Count > 0)
        {
            result["gemini_parts"] = geminiParts;
        }
        if (thinkingBlocks.Count > 0)
        {
            var blocks = new JsonArray();
            foreach (var block in thinkingBlocks.Values)
            {
                blocks.AddNode(block);
            }

            result["anthropic_thinking"] = blocks;
        }
        if (reasoning.Length > 0)
        {
            result["reasoning_content"] = reasoning.ToString();
        }

        if (calls.Count > 0)
        {
            var a = new JsonArray();
            foreach (var c in calls.Values)
            {
                a.AddNode(c);
            }

            result["tool_calls"] = a;
        }
        return result;
    }

    private static JsonObject Call(string id, string name, string args = "") => new() { ["id"] = id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args } };
}
