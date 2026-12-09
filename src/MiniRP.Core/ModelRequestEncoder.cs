using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ModelRequestEncoder
{
    internal static (string Path, JsonObject Body) Build(string? attachmentRoot, Provider p, JsonArray messages,
        JsonArray tools, bool includeMediaData)
    {
        Dictionary<JsonNode, List<MessageAttachments.Media>> media = attachmentRoot is null ? new() :
            new MessageAttachments(attachmentRoot).Resolve(messages, p, includeData: includeMediaData);
        return p.Protocol switch
        {
            "responses" => ("/responses", ResponsesRequest.Encode(p, messages, tools, media)),
            "anthropic" => ("/messages", AnthropicRequest.Encode(p, messages, tools, media)),
            "gemini" => ($"/models/{Uri.EscapeDataString(p.Model)}:streamGenerateContent", GeminiRequest.Encode(p, messages, tools, media)),
            "ollama" => ("/api/chat", OllamaRequest.Encode(p, messages, tools, media)),
            _ => ("/chat/completions", ChatCompletionRequest.Encode(p, messages, tools, media))
        };
    }
}
