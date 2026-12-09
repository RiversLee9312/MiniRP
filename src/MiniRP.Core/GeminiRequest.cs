using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class GeminiRequest
{
    internal static JsonObject Encode(Provider provider, JsonArray messages, JsonArray tools,
        Dictionary<JsonNode, List<MessageAttachments.Media>> media)
    {
        var transcript = new Transcript(provider.Protocol, media);
        foreach (var message in messages) transcript.Add(message);
        var generation = new JsonObject { ["maxOutputTokens"] = provider.MaxOutput };
        if (provider.Thinking || provider.ReasoningEffort.Length > 0)
        {
            var thinking = new JsonObject { ["includeThoughts"] = true };
            if (provider.ReasoningEffort.Length > 0)
                thinking["thinkingLevel"] = provider.ReasoningEffort.ToUpperInvariant();
            generation["thinkingConfig"] = thinking;
        }
        var body = new JsonObject
        {
            ["contents"] = transcript.Contents,
            ["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray(new JsonObject { ["text"] = transcript.System.ToString() })
            },
            ["generationConfig"] = generation
        };
        if (tools.Count > 0)
            body["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = new JsonArray(tools.Select(tool => Declaration(tool.GetObject("function"))).ToArray())
            });
        return body;
    }

    private static JsonObject Declaration(JsonObject function) => new()
    {
        ["name"] = function.GetString("name"), ["description"] = function.GetString("description"),
        ["parameters"] = JsonValues.Clone(function["parameters"])
    };

    private sealed class Transcript(string protocol, Dictionary<JsonNode, List<MessageAttachments.Media>> media)
    {
        private readonly Dictionary<string, (string Name, string WireId)> calls = new(StringComparer.Ordinal);
        private JsonArray? toolResponses;
        public JsonArray Contents { get; } = new();
        public StringBuilder System { get; } = new();

        public void Add(JsonNode? message)
        {
            var role = message.GetString("role");
            if (role == "system")
            {
                System.AppendLine(MessageAttachments.RequestText(message));
                return;
            }
            if (role == "tool")
            {
                AppendToolResponse(message);
                return;
            }
            toolResponses = null;
            var parts = role == "assistant" && message?["gemini_parts"] is JsonArray original
                ? Replay(message, original) : ConvertParts(message);
            if (parts.Count > 0)
                Contents.AddNode(new JsonObject { ["role"] = role == "assistant" ? "model" : "user", ["parts"] = parts });
        }

        private void AppendToolResponse(JsonNode? message)
        {
            var (name, wireId) = calls.GetValueOrDefault(message.GetString("tool_call_id"), ("tool", ""));
            var response = new JsonObject
            {
                ["name"] = name, ["response"] = new JsonObject { ["result"] = message.GetString("content") }
            };
            if (wireId.Length > 0) response["id"] = wireId;
            if (toolResponses is null)
            {
                toolResponses = new();
                Contents.AddNode(new JsonObject { ["role"] = "user", ["parts"] = toolResponses });
            }
            toolResponses.AddNode(new JsonObject { ["functionResponse"] = response });
        }

        private JsonArray Replay(JsonNode message, JsonArray original)
        {
            var wireCalls = original.Select(part => part.GetObject("functionCall")).Where(call => call.Count > 0).ToArray();
            var index = 0;
            foreach (var call in message.GetArray("tool_calls"))
                calls[call.GetString("id")] = (call.GetObject("function").GetString("name"), wireCalls.ElementAtOrDefault(index++).GetString("id"));
            return new(original.Select(JsonValues.Clone).ToArray());
        }

        private JsonArray ConvertParts(JsonNode? message)
        {
            var text = MessageAttachments.RequestText(message);
            var parts = message is not null && media.TryGetValue(message, out var attachments)
                ? MessageAttachments.Parts(protocol, text, attachments)
                : text.Length > 0 ? new JsonArray(new JsonObject { ["text"] = text }) : new JsonArray();
            foreach (var call in message.GetArray("tool_calls"))
            {
                var function = call.GetObject("function");
                var name = function.GetString("name");
                calls[call.GetString("id")] = (name, "");
                var part = new JsonObject { ["functionCall"] = new JsonObject
                {
                    ["name"] = name, ["args"] = JsonValues.ParseObject(function.GetString("arguments", "{}"))
                }};
                if (call?["thoughtSignature"] is { } signature) part["thoughtSignature"] = signature.DeepClone();
                parts.AddNode(part);
            }
            return parts;
        }
    }
}
