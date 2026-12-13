using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    private const string AppActions = "minirp.app";

    private JsonObject DispatchAction(PluginPackage caller, string method, JsonObject args, JsonObject environment)
    {
        if (method is not ("actions.invoke" or "actions.publish")) throw new ArgumentException("Unknown Actions method.");
        RequireScope(caller, environment.GetString("preset"));
        if (!caller.UsesActions) throw new UnauthorizedAccessException("Actions require a signed plugin manifest.");
        var url = args.GetString("url");
        var address = PluginActions.Parse(url);
        if (address.Package == AppActions && method == "actions.invoke")
            return OpenAppAction(address, caller.BuiltIn);

        var assets = method == "actions.publish" && args["data"] is JsonObject state
            ? state.GetObject("assets") : args.GetObject("assets");
        if (assets.Count > 16) throw new ArgumentException("An Action supports up to 16 asset references.");
        foreach (var item in assets)
        {
            PluginPackage.Identifier(item.Key);
            this.assets.OpenAsset(JsonValues.GetText(item.Value), caller, new(), environment);
        }
        var payload = new JsonObject { ["name"] = method, ["url"] = url, ["sender"] = caller.PackageName, ["assets"] = assets.DeepClone() };
        if (method == "actions.invoke")
        {
            if (address.Kind == "events") throw new ArgumentException("Invoke requires a Hook URL.");
            if (address.Package != caller.PackageName) throw new UnauthorizedAccessException("Private handler.");
            return InvokeAction(caller, caller.Bind(url), payload, (JsonObject)environment.DeepClone(), caller);
        }
        if (!PluginActions.DeclaresEvent(caller.Manifest, address))
            throw new UnauthorizedAccessException("Only a declared event source can publish this event.");
        if (caller.Assets?.Values.Any(asset => asset.Listenable && PluginActions.Parse(asset.ChangeEvent).Url == address.Url) == true)
            throw new UnauthorizedAccessException("Use assets.notifyChanged for an Asset change event.");
        var spec = PluginSkillExports.HookSpec(caller.Manifest, address.Id)
            ?? throw new UnauthorizedAccessException("Only a Skill can export a state source.");
        if (spec["data"] is JsonObject schema)
        {
            if (!args.ContainsKey("data")) throw new ArgumentException("Missing flow value.");
            ToolArguments.ValidateResult(args["data"], schema);
            payload["data"] = args["data"]?.DeepClone();
        }
        else throw new UnauthorizedAccessException("Only assets.notifyChanged may produce Asset changes.");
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
        emit(new() { ["kind"] = "plugin_action", ["url"] = address.Url });
        return new() { ["accepted"] = true };
    }
}
