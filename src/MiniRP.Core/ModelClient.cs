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
        return ContextBudget.Estimate(ModelRequestEncoder.Build(attachmentRoot, provider, messages, tools, includeMediaData: false).Body);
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
    internal static async Task<JsonArray> Embed(HostPort port, Provider? provider, string text, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (provider is not { Protocol: "openai", Url.Length: > 0, Model.Length: > 0 })
            throw new InvalidOperationException("Choose an OpenAI-compatible embedding model in Settings.");
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Provide text to embed.");
        var request = new JsonObject
        {
            ["url"] = SkillUrlValue.Write(Endpoint(provider.Url, "/embeddings"), "web"), ["method"] = "POST",
            ["headers"] = Headers(provider, ProviderPlans.Gateway.Standard), ["stream"] = false,
            ["body"] = JsonValues.Serialize(new JsonObject
                { ["model"] = provider.Model, ["input"] = text, ["encoding_format"] = "float" })
        };
        JsonObject response;
        try { response = await port.Request(request, ct); }
        catch (HostPort.HttpError error)
        {
            // Provider errors can echo credentials and input. Never expose the body to a plugin.
            throw new IOException($"The embedding provider returned HTTP {error.Status}.");
        }
        catch (Exception error) when (error is IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            throw new IOException("Could not read the embedding response.");
        }
        if (response["data"] is not JsonArray { Count: 1 } data ||
            data[0] is not JsonObject row || row["embedding"] is not JsonArray { Count: > 0 and <= 65536 } vector)
            throw new InvalidDataException("Expected one embedding vector.");
        var nonzero = false;
        foreach (var component in vector)
        {
            if (component is not JsonValue value || !value.TryGetValue<float>(out var x) || !float.IsFinite(x))
                throw new InvalidDataException("Invalid embedding component.");
            nonzero |= x != 0;
        }
        if (!nonzero) throw new InvalidDataException("Empty embedding vector.");
        row.Remove("embedding");
        return vector;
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
                    ["url"] = SkillUrlValue.Write(url, "web"),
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
            ["url"] = SkillUrlValue.Write(Endpoint(p.Url, path), "web"), ["method"] = ollama ? "POST" : "GET",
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
        var (path, body) = ModelRequestEncoder.Build(attachmentRoot, provider, messages, skills?.ModelDefinitions() ?? new(), includeMediaData: true);
        var gateway = ProviderPlans.Find(provider)?.Wire ?? ProviderPlans.Gateway.Standard;
        var headers = Headers(provider, gateway);
        if (gateway == ProviderPlans.Gateway.OpenCodeGo && openCodeSession is not null)
            headers["x-opencode-session"] = openCodeSession;
        var url = Endpoint(provider.Url, path);
        if (provider.Protocol == "gemini") url = WithQueryParameter(url, "alt", "sse");
        return new() { ["url"] = SkillUrlValue.Write(url, "web"), ["method"] = "POST", ["headers"] = headers,
            ["body"] = JsonValues.Serialize(body), ["stream"] = true };
    }

}
