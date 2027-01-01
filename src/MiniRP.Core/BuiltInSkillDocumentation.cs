using System.Text.Json.Nodes;

namespace MiniRP.Core;

// The live binding determines which members exist. SDK and Roslyn declarations
// supply their types; authored descriptions and examples cannot grant access.
internal sealed class BuiltInSkillDocumentation
{
    private readonly string owner;
    private readonly string clientId;
    private readonly string environment;
    private readonly Dictionary<string, JsonObject> exported;
    private readonly Dictionary<string, JsonObject> imported;
    private readonly JsonObject methods = new();
    private readonly JsonObject fields = new();
    private readonly List<JsonObject> actions = [];
    private readonly List<JsonObject> hooks = [];

    private BuiltInSkillDocumentation(string owner, string environment, SkillDocument? authored)
    {
        this.owner = owner;
        this.environment = environment;
        clientId = SkillTypeCatalog.ClientId(owner, environment);
        var catalog = SkillTypeCatalog.For(owner, environment);
        exported = catalog.Exported.ToDictionary(TypeId, StringComparer.Ordinal);
        imported = catalog.Imported.ToDictionary(TypeId, StringComparer.Ordinal);
        if (authored is null) return;
        foreach (var type in authored.ImportedTypes)
            if (SkillTypeCatalog.VisibleImport(type, environment) && !exported.ContainsKey(TypeId(type)))
                imported.TryAdd(TypeId(type), type.DeepClone().AsObject());
        foreach (var type in SkillTypeCatalog.Project(authored.ExportedTypes.Select(t => t.DeepClone().AsObject()).ToArray(), environment))
            Export(type);
    }

    private static string TypeId(JsonObject type) => type.GetString("id");

    internal static JsonObject AgentAccess(string name)
    {
        var contract = NativeSkillDirectory.Entries.FirstOrDefault(entry => entry.Id == name).Contract;
        IReadOnlyList<string> roles = contract?.AgentRoles ?? name switch
        {
            "PresetEditing" => ["preset"],
            "WorldState" => ["env"],
            _ => AgentRoles.All
        };
        var access = new JsonObject();
        if (roles.Count != 0) access["agents"] = new JsonArray(roles.Select(role => (JsonNode?)JsonValue.Create(role)).ToArray());
        if (contract is not null) access["plugins"] = new JsonArray(contract.Visibility);
        return access;
    }

    internal static byte[] Create(JsonObject metadata, SkillReflection.Members members, string environment,
        SkillDocument? authored = null)
    {
        metadata["version"] = authored?.Metadata.GetInt32("version", 1) ?? 1;
        var projection = new BuiltInSkillDocumentation(metadata.GetString("name"), environment, authored);
        foreach (var member in members.Actions)
        {
            var name = member.GetString("name");
            if (member.GetBoolean("property"))
            {
                var field = member["field"]?.DeepClone().AsObject()
                    ?? throw new InvalidDataException($"Missing SDK field declaration for {projection.owner}.{name}.");
                projection.fields[name] = projection.Visible(field);
                continue;
            }
            var notes = authored?.Actions.FirstOrDefault(row => row.GetString("name") == name);
            projection.Action(name, member, notes);
        }
        foreach (var hook in members.Hooks)
        {
            var name = hook.GetString("name");
            if (name.StartsWith("event:", StringComparison.Ordinal)) name = name[6..];
            projection.Hook(name, hook, authored?.Hooks.FirstOrDefault(row => row.GetString("name") == name));
        }
        projection.Client(metadata.GetString("summary"));
        var references = projection.actions.SelectMany(action => action.GetObject("presentation"))
            .Select(pair => JsonValues.GetText(pair.Value)).ToHashSet(StringComparer.Ordinal);
        var cards = authored?.Cards.Where(card => references.Contains(card.GetString("id")) || card.GetBoolean("showable"));
        return SkillDocumentation.Create(metadata, projection.actions, projection.hooks,
            projection.exported.Values, projection.imported.Values, cards);
    }

    private JsonObject Visible(JsonObject declaration)
    {
        declaration["availableIn"] = new JsonArray(environment);
        if (declaration["example"] is JsonObject examples)
            examples.Remove(environment == "codemode" ? "plugin" : "codemode");
        return declaration;
    }

    private void Export(JsonObject type)
    {
        var id = TypeId(type);
        if (exported.TryAdd(id, type)) imported.Remove(id);
    }

