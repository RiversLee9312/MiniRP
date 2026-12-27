using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static partial class RoomLibrary
{
    // Project only the requested fields while the same read transaction pins
    // the head and the pages. Do not allow lazy page iterators to escape.
    internal static T Project<T>(string path,
        Func<JsonObject, IEnumerable<JsonNode?>, T> project, CancellationToken ct, bool presetBlocksOnly = false)
    {
        ct.ThrowIfCancellationRequested();
        var location = Location(path);
        var store = presetBlocksOnly ? "blocks" : "messages";
        if (location != path && !File.Exists(location))
        {
            var legacy = JsonValues.ParseObject(AtomicFile.Read(path));
            if (presetBlocksOnly && legacy.ContainsKey("chat") && !legacy.ContainsKey("blocks"))
                LegacyImporter.ImportChat(legacy);
            ApplyWorldTitle(path, legacy);
            return project(legacy, legacy.GetArray(store));
        }
        using var db = new LibraryDb(location, false);
        Begin(db);
        var head = Head(db);
        var room = head.GetObject("room");
        head.Remove("room");
        ApplyWorldTitle(path, room);
        return project(room, Pages(db, head, store, ct, presetBlocksOnly).SelectMany(page => page));
    }

    internal static void Scan(string path, Action<JsonNode?> visit, CancellationToken ct)
    {
        using var db = new LibraryDb(path, false);
        Begin(db);
        var head = Head(db);
        var room = head.GetObject("room");
        room.Remove("messages"); // The preview is only a subset of the paged messages.
        ApplyWorldTitle(path, room);
        visit(room);
        foreach (var store in Stores.AsSpan(1, 2))
            foreach (var page in Pages(db, head, store, ct, false)) visit(page);
    }

    private static IEnumerable<JsonArray> Pages(LibraryDb db, JsonObject head, string store,
        CancellationToken ct, bool presetBlocksOnly)
    {
        var count = Count(head, store);
        for (var start = 0; start < count; start += PageSize)
        {
            ct.ThrowIfCancellationRequested();
            if (presetBlocksOnly)
            {
                // Legacy PresetAgent records have no Chat or Env transcript pane.
                // A missing summary must not conceal data from migration.
                var summaries = head.GetArray("summaries");
                var index = start / PageSize;
                if (index < summaries.Count && summaries[index].GetString("panes") is { Length: > 0 } panes &&
                    panes.Length == Math.Min(PageSize, count - start) && panes.All(p => p is 'c' or 'e')) continue;
            }
            var page = Page(db, store, start / PageSize);
            if (page.Count != Math.Min(PageSize, count - start))
                throw new InvalidDataException("Invalid room history length.");
            yield return page;
        }
    }
}
