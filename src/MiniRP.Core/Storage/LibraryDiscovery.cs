using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class LibraryDiscovery
{
    internal static JsonObject Describe(string kind, bool read, bool write, bool watch = false)
    {
        var modes = new JsonArray();
        if (read) modes.AddNode(JsonValue.Create("read"));
        if (write) modes.AddNode(JsonValue.Create("transform"));
        if (watch) modes.AddNode(JsonValue.Create("watch"));
        return new() { ["kind"] = kind, ["title"] = kind, ["modes"] = modes };
    }
}
