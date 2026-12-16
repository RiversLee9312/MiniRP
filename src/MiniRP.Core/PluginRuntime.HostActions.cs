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
            var url = args.GetString("url");
            var asset = args.GetString("resource") is { Length: > 0 } handle ? readers.Content(handle) : resolve(url, new());
            return await present(asset, url, ct);
        }

        internal async Task<JsonNode?> ResearchRequest(JsonObject args, CancellationToken ct) =>
            await Research.Source.Request(args.GetString("operation"), args.GetObject("input"), ct, Research.Turn);

        internal async Task<JsonNode?> ResearchLocal(JsonObject args, CancellationToken ct) =>
            await Research.Source.FetchLocal(args.GetString("url"), ct, Research.Turn);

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
            var document = args.GetObject("document").DeepClone().AsObject();
            var url = args.GetString("url");
            SearchAgent.ValidateUrl(url);
            WebPageMarkdown.Normalize(document, url);
            return document;
        });

        internal Task<JsonNode?> ResearchRegister(JsonObject args, CancellationToken ct) =>
            Run(ct, () => PublicResult(Research.Turn.Register(args.GetObject("document"), args.GetBoolean("page"))));

        internal Task<JsonNode?> ResearchRegisterAll(JsonObject args, CancellationToken ct) =>
            Run(ct, () => new JsonArray(args.GetArray("documents").OfType<JsonObject>()
                .Select(item => (JsonNode?)PublicResult(Research.Turn.Register(item, page: false))).ToArray()));

        internal Task<JsonNode?> ResearchCached(JsonObject args, CancellationToken ct) =>
            Run(ct, () =>
            {
                if (Research.Turn.Cached(args) is not JsonObject cached) return null;
                if (cached["results"] is not JsonArray results) return PublicResult(cached);
                foreach (var preview in results.OfType<JsonObject>()) PublicResult(preview);
                return cached;
            });

        internal Task<JsonNode?> ResearchRetain(JsonObject args, CancellationToken ct) =>
            Run(ct, () => Research.Turn.RetainCache(args));
    }
}
