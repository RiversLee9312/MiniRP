using System.Text.Json.Nodes;

namespace MiniRP.Core;

public static class Tools
{
    public static JsonObject String(string description = "") => new() { ["type"] = "string", ["description"] = description };
    public static JsonObject Integer() => new() { ["type"] = "integer" };
    public static JsonObject Boolean() => new() { ["type"] = "boolean" };
    public static JsonObject StringArray() => new() { ["type"] = "array", ["items"] = String() };
    public static JsonObject Define(string name, string description, JsonObject? fields = null, params string[] required)
    {
        var r = new JsonArray();
        foreach (var key in required)
        {
            r.AddNode(key);
        }

        return new()
        {
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = name, ["description"] = description, ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = fields ?? new(), ["required"] = r } }
        };
    }
}