    private string Reference(string id)
    {
        if (!exported.ContainsKey(id)) imported.TryAdd(id, new JsonObject { ["id"] = id });
        return id;
    }

    private JsonObject? NativeTypes(string name)
    {
        foreach (var native in NativeSkillDirectory.Entries)
        {
            var communication = environment == "codemode" && native.CommunicationActions.Contains(name, StringComparer.Ordinal);
            if (AgentSkill.ProjectedOwnerName(native.Id, communication) != owner ||
                native.DescribeTypes(name, clientId[..clientId.LastIndexOf('.')]) is not { } member)
                continue;
            foreach (var (_, type) in member.GetObject("types"))
            {
                var declaration = Visible(type!.AsObject());
                foreach (var (_, overloads) in declaration.GetObject("methods"))
                    foreach (var method in overloads!.AsArray().OfType<JsonObject>()) Visible(method);
                Export(declaration);
            }
            foreach (var id in member.GetArray("imports")) Reference(JsonValues.GetText(id));
            return member;
        }
        return null;
    }

    private void Client(string summary)
    {
        // Do not reintroduce denied members via the SDK's client interfaces.
        foreach (var (id, type) in exported)
        {
            var name = SkillSdkTypeIds.Symbol(id);
            if (id != clientId && name != "Agent" + owner && name != "Plugin" + owner &&
                (owner, name) is not (("Assets", "AgentAssetIO") or ("ContainerFS", "AgentContainerOverrides")
                    or ("Ripgrep", "CheckpointRipgrep"))) continue;
            foreach (var pair in type.GetObject("methods").ToArray())
                if (!methods.ContainsKey(pair.Key)) type.GetObject("methods").Remove(pair.Key);
            foreach (var pair in type.GetObject("fields").ToArray())
                if (!fields.ContainsKey(pair.Key)) type.GetObject("fields").Remove(pair.Key);
        }
        if (methods.Count == 0 && fields.Count == 0) return;
        var client = exported.GetValueOrDefault(clientId) ?? new JsonObject
        {
            ["id"] = clientId, ["kind"] = "interface", ["desc"] = summary
        };
        if (client.GetString("kind") == "alias" || imported.ContainsKey(clientId))
            throw new InvalidDataException($"Conflicting Skill client type {owner}.");
        client["methods"] = methods;
        client["fields"] = fields;
        exported[clientId] = Visible(client);
    }

    private void Action(string name, JsonObject member, JsonObject? notes)
    {
        var description = notes?.GetString("desc") ?? member.GetString("description");
        if (string.IsNullOrWhiteSpace(description)) description = $"Call {owner}.{name}.";
        var streaming = member.GetString("kind") == "stream";
        var overloads = member.GetArray("overloads");
        var signatures = new JsonArray();
        JsonArray arguments;
        string result;
        if (overloads.Count != 0)
        {
            foreach (var overload in overloads)
            {
                var method = overload?["doc"]?.DeepClone().AsObject()
                    ?? throw new InvalidDataException($"Missing SDK method declaration for {owner}.{name}.");
                if (string.IsNullOrWhiteSpace(method.GetObject("example").GetString(environment)))
                {
                    var parameters = string.Join(", ", method.GetArray("arguments")
                        .Select(arg => (arg.GetBoolean("rest") ? "..." : "") + arg.GetString("name")));
                    method["example"] = Example(name, parameters, streaming, member.GetString("kind") == "sync");
                }
                signatures.AddNode(Visible(method));
            }
            arguments = signatures[0]!.GetArray("arguments").DeepClone().AsArray();
            result = overloads[0].GetString("result");
        }
        else
        {
            var native = NativeTypes(name);
            var schema = member.GetObject("parameters");
            var input = native?.GetString("input") ?? CodeMode.TypeOf(schema, reference: Reference);
            result = native?.GetString("result") ??
                (member["returns"].GetString("type") == "null" ? "void" : CodeMode.TypeOf(member["returns"], reference: Reference));
            arguments = Arguments(schema, input, notes);
            var optional = schema["oneOf"] is null && schema.GetArray("required").Count == 0;
            var wrapper = member.GetString("flow") switch
            {
                "state" => Reference(SkillSdkTypeIds.StateFlow), "shared" => Reference(SkillSdkTypeIds.SharedFlow),
                _ => streaming ? "AsyncIterable" : "Promise"
            };
            var example = notes?.GetObject("example").GetString(environment);
            signatures.AddNode(Visible(new JsonObject
            {
                ["static"] = false, ["desc"] = description,
                ["example"] = string.IsNullOrWhiteSpace(example) ? Example(name, optional ? "" : "args", streaming)
                    : new JsonObject { [environment] = example },
                ["arguments"] = new JsonArray(new JsonObject
                {
                    ["name"] = "args", ["type"] = input, ["desc"] = $"Input record for {name}.", ["optional"] = optional
                }),
                ["result"] = new JsonObject { ["type"] = $"{wrapper}<{result}>", ["desc"] = $"Return value of {name}." }
            }));
        }
        methods.Add(name, signatures);
        var action = signatures[0]!.DeepClone().AsObject();
        action.Remove("static");
        action.Remove("typeParameters");
        action["name"] = name;
        action["title"] = notes?.GetString("title") ?? name;
        action["kind"] = streaming ? "stream" : "action";
        action["desc"] = signatures.Count > 1 || signatures[0]!["typeParameters"] is not null
            ? $"{description}\nSee exportedTypes/{clientId} → methods.{name} for complete signatures." : description;
        action["arguments"] = arguments;
        action.GetObject("result")["type"] = result;
        action.GetObject("result")["desc"] = notes?.GetObject("result").GetString("desc",
            action.GetObject("result").GetString("desc")) ?? (streaming ? $"One item emitted by {name}." : $"Result of {name}.");
        foreach (var key in new[] { "summary", "presentation", "assetResult" })
            if (notes?[key] is { } value) action[key] = value.DeepClone();
        if (notes?.GetObject("example").GetString(environment) is { Length: > 0 } authoredExample)
            action["example"] = new JsonObject { [environment] = authoredExample };
        actions.Add(action);
    }

