using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class ChatsLibrary
{
    internal static void ConfigureManagementCommit(LibraryDb db, Workspace world, Action<string?>? chatsChanged = null)
    {
        var changed = new List<string>();
        var removed = new List<string>();
        var directoryChanged = false;
        db.ObserveCommits(revision =>
        {
            foreach (var id in changed)
                LibraryChanges.Publish(RoomLibrary.ChatObservationPath(world.ChatRoot, id), revision);
            lock (world.RoomGate)
            {
                var latest = LoadEnsembleFile(Location(world.ChatRoot));
                if (world.Chat.TryGetPropertyValue("ensemble", out var node) && node is JsonObject ensemble)
                    ReplaceInPlace(ensemble, latest);
                world.SetChatsBaseline(latest);
            }
            if (!File.Exists(Path.ChangeExtension(world.ChatRoot + ".json", ".library"))) world.Save(touch: false);
            if (chatsChanged is not null && (removed.Count > 0 || directoryChanged))
            {
                if (removed.Count > 0)
                    foreach (var id in removed) chatsChanged(id);
                else chatsChanged(null);
            }
            world.UpgradePlugins?.WakeLocalFlows(world.PresetId);
        });
        db.OnCommitting((db, revision) =>
        {
            var library = new ChatsLibrary(world);
            var outcome = library.NormalizeManagementCommit(db);
            removed.Clear();
            removed.AddRange(outcome.Removed);
            directoryChanged = outcome.Changed;
            changed.Clear();
            changed.AddRange(library.CaptureAndUpdateObservations(db, revision));
        });
    }

    internal static void ConfigureManagementCommit(LibraryDb db, string roomRoot, string roomId, Action<string?>? chatsChanged = null)
    {
        var changed = new List<string>();
        var removed = new List<string>();
        var directoryChanged = false;
        db.ObserveCommits(revision =>
        {
            foreach (var id in changed)
                LibraryChanges.Publish(RoomLibrary.ChatObservationPath(roomRoot, id), revision);
            if (chatsChanged is not null && (removed.Count > 0 || directoryChanged))
            {
                if (removed.Count > 0)
                    foreach (var id in removed) chatsChanged(id);
                else chatsChanged(null);
            }
        });
        db.OnCommitting((db, revision) =>
        {
            var library = new ChatsLibrary(roomRoot, roomId);
            var outcome = library.NormalizeManagementCommit(db);
            removed.Clear();
            removed.AddRange(outcome.Removed);
            directoryChanged = outcome.Changed;
            changed.Clear();
            changed.AddRange(library.CaptureAndUpdateObservations(db, revision));
        });
    }

    internal (string Digest, string[] Grants, Dictionary<string, JsonObject>? Matched) OpenScopedSnapshot(
        JsonObject scopeArgs, string audience, string member, string current, string roomIdValue, out JsonObject document)
    {
        // This helper is used by ChatDataLibrary for the authorized read views.
        using var db = OpenRead(FilePath);
        db.Begin([Store, MessagesStore, BlocksStore, ContextStore], "readonly");
        try
        {
            var root = ReadRootAndContext(db, out var context, out var messages, out var blocks, out _);
            db.Commit();
            var room = new JsonObject
            {
                ["id"] = roomIdValue,
                ["mode"] = "ensemble",
                ["ensemble"] = RoomFromState(root.GetObject("state"), context, messages, blocks)
            };
            document = room;
            return ("", [], null);
        }
        catch { db.Abort(); throw; }
    }

    internal JsonObject ReadRoomForView(string roomIdValue, out JsonObject state, out JsonObject context, string? chat = null)
    {
        using var db = OpenRead(FilePath);
        db.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readonly");
        try
        {
            var load = chat is { Length: > 0 } ? new HashSet<string>(StringComparer.Ordinal) { chat } : NoChats;
            var root = ReadRootAndContext(db, out context, out var messages, out var blocks, out _, load);
            state = (JsonObject)root.GetObject("state").DeepClone();
            db.Commit();
            var room = new JsonObject
            {
                ["id"] = roomIdValue,
                ["mode"] = "ensemble",
                ["ensemble"] = RoomFromState(state, context, messages, blocks)
            };
            AgentMessageAttachments.MigrateStoredRoom(room);
            return room;
        }
        catch { db.Abort(); throw; }
    }
}
