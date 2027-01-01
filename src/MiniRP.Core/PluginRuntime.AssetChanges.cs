using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal sealed record AssetWatchState(string Identity, string Source, string Revision, string Reason, long? Size);

    internal FlowSession.Binding AgentAssetFlow(string href, string preset, Func<JsonObject> grant, bool library = false)
    {
        return BindAssetFlow(href, preset, () =>
        {
            var selected = grant();
            return assets.ResolveAssetDeclaration(href,
                assets.AssetPublisher(selected.GetString("package"), selected.GetString("signer"), preset), preset);
        }, durable: true, library);
    }

    private FlowSession.Binding BindAssetFlow(string href, string preset, Func<(PluginPackage Owner, PluginAsset Asset)> resolve,
        bool durable, bool library = false)
    {
        AssetUrlValue.RequireHref(href);
        var (owner, asset) = resolve();
        if (!asset.Listenable) throw new InvalidOperationException("This Asset does not declare a change event.");
        if (library && !IsLibraryAsset(asset)) throw new ArgumentException("Expected a Library Asset.");
        var context = LibraryAccessContext.Capture(PluginAssetStore.AssetBinding(asset, preset));
        assets.RequireLibraryWatch(owner, preset, asset, context);
        var hook = PluginActions.Parse(asset.ChangeEvent);
        // Agent subscriptions persist their origin. Plugin subscriptions are
        // local to the isolate. Both must respect the declared Hook audience.
        var origin = FlowOrigin.For(owner, hook, durable ? "codemode" : "plugin") ??
            throw new InvalidOperationException("The Asset change Hook is unavailable.");
        void RequireAccess()
        {
            var (current, declaration) = resolve();
            if (current.Generation != owner.Generation || declaration != asset)
                throw new UnauthorizedAccessException("This Asset Flow is unavailable.");
            assets.RequireLibraryWatch(current, preset, declaration, context);
        }
        return new(Topic(owner, preset, hook.Url), _ => RequireAccess(), mode =>
        {
            if (mode != "shared") throw new ArgumentException("Resource changes use SharedFlow.");
            RequireAccess();
        }, durable ? origin with { AssetHref = href, Library = library } : null, candidate => candidate?.Id == asset.Id,
            library ? state => LibraryChange(href, state?.Revision) : state => AssetChange(state?.Value, state?.Revision));
    }

    internal static bool IsLibraryAsset(PluginAsset asset) =>
        asset.MimeType is "application/vnd.sqlite3" or "application/x-sqlite3";

    internal static JsonObject LibraryChange(string href, string? revision) => new()
    {
        ["url"] = AssetUrlValue.Write(href),
        ["revision"] = revision ?? throw new InvalidDataException("The Library change has no revision."),
        ["kind"] = "invalidate"
    };

    internal static JsonObject AssetChange(JsonNode? value, string? revision) => NativeSkillContract.OmitAbsent(new()
    {
        ["url"] = value?["url"] is JsonObject url ? url.DeepClone() : AssetUrlValue.Write(value.GetString("url")),
        ["source"] = value?["source"] is JsonObject source ? source.DeepClone() : SkillUrlValue.Write(value.GetString("source"), "hook"),
        ["revision"] = revision ?? throw new InvalidDataException("The Asset change has no revision."),
        ["reason"] = value.GetString("reason"),
        ["size"] = value?["size"]?.DeepClone()
    });

    internal bool CanObserveAgentAsset(string url, string publisher, string signer, string preset)
    {
        lock (PackageGate)
        {
            var (owner, asset) = assets.ResolveAssetDeclaration(url, assets.AssetPublisher(publisher, signer, preset), preset);
            return asset.Listenable && PluginSkillExports.Hook(owner, PluginActions.Parse(asset.ChangeEvent), "codemode") is not null;
        }
    }

    private JsonObject NotifyAssetChanged(PluginPackage caller, string url, JsonObject environment)
    {
        var (package, id) = ParseAssetUrl(url);
        if (package != caller.PackageName || caller.Assets?.GetValueOrDefault(id) is not { Listenable: true, Type: "dynamic" } asset)
            throw new UnauthorizedAccessException("Only the owner can notify changes to a listenable dynamic Asset.");
        if (environment.GetInt32("_asset_watch_depth") >= 8)
            throw new InvalidOperationException("Asset change notifications are nested too deeply.");
        var subscribers = RouteAssetChange(caller, asset, environment, "invalidate");
        return new() { ["accepted"] = true, ["subscribers"] = subscribers };
    }

    private int RouteAssetChange(PluginPackage owner, PluginAsset asset, JsonObject environment, string reason, long? size = null)
    {
        var preset = environment.GetString("preset");
        var url = AssetUrl(owner, asset.Id);
        var address = PluginActions.Parse(asset.ChangeEvent);
        var revision = WorkspaceIds.New();
        var payload = new JsonObject
        {
            ["name"] = "asset.changed", ["url"] = AssetUrlValue.Write(url), ["source"] = SkillUrlValue.Write(address.Url, "hook"),
            ["sender"] = owner.PackageName, ["reason"] = reason, ["assets"] = new JsonObject { ["asset"] = AssetUrlValue.Write(url) }
        };
        if (size is { } length) payload["size"] = length;
        var context = new JsonObject { ["preset"] = preset, ["locale"] = environment.GetString("locale"),
            ["_asset_watch_depth"] = environment.GetInt32("_asset_watch_depth") + 1,
            ["_hook_depth"] = environment.GetInt32("_hook_depth") };
        var count = PublishHook(owner, address, context, payload, asset, revision);
        return count;
    }
}
