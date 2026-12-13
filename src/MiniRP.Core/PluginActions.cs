using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PluginActions
{
    internal sealed record Address(string Package, string Kind, string Id)
    {
        internal string Url => $"minirp://hooks/{Package}/{Id}";
    }

    internal static Address Parse(string value)
    {
        if (PluginUrls.Route(value, "hooks").Split('/') is [var owner, var endpoint])
        {
            PluginPackage.PackageIdentifier(owner, allowReserved: true);
            return new(PluginUrls.CanonicalPackage(owner), "hook", PluginPackage.Identifier(endpoint));
        }
        if (PluginUrls.Route(value, "actions").Split('/') is not [var package, var kind, var id] ||
            kind is not ("hooks" or "events"))
            throw new ArgumentException("Invalid plugin Actions URL.");
        PluginPackage.PackageIdentifier(package, allowReserved: true);
        return new(PluginUrls.CanonicalPackage(package), kind, PluginPackage.Identifier(id));
    }

    internal static string SystemUrl(string name) => AgentRun.HookPrefix + name.Replace('.', '-');

    internal static string Handler(JsonObject declarations, string eventName) =>
        declarations.GetString(SystemUrl(eventName), declarations.GetString(eventName));

    internal static string Bind(JsonObject manifest, string url)
    {
        if (url.Length == 0) return "";
        var target = Parse(url);
        var handler = manifest.GetObject("actions").GetObject("handlers").GetString(target.Id);
        if (target.Package != PluginUrls.CanonicalPackage(manifest.GetString("packageName")) || target.Kind == "events" || handler.Length == 0)
            throw new InvalidDataException("A hook binding must reference a handler declared by the same plugin.");
        return handler;
    }

    internal static string BindRequired(JsonObject manifest, string url)
    {
        if (url.Length == 0) throw new InvalidDataException("A Hook URL is required.");
        return Bind(manifest, url);
    }

    internal static bool DeclaresEvent(JsonObject manifest, Address address) =>
        address.Kind != "hooks" && address.Package == PluginUrls.CanonicalPackage(manifest.GetString("packageName")) &&
        (manifest.GetObject("actions").GetArray("events").Any(item => JsonValues.GetText(item) == address.Id) ||
         PluginSkillExports.HookSpec(manifest, address.Id) is not null);

    internal static void Validate(JsonObject manifest)
    {
        PluginRpc.Validate(manifest);
        var actions = manifest.GetObject("actions");
        foreach (var (id, handler) in actions.GetObject("handlers"))
        {
            PluginPackage.Identifier(id);
            PluginPackage.Handler(JsonValues.GetText(handler));
        }
        var events = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in actions.GetArray("events"))
            if (!events.Add(PluginPackage.Identifier(JsonValues.GetText(item))))
                throw new InvalidDataException("Duplicate event source.");
        var subscriptions = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (source, handler) in actions.GetObject("subscriptions"))
        {
            var address = Parse(source);
            if (address.Kind == "hooks") throw new InvalidDataException("Subscriptions must reference event sources.");
            if (!subscriptions.Add(address.Url)) throw new InvalidDataException("Duplicate subscription to the same event source.");
            if (handler is not JsonObject { Count: 2 } listener)
                throw new InvalidDataException("A static listener must name a local Action returning Promise<void>.");
            var (package, service) = PluginRpc.Parse(listener.GetString("service"));
            var method = actions.GetObject("services").GetObject(service).GetObject("methods")[listener.GetString("method")];
            if (package != manifest.GetString("packageName") || method.GetObject("returns").GetString("type") != "null")
                throw new InvalidDataException("A static listener must name a local Action returning Promise<void>.");
        }
    }
}
