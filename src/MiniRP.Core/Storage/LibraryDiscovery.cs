using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class LibraryDiscovery
{
    internal sealed record Entry(string Kind, string Title, JsonObject Scope, bool Write = false, bool Watch = false,
        bool Query = false, bool Read = true)
    {
        internal JsonObject Describe(bool readOnly)
        {
            var modes = new JsonArray();
            if (Read) modes.AddNode(JsonValue.Create("read"));
            if (!readOnly && Write) modes.AddNode(JsonValue.Create("modify"));
            if (!readOnly && Watch) modes.AddNode(JsonValue.Create("watch"));
            var entry = DescribeScope(Kind, Title, Scope, Query ? "scopeSchema" : "scope");
            entry["modes"] = modes;
            return entry;
        }
    }

    internal static JsonObject Directory(IEnumerable<Entry> entries, bool readOnly = false)
    {
        var libraries = new JsonArray();
        var queries = new JsonArray();
        foreach (var entry in entries)
            (entry.Query ? queries : libraries).AddNode(entry.Describe(readOnly));
        return new() { ["libraries"] = libraries, ["queries"] = queries };
    }

    internal static JsonObject Container(string kind, string title, JsonObject scope) => DescribeScope(kind, title, scope, "scope");

    internal static JsonObject RequireScope(JsonObject args) => args["scope"] as JsonObject ??
        throw new ArgumentException("Pass an explicit scope object from the Storage directory.");

    internal static void RequireFixedScope(JsonObject scope)
    {
        if (scope.Count != 0) throw new ArgumentException("Pass an empty scope object for this resource.");
    }

    private static JsonObject DescribeScope(string kind, string title, JsonObject scope, string field) =>
        new() { ["kind"] = kind, ["title"] = title, [field] = scope.DeepClone() };
}
