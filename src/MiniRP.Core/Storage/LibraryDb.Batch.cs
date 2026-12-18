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
            case "createStore": db.CreateStore(store, options); return db.InvocationScope is null ? null : db.Schema();
            case "deleteStore": db.DeleteStore(store); return db.InvocationScope is null ? null : db.Schema();
            case "createIndex": db.CreateIndex(store, index, options); return db.InvocationScope is null ? null : db.Schema();
            case "deleteIndex": db.DeleteIndex(store, index); return db.InvocationScope is null ? null : db.Schema();
            case "put":
            case "add": return db.Put(store, args["key"], args["value"], method == "add");
            case "delete": db.Delete(store, args["key"]!); break;
            case "clear": db.Clear(store); break;
            case "scan": return db.Scan(store, options, ct: ct);
            case "count": return db.Scan(store, options, true, ct)[0]!.DeepClone();
            case "nearest": return db.Nearest(store, index, args["vector"], args.GetInt32("limit", 10), ct);
            default: throw new ArgumentException("Unknown library operation.");
        }
        return null;
    }

}
