using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

/// <summary>Provider-neutral messages and explicit wire adapters. No runtime type discovery.</summary>
public sealed class ModelClient(HostPort port, Func<Provider> selected, string? attachmentRoot = null)
{
    internal Provider SelectedProvider
    {
        get
        {
            var provider = selected();
            return provider with { MaxOutput = Math.Min(provider.MaxOutput, Math.Max(1, provider.ContextWindow - 1024)) };
        }
    }
    internal ModelClient Bind(Provider provider) => new(port, () => provider, attachmentRoot);

    internal int EstimateInput(JsonArray messages, JsonArray tools)
    {
        var provider = SelectedProvider;
        return ContextBudget.Estimate(Build(provider, messages, tools, includeMediaData: false).Body);
    }
    static JsonObject Headers(Provider p, ProviderPlans.Gateway gateway)
    {
        var h = new JsonObject { ["Content-Type"] = "application/json" };
        if (p.Protocol == "anthropic")
        {
            h["anthropic-version"] = "2023-06-01";
            if (gateway is ProviderPlans.Gateway.OpenCodeGo or ProviderPlans.Gateway.CommandCode)
                h["Authorization"] = "Bearer " + p.Key;
            else
                h["x-api-key"] = p.Key;
        }
        else if (p.Protocol == "gemini")
        {
            h["x-goog-api-key"] = p.Key;
        }
        else if (p.Key.Length > 0)
        {
            h["Authorization"] = "Bearer " + p.Key;
        }

        return h;
    }
    public async Task<JsonArray> Models(Provider p, CancellationToken ct)
    {
        var endpoint = new UriBuilder(p.Url) { Fragment = "" };
        var plan = ProviderPlans.Find(p);
        var gateway = plan?.Wire ?? ProviderPlans.Gateway.Standard;
        endpoint.Path = gateway == ProviderPlans.Gateway.OpenCodeGo ? "/inference/go/v1/models" :
            endpoint.Path.TrimEnd('/') + (p.Protocol == "ollama" ? "/api/tags" : "/models");
        var catalogUrl = endpoint.Uri.AbsoluteUri;
        var result = new JsonArray();
        var models = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var url = catalogUrl;
        do
        {
            ct.ThrowIfCancellationRequested();
            if (!visited.Add(url)) throw new InvalidDataException("The model catalog repeated a pagination cursor.");
            JsonNode? response;
            try
            {
                response = await port.RequestJson(new()
                {
                    ["url"] = url,
                    ["method"] = "GET",
                    ["headers"] = Headers(p, gateway),
                    ["stream"] = false
                }, ct);
            }
            catch (HostPort.HttpError e) when (plan?.Model is { Length: > 0 } fallback && url == catalogUrl && e.Status is 404 or 405 or 501)
            {
                var model = new JsonObject { ["id"] = fallback, ["name"] = fallback };
                if (ModelEffort.Read(model, p, gateway) is { } levels) model["effort_levels"] = levels;
                return new JsonArray(model);
            }
            var list = response as JsonArray ?? (response is JsonObject envelope
                ? (envelope[p.Protocol is "gemini" or "ollama" ? "models" : "data"] as JsonArray ??
                   envelope[p.Protocol is "gemini" or "ollama" ? "data" : "models"] as JsonArray)
                : null) ?? throw new InvalidDataException("The provider returned an invalid model catalog.");
            foreach (var model in list.OfType<JsonObject>())
            {
                if (gateway == ProviderPlans.Gateway.CommandCode && !CommandCodeSupports(model, p.Protocol)) continue;
                if (gateway == ProviderPlans.Gateway.OpenCodeGo && !OpenCodeGoSupports(model)) continue;
                if (p.Protocol == "gemini" && model["supportedGenerationMethods"] is JsonArray methods &&
                    !methods.Any(method => JsonValues.GetText(method) is "generateContent" or "streamGenerateContent")) continue;
                var id = p.Protocol switch
                {
                    "gemini" => model.GetString("id", model.GetString("name")),
                    "ollama" => model.GetString("model", model.GetString("name", model.GetString("id"))),
                    _ => model.GetString("id")
                };
                if (p.Protocol == "gemini" && id.StartsWith("models/", StringComparison.Ordinal)) id = id[7..];
                if (id.Length > 0)
                {
                    var metadata = (JsonObject)model.DeepClone();
                    metadata["id"] = id;
                    metadata["name"] = model.GetString("displayName", model.GetString("display_name", model.GetString("name", id)));
                    if (gateway == ProviderPlans.Gateway.OpenCodeGo)
                    {
                        var limit = metadata.GetObject("limit");
                        if (limit["context"] is { } context) metadata["context_length"] = context.DeepClone();
                        if (limit["output"] is { } output) metadata["max_output_tokens"] = output.DeepClone();
                    }
                    if (ModelEffort.Read(metadata, p, gateway) is { } levels) metadata["effort_levels"] = levels;
                    if (Provider.DeclaredInputModalities(model) is { } input) metadata["input_modalities"] = input.DeepClone();
                    if (models.TryAdd(id, metadata)) result.AddNode(metadata);
                    else if (models[id]["effort_levels"] is null && metadata["effort_levels"] is { } declaredLevels)
                        models[id]["effort_levels"] = declaredLevels.DeepClone();
                }
            }
            if (response.GetString("nextPageToken") is { Length: > 0 } token)
                url = WithQueryParameter(catalogUrl, "pageToken", token);
            else if (response.GetBoolean("has_more"))
            {
                var cursor = response.GetString("last_id", list.LastOrDefault()?.GetString("id") ?? "");
                if (cursor.Length == 0) throw new InvalidDataException("The model catalog omitted its next pagination cursor.");
                url = WithQueryParameter(catalogUrl, p.Protocol == "anthropic" ? "after_id" : "after", cursor);
            }
            else url = "";
        } while (url.Length > 0);
        return result;
    }

