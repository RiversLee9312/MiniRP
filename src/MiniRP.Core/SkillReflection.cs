using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Project the caller's bound contract. Reference text can describe a member
// but cannot add one, change its schema, or grant access to it.
internal static class SkillReflection
{
    internal sealed class Members
    {
        internal JsonObject[] Actions { get; }
        internal JsonObject[] Hooks { get; }

        internal Members(IEnumerable<JsonObject> actions, IEnumerable<JsonObject> hooks)
        {
            Actions = actions.ToArray();
            Hooks = hooks.ToArray();
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in Actions.Select(action => action.GetString("name")).Concat(Hooks.Select(HookName)))
                if (!SkillNaming.Member(name) || !names.Add(name)) throw new InvalidDataException("Invalid or conflicting Skill member: " + name);
            foreach (var hook in Hooks)
                if (hook["data"] is not JsonObject || hook.GetString("url").Length == 0)
                    throw new InvalidDataException("Missing registered Hook contract: " + HookName(hook));
        }

        internal JsonArray MethodNames() => new(Actions.Select(action => (JsonNode?)JsonValue.Create(action.GetString("name"))).ToArray());
        internal JsonObject HookBindings() => new(Hooks.Select(hook => new KeyValuePair<string, JsonNode?>(
            HookName(hook), hook["url"]?.DeepClone())));

        internal JsonObject Inspect(JsonObject summary, JsonObject? types = null)
        {
            var info = SkillReflection.Inspect(summary, Actions, Hooks);
            var referenced = ReferencedTypes(types);
            if (referenced.Count > 0) info["types"] = referenced;
            return info;
        }

        internal JsonObject ReferencedTypes(JsonObject? types)
        {
            if (types is null) return new();
            var referenced = Actions.SelectMany(action => action.GetArray("typeNames")).Select(item => JsonValues.GetText(item)).ToHashSet(StringComparer.Ordinal);
            return new(types.Where(pair => referenced.Contains(pair.Key)).Select(pair =>
                new KeyValuePair<string, JsonNode?>(pair.Key, pair.Value?.DeepClone())));
        }
    }

    private static string HookName(JsonObject hook)
    {
        var name = hook.GetString("name");
        return name.StartsWith("event:", StringComparison.Ordinal) ? name[6..] : name;
    }

    private static JsonObject Inspect(JsonObject summary, IEnumerable<JsonObject> actions, IEnumerable<JsonObject> hooks)
    {
        var info = summary.DeepClone().AsObject();
        var publicActions = new JsonObject();
        var properties = new JsonObject();
        foreach (var action in actions)
        {
            var name = action.GetString("name");
            if (action.GetBoolean("property"))
            {
                properties[name] = new JsonObject { ["name"] = name, ["description"] = action.GetString("description"),
                    ["signature"] = action.GetString("signature") };
                continue;
            }
            var overloads = action.GetArray("overloads");
            JsonObject? HostTypes(string field) => overloads.Count == 0 ? null : new()
            {
                ["kind"] = "typescript",
                ["overloads"] = new JsonArray(overloads.Select(item => item?[field]?.DeepClone()).ToArray())
            };
            publicActions[name] = NativeSkillContract.OmitAbsent(new()
            {
                ["name"] = name,
                ["description"] = action.GetString("description"),
                ["kind"] = action.GetString("kind", "promise"),
                ["source"] = action["source"]?.DeepClone(),
                ["flow"] = action["flow"]?.DeepClone(),
                ["resultFlow"] = action["resultFlow"]?.DeepClone(),
                ["argTypes"] = action["parameters"]?.DeepClone() ?? HostTypes("args"),
                ["resultType"] = action["returns"]?.DeepClone() ?? HostTypes("result"),
                ["signature"] = action["signature"]?.DeepClone()
            });
        }
        var publicHooks = new JsonObject();
        foreach (var hook in hooks)
        {
            var name = HookName(hook);
            publicHooks[name] = NativeSkillContract.OmitAbsent(new()
            {
                ["name"] = name,
                ["description"] = hook.GetString("description"),
                ["url"] = hook.GetString("url") is { Length: > 0 } href ? SkillUrlValue.Write(href, "hook") : null,
                ["stateType"] = hook["data"]?.DeepClone()
            });
        }
        info["actions"] = publicActions;
        info["hooks"] = publicHooks;
        if (properties.Count > 0) info["properties"] = properties;
        return info;
    }
}
