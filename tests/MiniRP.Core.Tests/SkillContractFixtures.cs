using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MiniRP.Core.Tests;

// Construct the same public rows a plugin author ships. No generated wire
// contract or dispatch key is supplied by the test fixtures.
internal static class SkillContractFixtures
{
    internal static JsonObject Metadata(string name, string summary, JsonObject? access = null) => new()
    {
        ["name"] = name, ["title"] = name, ["summary"] = summary, ["version"] = 1,
        ["access"] = access ?? new JsonObject { ["agents"] = new JsonArray("chat") }
    };

    internal static JsonObject ActionRow(string name, string description, string result,
        params (string Name, string Type)[] arguments)
    {
        var example = $"await client.{name}(input)";
        return new()
        {
            ["name"] = name, ["title"] = name, ["desc"] = description,
            ["arguments"] = new JsonArray(arguments.Select(arg => (JsonNode)new JsonObject
            {
                ["name"] = arg.Name, ["type"] = arg.Type, ["desc"] = $"The {arg.Name} input.", ["optional"] = false
            }).ToArray()),
            ["result"] = new JsonObject { ["type"] = result, ["desc"] = $"Result of {name}." },
            ["example"] = new JsonObject { ["codemode"] = example, ["plugin"] = example }
        };
    }

    internal static JsonObject HookRow(string name, string description, string type) => new()
    {
        ["name"] = name, ["desc"] = description, ["summary"] = description, ["type"] = type,
        ["example"] = new JsonObject { ["codemode"] = $"await client.{name}.next()", ["plugin"] = $"await client.{name}.next()" }
    };

    internal static JsonObject Alias(string id, string type) => new()
    {
        ["id"] = id, ["kind"] = "alias", ["type"] = type, ["desc"] = $"Values of {id}."
    };

    internal static JsonObject Import(string id) => new() { ["id"] = id };

    // SDK names are local authoring shorthand in the test builders. The bytes
    // given to the compiler always have explicit, qualified imports.
    private static readonly Lazy<Dictionary<string, string>> SdkIdentifiers = new(() =>
        JsonValues.ParseObject(PluginRuntime.Resource("MiniRP.SkillTypes.json"))
            .SelectMany(entry => entry.Value.GetArray("exportedTypes"))
            .Select(row => TypeIdentifier.Parse(row.GetString("id")))
            .ToDictionary(id => id.Name, id => id.ToString(), StringComparer.Ordinal));

    private static readonly Regex TypeTokens = new(
        @"(?:""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|\b[A-Za-z0-9]+(?:\.[A-Za-z0-9]+)*\b)",
        RegexOptions.CultureInvariant);

    internal static byte[] AuthorSkill(JsonObject metadata, IEnumerable<JsonObject> actions, IEnumerable<JsonObject> hooks,
        IEnumerable<JsonObject>? types = null, IEnumerable<JsonObject>? imports = null, IEnumerable<JsonObject>? cards = null)
    {
        metadata["version"] ??= JsonValue.Create(1);
        var exported = types?.ToArray() ?? [];
        var owned = exported.Select(row => TypeIdentifier.Parse(row.GetString("id")))
            .ToDictionary(id => id.Name, id => id.ToString(), StringComparer.Ordinal);
        var imported = (imports ?? []).ToDictionary(row => row.GetString("id"), StringComparer.Ordinal);
        string Qualify(string expression) => TypeTokens.Replace(expression, match =>
        {
            var token = match.Value;
            if (owned.TryGetValue(token, out var local)) return local;
            if (!SdkIdentifiers.Value.TryGetValue(token, out var id)) return token;
            imported.TryAdd(id, Import(id));
            return id;
        });
        void Visit(JsonNode? node)
        {
            if (node is JsonArray array)
            {
                foreach (var child in array) Visit(child);
                return;
            }
            if (node is not JsonObject obj) return;
            foreach (var (name, child) in obj.ToArray())
            {
                if (name is "type" or "constraint" or "default" && child is JsonValue value &&
                    value.TryGetValue<string>(out var expression)) obj[name] = Qualify(expression);
                else if (name is not ("example" or "presentation")) Visit(child);
            }
        }
        var actionRows = actions.ToArray();
        var hookRows = hooks.ToArray();
        foreach (var row in actionRows.Concat(hookRows).Concat(exported)) Visit(row);
        return SkillDocumentation.Create(metadata, actionRows, hookRows, exported, imported.Values, cards);
    }

    internal static void EditRow(string path, string table, string key, Action<JsonObject> edit)
    {
        using var db = LibraryDb.EditImage(File.ReadAllBytes(path));
        db.Begin([table], "readwrite");
        var value = db.Get(table, key)!.AsObject();
        edit(value);
        db.Put(table, key, value);
        db.Commit();
        File.WriteAllBytes(path, db.Image());
    }
}
