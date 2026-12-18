using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private async Task<JsonNode?> InvokeHarnessAction(PluginPackage package, string? source, string operation,
        JsonObject environment, JsonObject input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        RequireScope(package, environment.GetString("preset"));
        RequireHostSkill(package, operation, source);
        if (!HarnessActions.TryGetValue(operation, out var expected) || expected != source)
            throw new UnauthorizedAccessException("Unavailable host action.");
        var (skill, method) = ResolveHostOperation(operation);
        var contract = HostSkills.Value.GetObject(skill).GetObject("methods").GetObject(method);
        ToolArguments.Validate(input, contract.GetObject("parameters"));
        var request = input.DeepClone().AsObject();
        request["action"] = method;
        var result = await harness(package, environment, operation, request, ct);
        RequireScope(package, environment.GetString("preset"));
        ToolArguments.ValidateResult(result, contract.GetObject("returns"));
        return result;
    }

    private sealed class HostActions(Invocation invocation, AssetReaders readers,
        Func<string, JsonObject, AssetContent> resolve)
    {
        private AgentAssets.ResearchScope Research => invocation.Research ??
            throw new UnauthorizedAccessException("No active research context.");

        internal async Task<JsonNode?> AssetViewPresent(JsonObject args, CancellationToken ct)
        {
            var present = invocation.PresentAsset ?? throw new UnauthorizedAccessException("No active asset reader.");
            var url = AssetUrlValue.Read(args["url"]);
            var asset = args.GetString("resource") is { Length: > 0 } handle ? readers.Content(handle) : resolve(url, new());
            return await present(asset, url, ct);
        }

        internal async Task<JsonNode?> ResearchRequest(JsonObject args, CancellationToken ct)
        {
            var operation = args.GetString("operation");
            return await Research.Source.Request(operation, args.GetObject("input"), ct, Research.Turn);
        }

        internal async Task<JsonNode?> ResearchLocal(JsonObject args, CancellationToken ct) =>
            await Research.Source.FetchLocal(SkillUrlValue.Read(args["url"], "web"), ct, Research.Turn);

        private static Task<JsonNode?> Run(CancellationToken ct, Func<JsonNode?> operation) =>
            AgentRunService.Execute(() =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(operation());
            });

        internal Task<JsonNode?> ResearchBackend(JsonObject _, CancellationToken ct) =>
            Run(ct, () => JsonValue.Create(Research.Source.Backend));

        internal Task<JsonNode?> ResearchNormalize(JsonObject args, CancellationToken ct) => Run(ct, () =>
        {
            var document = ReadWebDocument(args.GetObject("document"));
            var url = SkillUrlValue.Read(args["url"], "web");
            SearchAgent.ValidateUrl(url);
            WebPageMarkdown.Normalize(document, url);
            return WriteWebDocument(document);
        });

        internal Task<JsonNode?> ResearchRegister(JsonObject args, CancellationToken ct) =>
            Run(ct, () => PublicResult(Research.Turn.Register(ReadWebDocument(args.GetObject("document")), args.GetBoolean("page"))));

        internal Task<JsonNode?> ResearchRegisterAll(JsonObject args, CancellationToken ct) =>
            Run(ct, () => new JsonArray(args.GetArray("documents").OfType<JsonObject>()
                .Select(item => (JsonNode?)PublicResult(Research.Turn.Register(ReadWebDocument(item), page: false))).ToArray()));

        internal Task<JsonNode?> ResearchCached(JsonObject args, CancellationToken ct) =>
            Run(ct, () =>
            {
                var query = (JsonObject)args.DeepClone();
                if (query.ContainsKey("url")) GuestResourceUrls.ReadField(query, "url", "web");
                if (Research.Turn.Cached(query) is not JsonObject cached) return null;
                if (cached["results"] is not JsonArray results) return PublicResult(cached);
                foreach (var preview in results.OfType<JsonObject>()) PublicResult(preview);
                return cached;
            });

        internal Task<JsonNode?> ResearchRetain(JsonObject args, CancellationToken ct) => Run(ct, () =>
            args.ContainsKey("page") ? Research.Turn.RetainCache(new()
            {
                ["page"] = true, ["key"] = SkillUrlValue.Read(args["page"], "web"),
                ["urls"] = new JsonArray(args["asset"]?.DeepClone())
            }) : Research.Turn.RetainCache(new()
            {
                ["key"] = args.GetString("query"), ["urls"] = args.GetArray("urls").DeepClone()
            }));

        private static JsonObject ReadWebDocument(JsonObject input)
        {
            var document = (JsonObject)input.DeepClone();
            foreach (var key in new[] { "url", "resolved_url" })
                if (document.ContainsKey(key)) GuestResourceUrls.ReadField(document, key, "web");
            return document;
        }

        private static JsonObject WriteWebDocument(JsonObject document)
        {
            foreach (var key in new[] { "url", "resolved_url" })
                if (document[key] is JsonValue value && value.TryGetValue<string>(out var href))
                {
                    if (MiniRP.Protocol.WebUrl.Parse(href) is { } url) document[key] = url.ToJson();
                    else document.Remove(key);
                }
            return document;
        }
    }
}
