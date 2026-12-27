using System.Runtime.CompilerServices;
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
                    !SkillNaming.Member(name) || methods.ContainsKey(name))
                    throw new InvalidDataException("Expected a readonly Hook event source.");
                Schema(HookData(hook), 0);
            }
            foreach (var (name, method) in methods)
            {
                PluginPackage.Handler(name);
                if (!SkillNaming.Member(name) || method is not JsonObject declaration ||
                    declaration.Any(field => field.Key is not ("signature" or "description" or "parameters" or "returns" or "kind")) ||
                    declaration.ContainsKey("kind") && declaration.GetString("kind") != "stream" ||
                    declaration["returns"] is not JsonObject ||
                    method.GetString("signature").Length is 0 or > 4096 ||
                    method.GetObject("parameters").GetString("type") != "object" || method.GetObject("parameters").ContainsKey("format"))
                    throw new InvalidDataException("Invalid RPC method.");
                Schema(method.GetObject("parameters"), 0);
                Schema(method.GetObject("returns"), 0);
            }
        }
        PluginSkillExports.Validate(manifest);
    }

    private static readonly Lazy<JsonObject> EventTypes = new(() => JsonValues.ParseObject(PluginRuntime.Resource("MiniRP.SkillEventTypes.json")));
    internal static JsonObject AssetChangedEventSchema => EventTypes.Value.GetObject("AssetChangedEvent");

    internal static JsonObject HookData(JsonObject hook)
    {
        if (hook["data"] is JsonObject data) return data;
        // The prior compiler omitted the schema specifically for the SDK Asset
        // change event. Resolve that signed legacy declaration to its contract.
        if (!hook.ContainsKey("data") && string.Concat(hook.GetString("signature").Where(character => !char.IsWhiteSpace(character)))
            .Contains("HookField<AssetChangedEvent>", StringComparison.Ordinal)) return AssetChangedEventSchema;
        throw new InvalidDataException("A Hook needs a registered state schema.");
    }

    internal static void ValidateAccess(JsonObject access)
    {
        if ((!access.ContainsKey("agents") && !access.ContainsKey("plugins")) ||
            access.Any(item => item.Key switch
            {
                "agents" or "plugins" => item.Value is not JsonArray { Count: > 0 },
                "visibility" => JsonValues.GetText(item.Value) is not ("private" or "protected" or "public"),
                _ => true
            }))
            throw new InvalidDataException("Each Skill requires an explicit caller policy.");
        foreach (var role in access.GetArray("agents"))
        {
            // Previously signed plugins may declare retired roles. No live Agent
            // uses them, so historical grants cannot match a caller.
            var legacy = JsonValues.GetText(role);
            if (legacy != "title" && !AgentRoles.Retired.Contains(legacy) && !AgentTemplate.Roles.Contains(legacy))
                throw new InvalidDataException("Unsupported Agent role.");
        }
        foreach (var plugin in access.GetArray("plugins"))
        {
            if (plugin is JsonValue && JsonValues.GetText(plugin) is "*" or "same-signer" or "private" or "protected" or "public") continue;
            if (plugin is not JsonObject { Count: 2 }) throw new InvalidDataException("Expected a signed plugin identity.");
            PluginPackage.PackageIdentifier(plugin.GetString("packageName"));
            var signer = plugin.GetString("signer");
            if (signer.Length != 64 || !signer.All(char.IsAsciiHexDigit))
                throw new InvalidDataException("The plugin identity requires the signer's SHA-256 fingerprint.");
        }
    }

    internal static void Schema(JsonObject schema, int depth, bool native = false)
    {
        if (depth > 12) throw new InvalidDataException("RPC schema is too deep.");
        var type = schema.GetString("type");
        // Some native State values contain arbitrary JSON, such as exec results.
        if (native && type == "json" && schema.Count == 1) return;
        if (schema.ContainsKey("oneOf"))
        {
            if (type != "object" || schema.Count != 2 || schema["oneOf"] is not JsonArray { Count: >= 2 and <= 32 } alternatives)
                throw new InvalidDataException("Expected 2 to 32 RPC object variants.");
            var variants = alternatives.Select(item => item is JsonObject branch && branch.GetString("type") == "object" &&
                !branch.ContainsKey("oneOf") && !branch.ContainsKey("format") ? branch : throw new InvalidDataException("Expected a closed RPC object.")).ToArray();
            foreach (var variant in variants) Schema(variant, depth + 1, native);
            var tagged = variants[0].GetArray("required").Select(item => JsonValues.GetText(item)).Any(field =>
            {
                var values = new List<JsonNode>();
                foreach (var variant in variants)
                {
                    if (!variant.GetArray("required").Any(key => JsonValues.GetText(key) == field) ||
                        variant.GetObject("properties").GetObject(field)["const"] is not { } tag ||
                        values.Any(value => JsonNode.DeepEquals(value, tag))) return false;
                    values.Add(tag);
                }
                return true;
            });
            if (!tagged && !variants.All(branch => branch.GetArray("required").Any(field =>
                variants.All(peer => peer == branch || !peer.GetObject("properties").ContainsKey(JsonValues.GetText(field))))))
                throw new InvalidDataException("RPC variants require distinct literal tags or mutually exclusive required fields.");
            return;
        }
        if (schema.ContainsKey("const") && (type is not ("string" or "number" or "boolean") ||
            !ToolArguments.Matches(schema["const"], type))) throw new InvalidDataException("Invalid RPC literal.");
        if (schema.ContainsKey("enum"))
        {
            if (type is not ("string" or "number" or "boolean") || schema.Count != 2 ||
                schema["enum"] is not JsonArray { Count: >= 2 and <= 32 } literals || literals.Any(value => !ToolArguments.Matches(value, type)) ||
                literals.Select(JsonValues.Serialize).Distinct(StringComparer.Ordinal).Count() != literals.Count)
                throw new InvalidDataException("Invalid RPC literal union.");
            return;
        }
        if (schema.GetString("format") is "blob" or "bytes" or "buffer")
        {
            if (type != "object" || schema.Count != 2) throw new InvalidDataException("Invalid RPC binary format.");
            return;
        }
        if (schema.GetString("format") == "action-flow")
        {
            if (type != "object" || schema.Count != 4 || schema.GetString("flow") is not ("state" or "shared") ||
                schema["item"] is not JsonObject item)
                throw new InvalidDataException("Invalid Flow Action result schema.");
            Schema(item, depth + 1, native);
            return;
        }
        if (schema.GetString("format") == "action-task")
        {
            if (type != "object" || schema["version"] is not JsonValue versionValue ||
                !versionValue.TryGetValue<int>(out var schemaVersion) || schemaVersion != SkillTaskContract.Version ||
                schema.Any(item => item.Key is not ("type" or "format" or "version" or "valueTask" or "state" or "controller")))
                throw new InvalidDataException("Invalid task Action result schema.");
            var valueTask = false;
            if (schema.ContainsKey("valueTask"))
            {
                if (schema["valueTask"] is not JsonValue flag || !flag.TryGetValue<bool>(out valueTask))
                    throw new InvalidDataException("Invalid ValueTask marker.");
            }
            if (schema.ContainsKey("state"))
            {
                if (!valueTask || schema["state"] is not JsonObject state)
                    throw new InvalidDataException("Only a ValueTask result can declare a State schema.");
                Schema(state, depth + 1, native);
            }
            else if (valueTask)
                throw new InvalidDataException("A ValueTask result requires a State schema.");
            if (schema.ContainsKey("controller"))
            {
                if (schema["controller"] is not JsonObject controller)
                    throw new InvalidDataException("Invalid task controller schema.");
                if (valueTask && !controller.ContainsKey(SkillTaskContract.CancelName))
                    throw new InvalidDataException("A task controller requires cancel.");
                TaskController(controller, depth + 1, native);
            }
            else if (valueTask)
                throw new InvalidDataException("A ValueTask result requires a controller schema.");
            return;
        }
        if (schema.GetString("format") == "typed-url")
        {
            if (type != "object" || schema.Count != 3 || !SkillUrlValue.IsKind(schema.GetString("kind")))
                throw new InvalidDataException("Invalid structured URL type.");
            return;
        }
        if (schema.ContainsKey("format") &&
            !(native && type == "string" && schema.GetString("format") == "flow-argument"))
            throw new InvalidDataException("Invalid RPC format.");
        var size = type switch
        {
            "array" => 2,
            "object" => 4,
            _ => 1 + (schema.ContainsKey("format") ? 1 : 0) + (schema.ContainsKey("const") ? 1 : 0)
        };
        if (schema.Count != size) throw new InvalidDataException("Unexpected RPC schema fields.");
        switch (type)
        {
            case "string" or "number" or "integer" or "boolean" or "null": return;
            case "array": Schema(schema.GetObject("items"), depth + 1, native); return;
            case "object":
                if (schema["properties"] is not JsonObject fields || fields.Any(f => !SkillNaming.Field(f.Key)) ||
                    schema["required"] is not JsonArray required ||
                    schema.GetBoolean("additionalProperties", true) ||
                    required.Any(n => n?.GetValueKind() != System.Text.Json.JsonValueKind.String || !fields.ContainsKey(JsonValues.GetText(n))) ||
                    required.Select(n => JsonValues.GetText(n)).Distinct(StringComparer.Ordinal).Count() != required.Count)
                    throw new InvalidDataException("Invalid RPC fields.");
                foreach (var (_, child) in fields)
                    Schema(child as JsonObject ?? throw new InvalidDataException("Invalid RPC field."), depth + 1, native);
                return;
            default: throw new InvalidDataException("Unsupported RPC schema.");
        }
    }

    internal static void TaskController(JsonObject controller, int depth, bool native)
    {
        if (depth > 12 || controller.Count is 0 or > 64 || !controller.ContainsKey(SkillTaskContract.CancelName))
            throw new InvalidDataException("A task controller requires cancel and at most 64 members.");
        foreach (var (name, node) in controller)
        {
            if (!SkillNaming.Member(name) || name is SkillTaskContract.WatchName or SkillTaskContract.HistoryName ||
                node is not JsonObject descriptor || descriptor.Count != 2 ||
                !descriptor.ContainsKey("parameters") || !descriptor.ContainsKey("returns") ||
                descriptor["parameters"] is not JsonObject parameters || descriptor["returns"] is not JsonObject returns ||
                parameters.GetString("type") != "object" || parameters.ContainsKey("format"))
                throw new InvalidDataException("Invalid task controller member: " + name);
            Schema(parameters, depth + 1, native);
            Schema(returns, depth + 1, native);
            if (name == SkillTaskContract.CancelName &&
                !SkillTaskContract.Same(descriptor, SkillTaskContract.CancelDescriptor()))
                throw new InvalidDataException("The task cancel controller member uses the standard contract.");
        }
    }

    internal static bool AllowsAgent(JsonObject access, string role, PluginPackage? owner = null,
        PrincipalGroup? creator = null)
    {
        if (!access.GetArray("agents").Any(item => JsonValues.GetText(item) == role)) return false;
        if (!access.ContainsKey("visibility")) return true;
        return access.GetString("visibility") switch
        {
            "public" => true,
            "protected" => owner is not null && (owner.Signed || owner.BuiltIn) &&
                creator is { } group && group != PrincipalGroup.Host && group == PrincipalGroup.Plugin(owner),
            _ => false
        };
    }

    internal static bool AllowsPlugin(JsonObject access, PluginPackage caller, PluginPackage target) =>
        caller.Signed && target.Signed &&
        (!access.ContainsKey("visibility") || PrincipalAccess.Plugin(target).Allows(access.GetString("visibility"), PrincipalAccess.Plugin(caller))) &&
        access.GetArray("plugins").Any(entry => entry is JsonValue
            ? JsonValues.GetText(entry) switch
            {
                "*" => true,
                "private" or "protected" or "public" => PrincipalAccess.Plugin(target)
                    .Allows(JsonValues.GetText(entry), PrincipalAccess.Plugin(caller)),
                "same-signer" => caller.Signer == target.Signer &&
                    (caller.GroupId == target.GroupId || !caller.Manifest.ContainsKey("groupId") && !target.Manifest.ContainsKey("groupId")),
                _ => false
            }
            : entry.GetString("packageName") == caller.PackageName &&
                entry.GetString("signer").Equals(caller.Signer, StringComparison.OrdinalIgnoreCase));
}

