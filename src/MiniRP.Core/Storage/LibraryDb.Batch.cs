using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class LibraryDb
{
    internal static JsonNode? Operation(LibraryDb db, string method, JsonObject args, CancellationToken ct)
    {
        var store = args.GetString("store");
        var options = args.GetObject("options");
        var index = args.GetString("index");
        switch (method)
        {
            case "get": return db.Get(store, args["key"] ?? throw new ArgumentException("Expected a key."));
            case "createStore": db.CreateStore(store, options); break;
            case "deleteStore": db.DeleteStore(store); break;
            case "createIndex": db.CreateIndex(store, index, options); break;
            case "deleteIndex": db.DeleteIndex(store, index); break;
            case "put":
            case "add": return db.Put(store, args["key"], args["value"], method == "add");
            case "delete": db.Delete(store, args["key"]!); break;
            case "clear": db.Clear(store); break;
            case "scan": return db.Scan(store, options);
            case "count": return db.Scan(store, options, true)[0]!.DeepClone();
            case "nearest": return db.Nearest(store, index, args["vector"], args.GetInt32("limit", 10), ct);
            default: throw new ArgumentException("Unknown library operation.");
        }
        return null;
    }

    internal static async Task<JsonObject> Batch(PluginRuntime.AssetContent source, JsonObject args,
        Func<Stream, CancellationToken, Task<JsonObject>>? save, CancellationToken ct)
    {
        var store = args.GetString("store");
        var mode = args.GetString("mode", "readonly");
        var writable = mode is "readwrite" or "versionchange";
        if (writable && save is null) throw new UnauthorizedAccessException("This library is read-only.");
        var operations = args.GetArray("operations");
        if (operations.Count is 0 or > 256) throw new ArgumentException("Provide 1 to 256 operations.");
        await using var input = new AssetStream(source, ct);
        using var image = new MemoryStream();
        await input.CopyToAsync(image, ct);
        using var db = image.Length == 0 && mode == "versionchange" ? new LibraryDb(":memory:", true)
            : new LibraryDb(MemoryDb.FromImage(image.ToArray(), writable), writable);
        db.Begin(mode == "versionchange" ? [] : [store], mode, args.GetInt32("version"));
        var results = new JsonArray();
        foreach (var operation in operations)
        {
            ct.ThrowIfCancellationRequested();
            if (operation is not JsonObject item) throw new ArgumentException("Expected a library operation.");
            var parameters = (JsonObject)item.DeepClone();
            parameters["store"] = store;
            results.AddNode(Operation(db, item.GetString("op"), parameters, ct)?.DeepClone());
        }
        ct.ThrowIfCancellationRequested();
        db.Commit();
        if (writable)
        {
            using var updated = new MemoryStream(db.db.Image(), writable: false);
            await save!(updated, ct);
        }
        return new() { ["results"] = results, ["version"] = db.Version };
    }
}
