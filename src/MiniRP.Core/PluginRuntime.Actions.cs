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

        var assets = args.GetObject("assets");
        if (assets.Count > 16) throw new ArgumentException("An Action supports up to 16 asset references.");
        foreach (var item in assets)
        {
            PluginPackage.Identifier(item.Key);
            OpenAsset(JsonValues.GetText(item.Value), caller, new(), environment);
        }
        var payload = new JsonObject { ["name"] = method, ["url"] = url, ["sender"] = caller.PackageName, ["assets"] = assets.DeepClone() };
        var installed = Volatile.Read(ref packages);
        if (method == "actions.invoke")
        {
            if (address.Kind == "events") throw new ArgumentException("Invoke requires a Hook URL.");
            var target = installed.FirstOrDefault(item => item.PackageName == address.Package)
                ?? throw new ArgumentException("Target plugin is unavailable.");
            return InvokeAction(target, target.Bind(url), payload, (JsonObject)environment.DeepClone());
        }
        if (!PluginActions.DeclaresEvent(caller.Manifest, address))
            throw new UnauthorizedAccessException("Only a declared event source can publish this event.");
        if (caller.Assets?.Values.Any(asset => asset.Listenable && PluginActions.Parse(asset.ChangeEvent).Url == address.Url) == true)
            throw new UnauthorizedAccessException("Use assets.notifyChanged for an Asset change event.");
        PublishAgentHook(caller, address, environment.GetString("preset"), payload);
        var count = 0;
        foreach (var (target, source, handler) in ActionSubscriptions(address))
        {
            var delivered = (JsonObject)payload.DeepClone();
            delivered["url"] = source;
            if (EnqueueRoute(target, handler, delivered, (JsonObject)environment.DeepClone()))
                count++;
        }
        return new() { ["accepted"] = true, ["subscribers"] = count };
    }

    private IEnumerable<(PluginPackage Target, string Source, string Handler)> ActionSubscriptions(PluginActions.Address address)
    {
        foreach (var target in Volatile.Read(ref packages))
        {
            var (source, listener) = target.Manifest.GetObject("actions").GetObject("subscriptions")
                .FirstOrDefault(subscription => PluginActions.Parse(subscription.Key).Url == address.Url);
            if (listener is not null) yield return (target, source, target.Bind(JsonValues.GetText(listener)));
        }
    }

    private JsonObject InvokeAction(PluginPackage target, string handler, JsonObject payload, JsonObject environment)
    {
        RequireScope(target, environment.GetString("preset"));
        if (!EnqueueRoute(target, handler, payload, environment)) throw new InvalidOperationException("The plugin event queue is full.");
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
