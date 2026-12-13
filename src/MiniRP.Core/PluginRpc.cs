using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class PluginRpc
{
    internal static (string Package, string Service) Parse(string url)
    {
        if (!url.StartsWith("minirp://actions/", StringComparison.Ordinal) ||
            PluginUrls.Route(url, "actions").Split('/') is not [var package, var service])
            throw new ArgumentException("Expected an Action service URL.");
        PluginPackage.PackageIdentifier(package, allowReserved: true);
        return (package, PluginPackage.Identifier(service));
    }

    internal static void Validate(JsonObject manifest)
    {
        var actions = manifest.GetObject("actions");
        if (manifest.ContainsKey("exports") || manifest.ContainsKey("access") ||
            manifest.ContainsKey("actions") && manifest["actions"] is not JsonObject ||
            actions.Any(field => field.Key switch
            {
                "handlers" or "services" or "subscriptions" => field.Value is not JsonObject,
                "events" => field.Value is not JsonArray,
                _ => true
            }))
            throw new InvalidDataException("Only Skills may export plugin capabilities and declare caller access.");
        var services = actions.GetObject("services");
        foreach (var (id, service) in services)
        {
            PluginPackage.Identifier(id);
            if (service is not JsonObject spec || spec.Any(field => field.Key is not ("source" or "interface" or "methods" or "hooks")))
                throw new InvalidDataException("Declare caller access on the exporting Skill only.");
            var methods = spec.GetObject("methods");
            var hooks = spec.GetObject("hooks");
            if (spec["methods"] is not JsonObject || spec.ContainsKey("hooks") && spec["hooks"] is not JsonObject ||
                methods.Count + hooks.Count is 0 or > 128)
                throw new InvalidDataException("Invalid service member count.");
            foreach (var (name, source) in hooks)
            {
                PluginPackage.Identifier(PluginSkillExports.EventId(name));
                if (source is not JsonObject hook || hook.Any(field => field.Key is not ("signature" or "description" or "data")) ||
                    hook.GetString("signature").Length is 0 or > 4096 ||
                    name is "then" or "constructor" or "prototype" or "__proto__")
                    throw new InvalidDataException("Expected a readonly Hook event source.");
                if (hook.ContainsKey("data"))
                {
                    Schema(hook.GetObject("data"), 0);
                }
            }
            foreach (var (name, method) in methods)
            {
                PluginPackage.Handler(name);
                if (name is "hooks" or "then" or "constructor" or "prototype" or "__proto__" ||
                    method.GetString("signature").Length is 0 or > 4096 ||
                    method.GetObject("parameters").GetString("type") != "object")
                    throw new InvalidDataException("Invalid RPC method.");
                Schema(method.GetObject("parameters"), 0);
                Schema(method.GetObject("returns"), 0);
            }
        }
        PluginSkillExports.Validate(manifest);
    }

    internal static void ValidateAccess(JsonObject access)
    {
        if (access.Count == 0 || access.Any(item => item.Key is not ("agents" or "plugins") ||
            item.Value is not JsonArray { Count: > 0 }))
            throw new InvalidDataException("Each Skill requires an explicit caller policy.");
        foreach (var role in access.GetArray("agents"))
            if (!AgentTemplate.Roles.Contains(JsonValues.GetText(role)))
                throw new InvalidDataException("Unsupported Agent role.");
        foreach (var plugin in access.GetArray("plugins"))
        {
            if (plugin is JsonValue && JsonValues.GetText(plugin) is "*" or "same-signer") continue;
            if (plugin is not JsonObject { Count: 2 }) throw new InvalidDataException("Expected a signed plugin identity.");
            PluginPackage.PackageIdentifier(plugin.GetString("packageName"));
            var signer = plugin.GetString("signer");
            if (signer.Length != 64 || !signer.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("The plugin identity requires the signer's SHA-256 fingerprint.");
        }
    }

    private static void Schema(JsonObject schema, int depth)
    {
        if (depth > 12) throw new InvalidDataException("RPC schema is too deep.");
        switch (schema.GetString("type"))
        {
            case "string" or "number" or "boolean" or "null": return;
            case "array": Schema(schema.GetObject("items"), depth + 1); return;
            case "object":
                if (schema["properties"] is not JsonObject fields || schema["required"] is not JsonArray required ||
                    schema.GetBoolean("additionalProperties", true) || required.Any(n => !fields.ContainsKey(JsonValues.GetText(n))))
                    throw new InvalidDataException("Invalid RPC fields.");
                foreach (var (_, child) in fields)
                    Schema(child as JsonObject ?? throw new InvalidDataException("Invalid RPC field."), depth + 1);
                return;
            default: throw new InvalidDataException("Unsupported RPC schema.");
        }
    }

    internal static bool AllowsAgent(JsonObject access, string role) =>
        access.GetArray("agents").Any(item => JsonValues.GetText(item) == role);

    internal static bool AllowsPlugin(JsonObject access, PluginPackage caller, PluginPackage target) =>
        caller.Signed && target.Signed && access.GetArray("plugins").Any(entry => entry is JsonValue
            ? JsonValues.GetText(entry) switch { "*" => true, "same-signer" => caller.Signer == target.Signer, _ => false }
            : entry.GetString("packageName") == caller.PackageName &&
                entry.GetString("signer").Equals(caller.Signer, StringComparison.OrdinalIgnoreCase));
}

internal sealed partial class PluginRuntime
{
    private async Task<JsonNode?> PluginCall(Invocation caller, JsonObject args, CancellationToken ct)
    {
        var (package, service) = PluginRpc.Parse(args.GetString("url"));
        var target = catalog.Current.FirstOrDefault(item => item.PackageName == package)
            ?? throw new UnauthorizedAccessException("Action unavailable.");
        if (args["input"] is not JsonObject input) throw new ArgumentException("RPC arguments must be an object.");
        var result = await CallService(target, service, args.GetString("method"), input,
            caller.Environment, caller, null, ct, caller.Workspace);
        RequireInvocation(caller);
        return result;
    }

    private async Task<JsonNode?> CallService(PluginPackage target, string service, string method, JsonObject input,
        JsonObject environment, Invocation? caller, string? agent, CancellationToken ct, AgentWorkspace? workspace, AgentAssets? assets = null)
    {
        var preset = environment.GetString("preset");
        RequireScope(target, preset);
        var declaration = target.Manifest.GetObject("actions").GetObject("services").GetObject(service);
        var skill = PluginSkillExports.Service(target, service) ?? throw new UnauthorizedAccessException("Action unavailable.");
        var access = skill.GetObject("access");
        var permitted = caller is null ? agent is not null && PluginRpc.AllowsAgent(access, agent)
            : PluginRpc.AllowsPlugin(access, caller.Package, target);
        if (!permitted || declaration.GetObject("methods")[method] is not JsonObject contract)
            throw new UnauthorizedAccessException("Action unavailable.");
        var chain = caller?.RpcChain ?? (caller is null ? [] : new[] { caller.Package.StorageKey });
        if (chain.Length >= 16 || chain.Contains(target.StorageKey)) throw new InvalidOperationException("Recursive Action call.");
        ToolArguments.Validate(input, contract.GetObject("parameters"));
        var evt = new JsonObject { ["name"] = "actions.call", ["method"] = method,
            ["sender"] = caller?.Package.PackageName, ["agent"] = agent, ["arguments"] = input.DeepClone() };
        var supplied = assets?.SuppliedUrls(input);
        var receives = agent is not null && skill.GetArray("assetResults").Any(item => JsonValues.GetText(item) == method);
        var captured = new HashSet<string>(StringComparer.Ordinal);

        async Task<JsonNode?> Receive(StorageSession session, JsonNode? value, CancellationToken token)
        {
            ToolArguments.ValidateResult(value, contract.GetObject("returns"));
            if (assets is null) throw new UnauthorizedAccessException("This Agent cannot receive Assets.");
            var result = await session.CaptureResults(value, assets.Output, captured, token);
            RequireScope(target, preset);
            if (supplied is not null) captured.UnionWith(supplied);
            assets.Grant(target, result, captured);
            return result;
        }

        var result = await Invoke(new(target, method, evt, (JsonObject)environment.DeepClone(),
            Workspace: workspace, RpcService: service, RpcChain: [.. chain, target.StorageKey],
            Output: assets?.Output, ReceiveAssets: receives ? Receive : null, OpenSuppliedAsset: (url, options) =>
                supplied?.Contains(url) == true ? assets!.Open(url, options) : null), ct);
        RequireScope(target, preset);
        ToolArguments.ValidateResult(result, contract.GetObject("returns"));
        return result;
    }
}