    private JsonObject Example(string name, string parameters, bool streaming, bool synchronous = false)
    {
        var call = $"api.{owner}.{name}({parameters})";
        return new JsonObject
        {
            [environment] = streaming ? $"for await (const item of {call}) {{ console.log(item); break; }}"
                : synchronous ? call : "await " + call
        };
    }

    private JsonArray Arguments(JsonObject schema, string input, JsonObject? notes)
    {
        if (schema["oneOf"] is JsonArray)
            return new JsonArray(new JsonObject
            {
                ["name"] = "args", ["type"] = input, ["optional"] = false,
                ["desc"] = "Supply one complete input variant."
            });
        var fields = exported.GetValueOrDefault(input).GetObject("fields");
        var required = schema.GetArray("required").Select(value => JsonValues.GetText(value)).ToHashSet(StringComparer.Ordinal);
        var result = new JsonArray();
        foreach (var (name, parameter) in schema.GetObject("properties"))
        {
            var note = notes?.GetArray("arguments").FirstOrDefault(item => item.GetString("name") == name);
            var field = fields.GetObject(name);
            var desc = note.GetString("desc", parameter.GetString("description", field.GetString("desc", $"Value for {name}.")));
            result.AddNode(new JsonObject
            {
                ["name"] = name, ["type"] = field["type"] is { } declared
                    ? JsonValues.GetText(declared) : CodeMode.TypeOf(parameter, reference: Reference),
                ["desc"] = desc, ["optional"] = !required.Contains(name)
            });
        }
        return result;
    }

    private void Hook(string name, JsonObject member, JsonObject? notes)
    {
        var type = NativeTypes(name)?.GetString("result") ?? CodeMode.TypeOf(member["data"], reference: Reference);
        var description = notes?.GetString("desc") ?? member.GetString("description");
        if (string.IsNullOrWhiteSpace(description)) description = $"Receive {owner}.{name} events.";
        fields.Add(name, Visible(new JsonObject
        {
            ["type"] = $"{Reference(SkillSdkTypeIds.HookField)}<{type}>", ["static"] = false, ["readonly"] = true, ["optional"] = false,
            ["desc"] = description
        }));
        hooks.Add(Visible(new JsonObject
        {
            ["name"] = name, ["type"] = type, ["summary"] = notes?.GetString("summary") ?? description,
            ["desc"] = description,
            ["example"] = new JsonObject { [environment] = notes?.GetObject("example").GetString(environment,
                $"await api.{owner}.{name}.next()") ?? $"await api.{owner}.{name}.next()" }
        }));
    }
}
