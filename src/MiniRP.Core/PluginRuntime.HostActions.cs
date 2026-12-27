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
        private AgentAssets.ResearchScope SearchScope => invocation.Research ??
            throw new UnauthorizedAccessException("No active search context.");

        internal async Task<JsonNode?> AssetViewPresent(JsonObject args, CancellationToken ct)
        {
            var present = invocation.PresentAsset ?? throw new UnauthorizedAccessException("No active asset reader.");
            var url = AssetUrlValue.Read(args["url"]);
            var asset = args.GetString("resource") is { Length: > 0 } handle ? readers.Content(handle) : resolve(url, new());
            return await present(asset, url, ct);
        }

        internal async Task<JsonNode?> SearchSearch(JsonObject args, CancellationToken ct) =>
            await SearchScope.Turn.SearchAsync(SearchScope.Source, args.GetString("query"),
                args.GetInt32("limit", 8), ct);

        internal async Task<JsonNode?> SearchFetch(JsonObject args, CancellationToken ct) =>
            await SearchScope.Turn.FetchAsync(SearchScope.Source, SkillUrlValue.Read(args["url"], "web"),
                args.GetString("backend", "auto"), ct);
    }
}
