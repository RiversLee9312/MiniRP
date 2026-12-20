using System.Text.Json.Nodes;

namespace MiniRP.Core;

// Storage owns canonical address text internally. Guests exchange discriminated
// URLs, and no transport converts arbitrary document fields.
internal static class GuestResourceUrls
{
    internal static void ReadArguments(string operation, JsonObject args)
    {
        var kind = operation switch
        {
            "containerFS.file" or "containerFS.directory" or "containerFS.list" => "container",
            "containerFS.stat" or "containerFS.move" or "containerFS.rename" or "containerFS.remove" or "containerFS.open" => "path",
            "containerFS.close" or "assets.openRead" or "assets.open" or "assets.describe" or "assets.notifyChanged" or "assets.grant" or "assets.revoke" or
            "assets.writeStart" or "assets.writeChunk" or "assets.writeCommit" or "assets.writeAbort" or "text.read" => "asset",
            _ when operation.StartsWith("library.", StringComparison.Ordinal) && operation != "library.embed" ||
                operation.StartsWith("codecs.", StringComparison.Ordinal) => "asset",
            _ => null
        };
        if (kind is not null) ReadField(args, "url", kind);
        if (operation == "assets.revoke") ReadField(args, "grant", "asset");
        if (operation is "Ripgrep.search" or "Ripgrep.replace")
        {
            if (args.ContainsKey("asset")) ReadField(args, "asset", "asset");
            if (args.ContainsKey("path")) ReadField(args, "path", "path");
            foreach (var edit in args.GetArray("edits").OfType<JsonObject>())
                if (edit.ContainsKey("path")) ReadField(edit, "path", "path");
        }
    }

    internal static JsonNode? WriteResult(string operation, JsonNode? result)
    {
        switch (operation)
        {
            case "storage.plugin":
            case "storage.workspace":
            case "storage.getContainer":
                return Write("container", result);
            case "storage.getLibrary":
            case "containerFS.open":
            case "assets.grant":
                return Write("asset", result);
            case "containerFS.file":
            case "containerFS.directory":
                return Write("path", result);
            case "containerFS.list":
                if (result is JsonArray entries)
                    foreach (var entry in entries.OfType<JsonObject>()) WriteField(entry, "url", "path");
                break;
            case "assets.describe":
                if (result is JsonObject asset)
                {
                    WriteField(asset, "url", "asset");
                    WriteField(asset, "changeEvent", "hook");
                }
                break;
            case "Ripgrep.search":
            case "Ripgrep.replace":
                foreach (var item in result.GetArray("matches").Concat(result.GetArray("files")).OfType<JsonObject>())
                {
                    WriteField(item, "path", "path");
                    WriteField(item, "asset", "asset");
                }
                break;
        }
        return result;
    }

    internal static void ReadField(JsonObject args, string field, string kind) => args[field] = SkillUrlValue.Read(args[field], kind);

    internal static void WriteField(JsonObject result, string field, string kind)
    {
        if (result[field] is JsonValue value && value.TryGetValue<string>(out var href) && href.Length != 0)
            result[field] = SkillUrlValue.Write(href, kind);
    }

    private static JsonObject Write(string kind, JsonNode? result)
    {
        if (result is not JsonValue value || !value.TryGetValue<string>(out var href))
            throw new InvalidDataException("The provider did not return a URL.");
        return SkillUrlValue.Write(href, kind);
    }
}
