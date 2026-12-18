using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

// The signed document uses URL objects and local callback bindings. Routing
// keeps canonical addresses internally after the verified document is decoded.
internal static class PluginManifestEncoding
{
    internal static JsonObject Encode(JsonObject routing) => Convert(routing, encode: true, legacyDraft: true);

    internal static JsonObject Decode(JsonObject document, bool legacyDraft = false) => Convert(document, encode: false, legacyDraft);

    private static JsonObject Convert(JsonObject source, bool encode, bool legacyDraft)
    {
        var manifest = (JsonObject)source.DeepClone();
        var owner = manifest.GetString("packageName");
        JsonNode URL(JsonNode? node, string kind)
        {
            var href = node is JsonValue value && legacyDraft && value.TryGetValue<string>(out var old)
                ? kind switch
                {
                    "web" => WebUrl.Parse(old)?.Href ?? throw new InvalidDataException("Invalid network origin."),
                    "hook" => PluginActions.Parse(old).Url,
                    "asset" when old.StartsWith("minichat://assets/", StringComparison.Ordinal) => "minirp" + old["minichat".Length..],
                    _ => old
                }
                : SkillUrlValue.Read(node, kind);
            var typed = SkillUrlValue.Write(href, kind);
            if (encode) return typed;
            if (kind == "web")
            {
                var origin = new Uri(href, UriKind.Absolute);
                if (origin.PathAndQuery != "/" || origin.Fragment.Length != 0)
                    throw new InvalidDataException("Network access must declare exact HTTP(S) origins.");
                href = origin.GetLeftPart(UriPartial.Authority);
            }
            return JsonValue.Create(href)!;
        }

        void Field(JsonObject row, string key, string kind)
        {
            if (row.ContainsKey(key)) row[key] = URL(row[key], kind);
        }

        string CallbackId(JsonNode? node)
        {
            if (node is JsonObject { Count: 1 } local && local["handler"] is JsonValue handler && handler.TryGetValue<string>(out var id))
                return PluginPackage.Identifier(id);
            if (legacyDraft && node is JsonValue value && value.TryGetValue<string>(out var old))
            {
                var target = PluginActions.Parse(old);
                if (target.Package == owner && target.Kind != "events") return target.Id;
            }
            throw new InvalidDataException("Expected a local handler binding owned by this plugin.");
        }

        JsonNode Callback(JsonNode? node)
        {
            var handler = CallbackId(node);
            return encode ? new JsonObject { ["handler"] = handler } : JsonValue.Create($"minirp://hooks/{owner}/{handler}")!;
        }

        foreach (var (key, kind) in new[] { ("agentTemplates", "asset"), ("network", "web") })
            if (manifest[key] is JsonArray items)
                for (var i = 0; i < items.Count; i++) items[i] = URL(items[i], kind);

        foreach (var skill in manifest.GetArray("skills").OfType<JsonObject>())
        {
            Field(skill, "service", "action");
            Field(skill, "documentation", "asset");
        }
        foreach (var row in PluginPackage.Settings(manifest.GetArray("settings")))
        {
            Field(row, "assetUrl", "asset");
            var builtInSymbol = owner == "minirp.base" && row["icon"] is JsonValue icon &&
                icon.TryGetValue<string>(out var symbol) && !symbol.Contains("://", StringComparison.Ordinal);
            if (!builtInSymbol) Field(row, "icon", "asset");
            if (row.ContainsKey("url"))
                row["url"] = owner == "minirp.base" ? URL(row["url"], "hook") : Callback(row["url"]);
        }
        foreach (var row in manifest.GetArray("stateEntries").OfType<JsonObject>())
            if (row.ContainsKey("onChange")) row["onChange"] = Callback(row["onChange"]);
        foreach (var row in manifest.GetArray("assets").Concat(manifest.GetArray("attachments")).OfType<JsonObject>())
        {
            Field(row, "changeEvent", "hook");
            if (row.ContainsKey("handler")) row["handler"] = Callback(row["handler"]);
        }
        if (manifest["hooks"] is { } hooks)
            manifest["hooks"] = Bindings(hooks, Lifecycle, Callback);
        if (manifest["actions"] is JsonObject actions && actions["subscriptions"] is { } subscriptions)
            actions["subscriptions"] = Bindings(subscriptions, value => URL(value, "hook"), Listener);
        return manifest;

        JsonNode Lifecycle(JsonNode? value)
        {
            if (legacyDraft && value is JsonValue text && text.TryGetValue<string>(out var name) &&
                !name.StartsWith("minirp://", StringComparison.Ordinal) && PluginRuntime.ExportsLifecycle(name))
                value = JsonValue.Create(PluginActions.SystemUrl(name));
            var url = URL(value, "hook");
            var href = encode ? url.GetString("href") : JsonValues.GetText(url);
            return PluginRuntime.ExportsLifecycle(href) ? url :
                throw new InvalidDataException("Expected a registered host lifecycle Hook.");
        }

        JsonNode Listener(JsonNode? value)
        {
            if (value is not JsonObject { Count: 2 } listener)
                throw new InvalidDataException("Expected a local listener Action.");
            return new JsonObject { ["service"] = URL(listener["service"], "action"), ["method"] = JsonValues.Clone(listener["method"]) };
        }

        JsonNode Bindings(JsonNode node, Func<JsonNode?, JsonNode> sourceUrl, Func<JsonNode?, JsonNode> target)
        {
            IEnumerable<(JsonNode? Source, JsonNode? Target)> fields = node switch
            {
                JsonObject obj when legacyDraft => obj.Select(pair => ((JsonNode?)JsonValue.Create(pair.Key), pair.Value)),
                JsonArray array => array.Select(item => item is JsonObject { Count: 2 } binding
                    ? (binding["source"], binding["target"]) : throw new InvalidDataException("Invalid Hook binding.")),
                _ => throw new InvalidDataException("Expected a list of structured Hook bindings.")
            };
            if (encode) return new JsonArray(fields.Select(field => (JsonNode)new JsonObject
                { ["source"] = sourceUrl(field.Source), ["target"] = target(field.Target) }).ToArray());
            var bindings = new JsonObject();
            foreach (var field in fields)
            {
                var href = JsonValues.GetText(sourceUrl(field.Source));
                if (bindings.ContainsKey(href)) throw new InvalidDataException("Duplicate Hook binding.");
                bindings[href] = target(field.Target);
            }
            return bindings;
        }
    }
}