internal sealed partial class PluginRuntime
{
    private async Task<JsonNode?> PluginCall(Invocation caller, JsonObject args, Action<JsonObject> issueTask, CancellationToken ct)
    {
        var (package, service) = PluginRpc.Parse(SkillUrlValue.Read(args["url"], "action"));
        var target = catalog.Current.FirstOrDefault(item => item.PackageName == package)
            ?? throw new UnauthorizedAccessException("Action unavailable.");
        if (args["input"] is not JsonObject input) throw new ArgumentException("RPC arguments must be an object.");
        var result = await CallService(target, service, args.GetString("method"), input,
            caller.Environment, caller, null, ct, caller.Workspace, issueTask: issueTask);
        RequireInvocation(caller);
        return result;
    }

    private Task<JsonNode?> PluginStreamRequest(Invocation caller, ActionStreams streams, string method, JsonObject args)
    {
        var id = args.GetInt32("id");
        if (method == "actions.streamClose" && args.Count == 1) return streams.Close(id);
        if (method == "actions.streamNext")
        {
            if (args.Count == 1) return streams.Next(id, null);
            if (args.Count == 4 && args["input"] is JsonObject input)
            {
                var (package, service) = PluginRpc.Parse(SkillUrlValue.Read(args["url"], "action"));
                var target = catalog.Current.FirstOrDefault(item => item.PackageName == package) ??
                    throw new UnauthorizedAccessException("Action unavailable.");
                return streams.Next(id, token => StreamService(target, service, args.GetString("method"), input,
                    caller.Environment, caller, null, caller.Workspace, null, token));
            }
        }
        throw new ArgumentException("Invalid streaming Action request.");
    }

