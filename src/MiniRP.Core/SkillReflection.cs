using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Project the caller's bound contract. Reference text can describe a member
// but cannot add one, change its schema, or grant access to it.
internal static class SkillReflection
{
    internal static JsonObject Inspect(JsonObject summary, IEnumerable<JsonObject> actions, IEnumerable<JsonObject> hooks)
    {
        var info = summary.DeepClone().AsObject();
        var publicActions = new JsonObject();
        foreach (var action in actions)
        {
            if (action.GetBoolean("property")) continue;
            var name = action.GetString("name");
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
                ["argTypes"] = action["parameters"]?.DeepClone() ?? HostTypes("args"),
                ["resultType"] = action["returns"]?.DeepClone() ?? HostTypes("result"),
                ["signature"] = action["signature"]?.DeepClone()
            });
        }
        var publicHooks = new JsonObject();
        foreach (var hook in hooks)
        {
            var name = hook.GetString("name");
            if (name.StartsWith("event:", StringComparison.Ordinal)) name = name[6..];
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
        return info;
    }
}