    private static string WithQueryParameter(string url, string parameter, string value)
    {
        var endpoint = new UriBuilder(url);
        var query = endpoint.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(field => Uri.UnescapeDataString(field.Split('=', 2)[0]) != parameter);
        endpoint.Query = string.Join("&", query.Append(parameter + "=" + Uri.EscapeDataString(value)));
        return endpoint.Uri.AbsoluteUri;
    }

    private static bool CommandCodeSupports(JsonNode? model, string protocol)
    {
        var path = protocol switch { "anthropic" => "/messages", "responses" => "/responses", _ => "/chat/completions" };
        return model.GetArray("supported_endpoints").Select(value => JsonValues.GetText(value))
            .Any(endpoint => endpoint == path || endpoint == "/v1" + path);
    }

    private static bool OpenCodeGoSupports(JsonObject model)
    {
        // Go translates text models across chat protocols. The API map advertises the native wire.
        if (model.GetString("type") is { Length: > 0 } kind) return kind == "chat";
        var api = model.GetObject("api");
        return api.Count == 0 || api.Any(entry =>
            entry.Key is "chat-completions" or "responses" or "messages" or "generate-content" or "interactions");
    }

    internal async Task<JsonArray?> EffortLevels(Provider p, CancellationToken ct)
    {
        var gateway = ProviderPlans.Find(p)?.Wire ?? ProviderPlans.Gateway.Standard;
        if (gateway == ProviderPlans.Gateway.OpenCodeGo)
        {
            // The documented public Go catalog advertises effort even when a saved choice lacks metadata.
            var catalog = await Models(p with { Key = "" }, ct);
            return catalog.OfType<JsonObject>().FirstOrDefault(model => model.GetString("id") == p.Model)?["effort_levels"]
                ?.DeepClone() as JsonArray;
        }

        var ollama = p.Protocol == "ollama";
        var path = ollama ? "/api/show" : "/models/" + Uri.EscapeDataString(p.Model);
        var request = new JsonObject
        {
            ["url"] = Endpoint(p.Url, path), ["method"] = ollama ? "POST" : "GET",
            ["headers"] = Headers(p, gateway), ["stream"] = false,
        };
        if (ollama) request["body"] = JsonValues.Serialize(new JsonObject { ["model"] = p.Model });
        try
        {
            var response = await port.RequestJson(request, ct);
            if (response is JsonObject model && ModelEffort.Read(model, p, gateway) is { } levels) return levels;
        }
        catch (HostPort.HttpError error) when (error.Status is 404 or 405 or 501)
        {
            // Some compatible endpoints only implement model listing.
        }
        return ModelEffort.Read(new(), p, gateway);
    }

    private static string Endpoint(string url, string path)
    {
        var endpoint = new UriBuilder(url) { Fragment = "" };
        endpoint.Path = endpoint.Path.TrimEnd('/') + path;
        return endpoint.Uri.AbsoluteUri;
    }
    internal HostPort Port => port;

