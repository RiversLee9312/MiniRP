using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    // Every handle is an invocation-local, bounded projection. No raw workspace
    // database or private ensemble chat is exposed to a plugin.
    private async Task<JsonNode> SessionLibrary(StorageSession storage, PluginPackage package, JsonObject context,
        JsonObject request, CancellationToken ct)
    {
        if (preview) throw new UnauthorizedAccessException("Sessions are unavailable in isolated preview.");
        if (!package.Signed && !package.BuiltIn) throw new UnauthorizedAccessException("A signed plugin is required.");
        var view = request.GetString("view");
        var read = view switch
        {
            "presets" => "listPresets", "rooms" => "listRooms", "chats" => "listChats",
            "room" => "readRoom", "chat" => "readChat", "worldDate" => "getWorldDate",
            "session" => "readSession", _ => throw new ArgumentException("Unknown sessions Library view.")
        };
        var args = (JsonObject)request.DeepClone(); args.Remove("view"); args.Remove("writeOnly");
        var writable = package.Has("harness.write") && view is "room" or "chat" or "worldDate";
        var writeOnly = request.GetBoolean("writeOnly");
        if (writeOnly && !writable) throw new UnauthorizedAccessException("This projection is not writable.");
        var target = args.ContainsKey("preset") ? WorkspaceIds.Require(args.GetString("preset")) : context.GetString("preset");
        void Authorize(bool write)
        {
            Require(package, write ? "harness.write" : "harness.read");
            RequireScope(package, target);
        }
        Authorize(writeOnly);
        var projection = writeOnly ? new JsonObject { [view == "worldDate" ? "date" : "name"] = "" } :
            await harness(package, context, read, args, ct);
        var baseline = projection?.DeepClone();
        var url = storage.MountSessionProjection(projection, writable, async (db, token) =>
        {
            var next = db.Get("records", "value");
            if (JsonNode.DeepEquals(baseline, next)) { db.Commit(); return; }
            if (!writable || baseline is not JsonObject before || next is not JsonObject changed)
                throw new UnauthorizedAccessException("This projection is read-only.");
            var field = view == "worldDate" ? "date" : "name";
            var normalized = (JsonObject)changed.DeepClone();
            normalized[field] = JsonValues.Clone(before[field]);
            if (!JsonNode.DeepEquals(before, normalized) || changed[field] is not JsonValue)
                throw new UnauthorizedAccessException("Only the name or world date can be changed.");
            if (view == "worldDate") _ = WorldCalendar.RequireDate(changed.GetString(field));
            else _ = PresetDesign.Name(changed.GetString(field));
            if (!writeOnly)
            {
                Authorize(false);
                var fresh = await harness(package, context, read, args, token);
                if (!JsonNode.DeepEquals(before, fresh)) throw new InvalidOperationException("The session changed. Open a fresh Library.");
            }
            var mutation = (JsonObject)args.DeepClone();
            mutation[field] = JsonValues.Clone(changed[field]);
            if (!writeOnly) mutation["_library_expected"] = JsonValues.Clone(before[field]);
            var op = view switch { "room" => "renameRoom", "chat" => "renameChat", _ => "setWorldDate" };
            token.ThrowIfCancellationRequested();
            Authorize(true);
            await harness(package, context, op, mutation, token);
            // The local view is private to this invocation. A refused host
            // mutation must leave its previous value visible on the handle.
            db.Commit();
            baseline = changed.DeepClone();
        }, () => Authorize(writeOnly));
        return JsonValue.Create(url)!;
    }
}
