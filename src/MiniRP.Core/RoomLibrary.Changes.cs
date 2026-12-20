using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal enum RoomLibraryView { World, Facts, Research, Chats }

internal sealed record RoomLibrarySource(string Room, RoomLibraryView View, string? Observation = null, string? Epoch = null);

internal static partial class RoomLibrary
{
    private static readonly RoomLibraryView[] ObservedViews = [RoomLibraryView.World, RoomLibraryView.Facts, RoomLibraryView.Research];
    internal static string ViewName(RoomLibraryView view) => view switch
    {
        RoomLibraryView.World => "world",
        RoomLibraryView.Facts => "facts",
        RoomLibraryView.Research => "research",
        RoomLibraryView.Chats => "chats",
        _ => throw new ArgumentOutOfRangeException(nameof(view))
    };

    internal static string Observation(string roomRoot, RoomLibraryView view) => Path.Combine(roomRoot, ViewName(view) + "-library");

    internal static LibraryChangeFeed ReadChanges(string roomRoot, RoomLibraryView view)
    {
        if (view == RoomLibraryView.Chats) throw new ArgumentException("A chats observation requires an authorized scope.", nameof(view));
        if (view == RoomLibraryView.Facts && File.Exists(RoomFacts.Location(roomRoot)))
        {
            using var facts = new LibraryDb(RoomFacts.Location(roomRoot), false);
            return facts.ReadObservation() ?? throw new InvalidDataException("Missing facts Library observation journal.");
        }
        using var db = new LibraryDb(roomRoot + ".library", false);
        Begin(db);
        return ReadChanges(db, view);
    }

    internal static string ReadChangeEpoch(string roomRoot)
    {
        using var db = new LibraryDb(roomRoot + ".library", false);
        Begin(db);
        return ChangeEpoch(db);
    }

    private static string ChangeEpoch(LibraryDb db)
    {
        if (db.Get("head", "changeEpoch") is { } saved) return WorkspaceIds.Require(JsonValues.GetText(saved));
        var revision = JsonValues.GetText(db.Get("head", "revision"));
        if (revision.Length == 0 || WorkspaceIds.IsValid(revision)) return revision;
        // An older room has only its short head revision. Its first new save
        // persists the same epoch a subscriber can derive before that save.
        return WorkspaceIds.Preset("room-observation-" + revision);
    }

    private static LibraryChangeFeed ReadChanges(LibraryDb db, RoomLibraryView view)
    {
        var epoch = ChangeEpoch(db);
        if (epoch.Length == 0) return new("", []);
        return LibraryChangeFeed.Read(epoch, db.Get("head", ViewName(view) + "Changes"));
    }

    private static bool Changed(RoomLibraryView view, JsonObject before, JsonObject after)
    {
        var old = before.GetObject("world");
        var next = after.GetObject("world");
        return view switch
        {
            RoomLibraryView.Facts => !JsonNode.DeepEquals(old.GetArray("canon"), next.GetArray("canon")),
            RoomLibraryView.Research => ResearchAssets.CacheChanged(old, next),
            RoomLibraryView.World => before.GetString("name") != after.GetString("name") ||
                old.GetString("phase") != next.GetString("phase") ||
                old.GetString("sim_date") != next.GetString("sim_date") ||
                old.GetString("chat_search_guidance") != next.GetString("chat_search_guidance"),
            _ => throw new ArgumentOutOfRangeException(nameof(view))
        };
    }

    // Keep observation revisions in the same transaction as the room head.
    // The portable room document and its branches do not copy this journal.
    private static RoomLibraryView[] CommitChanges(LibraryDb db, JsonObject before, JsonObject after, string revision, bool persistentFacts)
    {
        if (db.Get("head", "changeEpoch") is null)
        {
            var epoch = ChangeEpoch(db);
            db.Put("head", "changeEpoch", epoch.Length == 0 ? revision : epoch);
        }
        if (before.Count == 0) return [];
        var changed = new List<RoomLibraryView>(ObservedViews.Length);
        foreach (var view in ObservedViews)
        {
            if (view == RoomLibraryView.Facts && persistentFacts) continue;
            if (!Changed(view, before, after)) continue;
            var feed = ReadChanges(db, view);
            db.Put("head", ViewName(view) + "Changes", feed.Append(revision));
            changed.Add(view);
        }
        return changed.ToArray();
    }
}