    internal JsonObject Request(Provider provider, JsonArray messages, AgentSkill.Turn? skills, string? openCodeSession = null)
    {
        var (path, body) = Build(provider, messages, skills?.Definitions() ?? new(), includeMediaData: true);
        var gateway = ProviderPlans.Find(provider)?.Wire ?? ProviderPlans.Gateway.Standard;
        var headers = Headers(provider, gateway);
        if (gateway == ProviderPlans.Gateway.OpenCodeGo && openCodeSession is not null)
            headers["x-opencode-session"] = openCodeSession;
        var url = Endpoint(provider.Url, path);
        if (provider.Protocol == "gemini") url = WithQueryParameter(url, "alt", "sse");
        return new() { ["url"] = url, ["method"] = "POST", ["headers"] = headers,
            ["body"] = JsonValues.Serialize(body), ["stream"] = true };
    }

    private (string Path, JsonObject Body) Build(Provider p, JsonArray messages, JsonArray tools, bool includeMediaData)
    {
        Dictionary<JsonNode, List<MessageAttachments.Media>> media = attachmentRoot is null ? new() :
            new MessageAttachments(attachmentRoot).Resolve(messages, p, includeData: includeMediaData);
        if (p.Protocol == "responses")
            return ("/responses", AgentSession.BuildResponses(p, messages, tools, media));
        if (p.Protocol == "anthropic")
        {
            var converted = new JsonArray();
            var system = new StringBuilder();
            foreach (var message in messages)
            {
                var role = message.GetString("role");
                if (role == "system")
                {
                    system.AppendLine(MessageAttachments.RequestText(message));
                    continue;
                }
                var parts = new JsonArray();
                if (role == "tool")
                {
                    parts.AddNode(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = message.GetString("tool_call_id"), ["content"] = message.GetString("content") });
                }
                else
                {
                    foreach (var thinking in message.GetArray("anthropic_thinking"))
                    {
                        parts.AddNode(JsonValues.Clone(thinking));
                    }

                    if (message is not null && media.TryGetValue(message, out var attachments))
                    {
                        parts = MessageAttachments.Parts(p.Protocol, MessageAttachments.RequestText(message), attachments);
                    }
                    else if (MessageAttachments.RequestText(message) is { Length: > 0 } text)
                    {
                        parts.AddNode(new JsonObject { ["type"] = "text", ["text"] = text });
                    }

                    foreach (var call in message.GetArray("tool_calls"))
                    {
                        parts.AddNode(new JsonObject { ["type"] = "tool_use", ["id"] = call.GetString("id"), ["name"] = call.GetObject("function").GetString("name"), ["input"] = JsonValues.ParseObject(call.GetObject("function").GetString("arguments", "{}")) });
                    }
                }
                if (parts.Count == 0)
                {
                    continue;
                }

                var targetRole = role == "assistant" ? "assistant" : "user";
                if (converted.LastOrDefault()?.GetString("role") == targetRole)
                {
                    foreach (var part in parts.ToArray())
                    {
                        converted.Last()!.GetArray("content").AddNode(JsonValues.Clone(part));
                    }
                }
                else
                {
                    converted.AddNode(new JsonObject { ["role"] = targetRole, ["content"] = parts });
                }
            }
            var t = new JsonArray();
            foreach (var tool in tools)
            {
                var f = tool.GetObject("function");
                t.AddNode(new JsonObject { ["name"] = f.GetString("name"), ["description"] = f.GetString("description"), ["input_schema"] = JsonValues.Clone(f["parameters"]) });
            }
            var body = new JsonObject { ["model"] = p.Model, ["system"] = system.ToString(), ["messages"] = converted, ["max_tokens"] = p.MaxOutput, ["stream"] = true };
            if (t.Count > 0)
            {
                body["tools"] = t;
            }
            if (p.ReasoningEffort == "none" && ((Uri.TryCreate(p.Url, UriKind.Absolute, out var effortEndpoint) &&
                effortEndpoint.Host is "api.deepseek.com" or "openrouter.ai") ||
                ProviderPlans.Find(p)?.Wire == ProviderPlans.Gateway.OpenCodeGo))
                body["thinking"] = new JsonObject { ["type"] = "disabled" };
            else if (p.Thinking)
            {
                var manual = p.Model.Contains("4-5", StringComparison.Ordinal) || p.Model.Contains("4-1", StringComparison.Ordinal) || p.Model.Contains("4-20", StringComparison.Ordinal) || p.Model.Contains("3-7", StringComparison.Ordinal);
                body["thinking"] = manual ? new JsonObject { ["type"] = "enabled", ["budget_tokens"] = Math.Max(1024, Math.Min(2048, p.MaxOutput - 1)) } : new JsonObject { ["type"] = "adaptive" };
            }
            if (p.ReasoningEffort.Length > 0 && body["thinking"].GetString("type") != "disabled")
                body["output_config"] = new JsonObject { ["effort"] = p.ReasoningEffort };
            return ("/messages", body);
        }
        if (p.Protocol == "gemini")
        {
            var contents = new JsonArray();
            var system = new StringBuilder();
            var names = new Dictionary<string, (string Name, string WireId)>();
            JsonArray? toolResponses = null;
            foreach (var m in messages)
            {
                var role = m.GetString("role");
                if (role == "system")
                {
                    system.AppendLine(MessageAttachments.RequestText(m));
                    continue;
                }
                var parts = new JsonArray();
                if (role == "tool")
                {
                    var (name, wireId) = names.GetValueOrDefault(m.GetString("tool_call_id"), ("tool", ""));
                    var response = new JsonObject { ["name"] = name, ["response"] = new JsonObject { ["result"] = m.GetString("content") } };
                    if (wireId.Length > 0) response["id"] = wireId;
                    if (toolResponses is null)
                    {
                        toolResponses = new();
                        contents.AddNode(new JsonObject { ["role"] = "user", ["parts"] = toolResponses });
                    }
                    toolResponses.AddNode(new JsonObject { ["functionResponse"] = response });
                    continue;
                }
                toolResponses = null;
                if (role == "assistant" && m?["gemini_parts"] is JsonArray originalParts)
                {
                    foreach (var part in originalParts)
                    {
                        parts.AddNode(JsonValues.Clone(part));
                    }

                    var wireCalls = originalParts.Select(part => part.GetObject("functionCall")).Where(call => call.Count > 0).ToArray();
                    var index = 0;
                    foreach (var call in m.GetArray("tool_calls"))
                    {
                        names[call.GetString("id")] = (call.GetObject("function").GetString("name"), wireCalls.ElementAtOrDefault(index++).GetString("id"));
                    }
                }
                else
                {
                    if (m is not null && media.TryGetValue(m, out var attachments))
                    {
                        parts = MessageAttachments.Parts(p.Protocol, MessageAttachments.RequestText(m), attachments);
                    }
                    else if (MessageAttachments.RequestText(m) is { Length: > 0 } text)
                    {
                        parts.AddNode(new JsonObject { ["text"] = text });
                    }

                    foreach (var c in m.GetArray("tool_calls"))
                    {
                        var f = c.GetObject("function");
                        names[c.GetString("id")] = (f.GetString("name"), "");
                        var part = new JsonObject { ["functionCall"] = new JsonObject { ["name"] = f.GetString("name"), ["args"] = JsonValues.ParseObject(f.GetString("arguments", "{}")) } };
                        if (c?["thoughtSignature"] is not null)
                        {
                            part["thoughtSignature"] = JsonValues.Clone(c["thoughtSignature"]);
                        }

                        parts.AddNode(part);
                    }
                }
                if (parts.Count > 0)
                {
                    contents.AddNode(new JsonObject { ["role"] = role == "assistant" ? "model" : "user", ["parts"] = parts });
                }
            }
            var declarations = new JsonArray();
            foreach (var t in tools)
            {
                var f = t.GetObject("function");
                declarations.AddNode(new JsonObject { ["name"] = f.GetString("name"), ["description"] = f.GetString("description"), ["parameters"] = JsonValues.Clone(f["parameters"]) });
            }
            var body = new JsonObject { ["contents"] = contents, ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = system.ToString() }) } };
            body["generationConfig"] = new JsonObject { ["maxOutputTokens"] = p.MaxOutput };
            if (declarations.Count > 0)
            {
                body["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = declarations });
            }

            if (p.Thinking || p.ReasoningEffort.Length > 0)
            {
                var thinking = new JsonObject { ["includeThoughts"] = true };
                if (p.ReasoningEffort.Length > 0)
                    thinking["thinkingLevel"] = p.ReasoningEffort.ToUpperInvariant();
                body.GetObject("generationConfig")["thinkingConfig"] = thinking;
            }

            return ($"/models/{Uri.EscapeDataString(p.Model)}:streamGenerateContent", body);
        }
        var gateway = ProviderPlans.Find(p)?.Wire ?? ProviderPlans.Gateway.Standard;
        var ollama = p.Protocol == "ollama";
        var ollamaTools = new Dictionary<string, string>();
        var normalized = new JsonArray();
        foreach (var message in messages)
        {
            var clean = new JsonObject { ["role"] = message.GetString("role"), ["content"] = MessageAttachments.RequestText(message) };
            if (message is not null && media.TryGetValue(message, out var attachments))
            {
                clean["content"] = MessageAttachments.RequestText(message);
                if (ollama)
                {
                    clean["images"] = new JsonArray(attachments.Select(file => (JsonNode?)JsonValue.Create(file.Data)).ToArray());
                }
                else if (attachments.Count > 0)
                {
                    clean["content"] = MessageAttachments.Parts(p.Protocol, MessageAttachments.RequestText(message), attachments);
                }
            }
            if (ollama && message.GetString("role") == "tool")
                clean["tool_name"] = ollamaTools.GetValueOrDefault(message.GetString("tool_call_id"), message.GetString("name"));
            else if (!ollama)
            {
                foreach (var key in new[] { "tool_call_id", "name" })
                    if (message?[key] is not null) clean[key] = JsonValues.Clone(message[key]);
            }

            if (ollama && message.GetString("role") == "assistant" && message?["reasoning_content"] is { } thinking)
                clean["thinking"] = thinking.DeepClone();
            else if (!ollama && message?["reasoning_content"] is not null &&
                ((gateway == ProviderPlans.Gateway.KimiCode && message.GetArray("tool_calls").Count > 0) ||
                p.Url.Contains("deepseek", StringComparison.OrdinalIgnoreCase) || p.Model.Contains("deepseek", StringComparison.OrdinalIgnoreCase)))
            {
                clean["reasoning_content"] = JsonValues.Clone(message["reasoning_content"]);
            }

            if (message?["tool_calls"] is JsonArray calls)
            {
                var cleanCalls = new JsonArray();
                foreach (var call in calls)
                {
                    if (ollama)
                    {
                        var function = call.GetObject("function");
                        var name = function.GetString("name");
                        ollamaTools[call.GetString("id")] = name;
                        JsonObject arguments;
                        try { arguments = JsonValues.ParseObject(function.GetString("arguments", "{}")); }
                        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException) { arguments = new(); }
                        cleanCalls.AddNode(new JsonObject { ["type"] = "function", ["function"] = new JsonObject
                        {
                            ["index"] = cleanCalls.Count, ["name"] = name, ["arguments"] = arguments
                        } });
                    }
                    else
                        cleanCalls.AddNode(new JsonObject { ["id"] = call.GetString("id"), ["type"] = "function", ["function"] = JsonValues.Clone(call?["function"]) });
                }

                clean["tool_calls"] = cleanCalls;
            }
            normalized.AddNode(clean);
        }
        var open = new JsonObject { ["model"] = p.Model, ["messages"] = normalized, ["stream"] = true };
        if (tools.Count > 0)
        {
            open["tools"] = tools.DeepClone();
        }

        if (ollama)
        {
            open["think"] = p.ReasoningEffort.Length > 0 ? JsonValue.Create(p.ReasoningEffort) : JsonValue.Create(p.Thinking);
            open["options"] = new JsonObject { ["num_ctx"] = p.ContextWindow, ["num_predict"] = p.MaxOutput };

            return ("/api/chat", open);
        }
        var effort = p.ReasoningEffort;
        var reasoningHost = Uri.TryCreate(p.Url, UriKind.Absolute, out var reasoningEndpoint) ? reasoningEndpoint.Host : "";
        var deepSeek = reasoningHost == "api.deepseek.com";
        if (deepSeek)
        {
            var thinking = effort.Length == 0 ? p.Thinking : effort != "none";
            open["thinking"] = new JsonObject { ["type"] = thinking ? "enabled" : "disabled" };
        }
        if (effort.Length > 0 && (!deepSeek || effort != "none"))
        {
            if (reasoningHost == "openrouter.ai")
                open["reasoning"] = new JsonObject { ["effort"] = effort };
            else
                open["reasoning_effort"] = effort;
        }
        var modelName = p.Model.AsSpan(p.Model.LastIndexOf('/') + 1);
        var modernOpenAi = modelName.StartsWith("gpt-5", StringComparison.Ordinal) || modelName.StartsWith("gpt-6", StringComparison.Ordinal) ||
            (modelName.Length > 1 && modelName[0] == 'o' && char.IsAsciiDigit(modelName[1]));
        var officialOpenAi = Uri.TryCreate(p.Url, UriKind.Absolute, out var endpoint) && endpoint.Host == "api.openai.com";
        open[officialOpenAi || modernOpenAi || gateway == ProviderPlans.Gateway.MiniMax ? "max_completion_tokens" : "max_tokens"] = p.MaxOutput;
        if (gateway == ProviderPlans.Gateway.MiniMax) open["reasoning_split"] = true;
        if (gateway == ProviderPlans.Gateway.CommandCode || officialOpenAi)
            open["stream_options"] = new JsonObject { ["include_usage"] = true };

        return ("/chat/completions", open);
    }
}
