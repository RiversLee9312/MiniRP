using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private const string AppActions = "minirp.app";

    private JsonObject PublishSkillHook(PluginPackage caller, JsonObject args, JsonObject environment)
    {
        RequireScope(caller, environment.GetString("preset"));
        var (package, skill) = SkillUrl.ReadAddress(args["url"]);
        var field = args.GetString("field");
        var hooks = caller.Manifest.GetObject("actions").GetObject("contracts").GetObject(skill).GetObject("hooks");
        if (package != caller.PackageName || !hooks.ContainsKey(field))
            throw new UnauthorizedAccessException("Only an exported Hook can publish this event.");
        var address = new PluginActions.Address(package, "hook", PluginSkillExports.EventId(field));
        var assets = args.GetObject("data").GetObject("assets");
        if (assets.Count > 16) throw new ArgumentException("An Action supports up to 16 asset references.");
        foreach (var item in assets)
        {
            PluginPackage.Identifier(item.Key);
            this.assets.OpenAsset(AssetUrlValue.Read(item.Value), caller, new(), environment);
        }
        var payload = new JsonObject { ["name"] = "hooks.publish", ["url"] = SkillUrlValue.Write(address.Url, "hook"),
            ["sender"] = caller.PackageName, ["assets"] = assets.DeepClone() };
        if (caller.Assets?.Values.Any(asset => asset.Listenable && PluginActions.Parse(asset.ChangeEvent).Url == address.Url) == true)
            throw new UnauthorizedAccessException("Use assets.notifyChanged for an Asset change event.");
        var spec = PluginSkillExports.HookSpec(caller.Manifest, address.Id)
            ?? throw new UnauthorizedAccessException("Only a Skill can export a state source.");
        if (JsonNode.DeepEquals(PluginRpc.HookData(spec), PluginRpc.AssetChangedEventSchema))
            throw new UnauthorizedAccessException("Only the Asset change provider may publish this Hook.");
        if (!args.ContainsKey("data")) throw new ArgumentException("Missing flow value.");
        payload["data"] = args["data"]?.DeepClone();
        var count = PublishHook(caller, address, environment, payload);
        return new() { ["accepted"] = true, ["subscribers"] = count };
    }

    private JsonObject InvokeAction(PluginPackage target, string handler, JsonObject payload, JsonObject environment, PluginPackage? caller = null)
    {
        RequireScope(target, environment.GetString("preset"));
        if (!EnqueueRoute(target, handler, payload, environment, assetOwner: caller)) throw new InvalidOperationException("The plugin event queue is full.");
        return new() { ["accepted"] = true };
    }

    private JsonObject OpenAppAction(PluginActions.Address address, bool allowed)
    {
        if (!allowed || address.Kind == "events" || address.Id is not ("language" or "providers" or "models" or "plugins"))
            throw new UnauthorizedAccessException("This app Action is unavailable.");
        emit(new() { ["kind"] = "plugin_action", ["url"] = SkillUrlValue.Write(address.Url, "hook") });
        return new() { ["accepted"] = true };
    }
}