    // Only the trusted Agent projection can supply these turn-local capabilities.
    private sealed record AgentProjection(string Id, JsonArray Methods,
        Func<AssetContent, string, CancellationToken, Task<JsonObject>>? Present,
        AgentAssets.ResearchScope? Research);

    private sealed record ServiceCall(Invocation Invocation, JsonObject Result, string? Native = null);

    private async Task<JsonNode?> CallService(PluginPackage target, string service, string method, JsonObject input,
        JsonObject environment, Invocation? caller, string? agent, CancellationToken ct, AgentWorkspace? workspace, AgentAssets? assets = null,
        AgentProjection? projection = null, Action<JsonObject>? issueTask = null)
    {
        ct.ThrowIfCancellationRequested();
        var binding = BindServiceCall(target, service, method, input, environment, caller, agent, workspace, assets, projection, stream: false);
        if (binding.Native is { } operation)
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var lease = TrackInvocation(binding.Invocation, cancellation);
            using var scope = binding.Invocation.Execution.Enter(cancellation.Token);
            var nativeEnvironment = binding.Invocation.Environment;
            if (binding.Invocation.Caller is { Kind: "agent" } callerAgent)
            {
                nativeEnvironment = (JsonObject)nativeEnvironment.DeepClone();
                nativeEnvironment["_agent_execution"] = callerAgent.Describe();
            }
            return await InvokeHarnessAction(target, service, operation, nativeEnvironment, input, cancellation.Token);
        }
        var result = await Invoke(binding.Invocation, ct);
        RequireInvocation(binding.Invocation);
        ToolArguments.ValidateResult(result, binding.Result);
        if (issueTask is not null && binding.Invocation.TaskReturn is { } taskReturn)
            foreach (var reference in SkillTaskContract.References(result, taskReturn))
                issueTask(reference);
        return result;
    }

    private async IAsyncEnumerable<JsonNode> StreamService(PluginPackage target, string service, string method, JsonObject input,
        JsonObject environment, Invocation? caller, string? agent, AgentWorkspace? workspace, AgentAssets? assets,
        [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var binding = BindServiceCall(target, service, method, input, environment, caller, agent, workspace, assets, null, stream: true);
        await foreach (var item in RunScript(binding.Invocation, binary: false, token))
        {
            RequireInvocation(binding.Invocation);
            if (caller is not null) RequireInvocation(caller);
            ValidatePluginResult(item.Value, binding.Result);
            yield return item.Value!;
        }
    }

    private ServiceCall BindServiceCall(PluginPackage target, string service, string method, JsonObject input,
        JsonObject environment, Invocation? caller, string? agent, AgentWorkspace? workspace, AgentAssets? assets,
        AgentProjection? projection, bool stream)
    {
        var preset = environment.GetString("preset");
        RequireScope(target, preset);
        var declaration = target.Manifest.GetObject("actions").GetObject("services").GetObject(service);
        var skill = PluginSkillExports.Service(target, service) ?? throw new UnauthorizedAccessException("Action unavailable.");
        var access = skill.GetObject("access");
        var permitted = caller is null ? agent is not null && PluginRpc.AllowsAgent(access, agent, target, HarnessExecution.AgentGroup)
            : PluginRpc.AllowsPlugin(access, caller.Package, target);
        if (!permitted || declaration.GetObject("methods")[method] is not JsonObject endpoint ||
            target.BuiltIn != (projection is not null) || projection is not null &&
            (caller is not null || !projection.Methods.Any(item => item.GetObject("function").GetString("name") == method)))
            throw new UnauthorizedAccessException("Action unavailable.");
        if (stream != (endpoint.GetString("kind") == "stream"))
            throw new ArgumentException("Use the registered return shape for this Action.");
        var chain = caller?.RpcChain ?? (caller is null ? [] : new[] { caller.Package.StorageKey });
        if (chain.Length >= 16 || chain.Contains(target.StorageKey)) throw new InvalidOperationException("Recursive Action call.");
        var upstream = caller?.Execution ?? HarnessExecution.Current ??
            HarnessExecution.Agent(JsonValues.Serialize(new JsonArray(preset, environment.GetString("room"), environment.GetString("chat"), agent)), agent!);
        if (projection is not null && endpoint.GetString("hostAction") is { Length: > 0 } operation)
        {
            var native = new Invocation(target, operation, new(), environment, SkillSource: service, Upstream: upstream);
            return new(native, new(), operation);
        }
        var contract = projection is null ? endpoint : BaseGuides.Value[service].Methods[method];
        ToolArguments.Validate(input, contract.GetObject("parameters"));
        var evt = projection is null
            ? new JsonObject { ["name"] = "actions.call", ["method"] = method }
            : new JsonObject { ["name"] = "skill.tool", ["skill"] = projection.Id, ["tool"] = method };
        evt["arguments"] = input.DeepClone();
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

        AssetContent? OpenSupplied(string url, JsonObject options)
        {
            var content = supplied?.Contains(url) == true ? assets!.Open(url, options) :
                projection?.Present is not null ? assets?.Development?.OpenPublicAsset(url, options) : null;
            if (content is null || projection?.Present is null || !input.ContainsKey("mime") ||
                !contract.GetObject("parameters").GetObject("properties").ContainsKey("mime")) return content;
            // A type override affects only this invocation's authorized handle.
            return content with { MimeType = MessageAttachments.Mime(input) };
        }

        var handler = projection is null ? method : target.Bind(endpoint.GetString("handler"));
        var result = contract.GetObject("returns");
        var invocation = new Invocation(target, handler, evt, (JsonObject)environment.DeepClone(),
            Upstream: upstream, SkillSource: projection is null ? null : service,
            PresentAsset: projection?.Present, Research: projection?.Research,
            Workspace: workspace, AssetOwner: caller?.Package, RpcService: projection is null ? service : null,
            RpcChain: [.. chain, target.StorageKey], Output: assets?.Output, ReceiveAssets: receives ? Receive : null,
            OpenSuppliedAsset: OpenSupplied)
        {
            StreamAction = stream,
            TaskReturn = !stream && SkillTaskContract.HasReferences(result) ? result : null
        };
        return new(invocation, result);
    }

    private static void ValidatePluginResult(JsonNode? value, JsonObject schema)
    {
        ToolArguments.ValidateResult(value, schema);
        if (SkillTaskContract.HasReferences(schema) && SkillTaskContract.References(value, schema).Any())
            throw new UnauthorizedAccessException("A streaming plugin Action cannot return a host task reference.");
    }
}
