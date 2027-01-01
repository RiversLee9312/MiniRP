using System.Text.Json;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Core;

internal sealed partial class ChatsLibrary
{
    // Migration from the legacy room document's ensemble field. The legacy
    // document and its histories stay byte-for-byte in the backup and room pages.
    internal void EnsureMigrated(CancellationToken ct = default)
    {
        if (roomId.Length == 0 || !WorkspaceIds.IsValid(roomId)) return;
        var path = FilePath;
        WorkspaceTransfer.EnsureUnlinked(path, world?.Root ?? Path.GetDirectoryName(roomRoot)!);
        var gate = world?.RoomGate ?? new object();
        if (File.Exists(path))
        {
            CompleteCleanup(path, gate, ct);
            return;
        }
        lock (Creation[(uint)StringComparer.OrdinalIgnoreCase.GetHashCode(path) % Creation.Length])
        lock (gate)
        {
            if (File.Exists(path))
            {
                CompleteCleanup(path, gate, ct);
                return;
            }
            ct.ThrowIfCancellationRequested();
            Migrate(path, gate, ct);
        }
    }

    private (JsonObject? Ensemble, bool FromWorkspace) ReadLegacyEnsemble()
    {
        if (world is not null && world.Chat.TryGetPropertyValue("ensemble", out var current) && current is not null)
        {
            if (current is not JsonObject legacy) throw new InvalidDataException("Invalid legacy ensemble state.");
            return (legacy, true);
        }
        var roomJson = roomRoot + ".json";
        if (!RoomLibrary.Exists(roomJson)) return (null, false);
        var room = RoomLibrary.Read(roomJson, headerOnly: true);
        if (!room.TryGetPropertyValue("ensemble", out var node) || node is null) return (null, false);
        if (node is not JsonObject legacyDoc) throw new InvalidDataException("Invalid legacy ensemble state.");
        return (legacyDoc, false);
    }

    private JsonObject? ReadLegacyObservations()
    {
        var roomJson = roomRoot + ".json";
        if (!RoomLibrary.Exists(roomJson)) return null;
        try
        {
            var library = Path.ChangeExtension(roomJson, ".library");
            if (!File.Exists(library)) return null;
            using var db = new LibraryDb(library, false);
            db.Begin(["head"], "readonly");
            var rows = db.Get("head", "chatObservations") as JsonObject;
            db.Commit();
            return rows is null ? null : (JsonObject)rows.DeepClone();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException) { return null; }
    }

    private void Migrate(string path, object gate, CancellationToken ct)
    {
        Directory.CreateDirectory(world?.ChatRoot ?? roomRoot);
        var (legacy, fromWorkspace) = ReadLegacyEnsemble();
        JsonObject? ensemble = legacy is null ? null : (JsonObject)legacy.DeepClone();
        if (ensemble is not null) ValidateLegacyEnsemble(ensemble);
        // A new Room has no persisted legacy field yet; the first save creates
        // a complete empty Library before storing its ensemble.
        if (ensemble is null) return;
        var root = SplitSingle(ensemble, out var state, out var context, out var messages, out var blocks);
        ValidateRoot(root);
        ValidateHistories(messages, blocks, state);
        var legacyObservations = ReadLegacyObservations();
        var staging = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(Store, new());
                created.CreateStore(MessagesStore, new() { ["skipFullText"] = true });
                created.CreateStore(BlocksStore, new() { ["skipFullText"] = true });
                created.CreateStore(ContextStore, new() { ["skipFullText"] = true });
                created.CreateStore(ObservationsStore, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.ObserveCommits(_ => { });
                writer.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readwrite");
                writer.Host(() =>
                {
                    writer.Put(Store, RootKey, root, add: true);
                    writer.Put(ContextStore, ContextKey, context, add: true);
                    foreach (var (id, rows) in messages)
                        if (rows is not null) writer.Put(MessagesStore, id, rows, add: true);
                    foreach (var (id, rows) in blocks)
                        if (rows is not null) writer.Put(BlocksStore, id, rows, add: true);
                    if (legacyObservations is not null)
                        writer.Put(ObservationsStore, ObservationsKey, legacyObservations, add: true);
                    writer.Commit();
                });
            }
            ValidateFile(staging);
            var stored = LoadEnsembleFile(staging);
            if (!JsonNode.DeepEquals(stored, ensemble))
                throw new InvalidDataException("Chats migration verification failed.");
            ct.ThrowIfCancellationRequested();
            var backup = LegacyBackupLocation(roomRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(legacy));
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
        RemoveLegacyRoomData();
        if (world is not null && world.Chat.TryGetPropertyValue("ensemble", out var current) && current is JsonObject loaded)
        {
            // The verified current workspace document is already the migrated
            // state. Keep its nested references intact for in-flight turns.
            var latest = LoadEnsembleFile(path);
            if (!fromWorkspace) ReplaceInPlace(loaded, latest);
            world.SetChatsBaseline(latest);
        }
    }

    private void RemoveLegacyRoomData()
    {
        var roomJson = roomRoot + ".json";
        if (File.Exists(Path.ChangeExtension(roomJson, ".library")))
            RoomLibrary.RemoveLegacyChats(roomJson);
    }

    private void CompleteCleanup(string path, object gate, CancellationToken ct)
    {
        ValidateFile(path);
        var hasRoomLegacy = false;
        var roomJson = roomRoot + ".json";
        if (RoomLibrary.Exists(roomJson))
        {
            try
            {
                var room = RoomLibrary.Read(roomJson, headerOnly: true);
                hasRoomLegacy = room.TryGetPropertyValue("ensemble", out var value) && value is not null;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException) { }
        }
        var (legacy, fromWorkspace) = ReadLegacyEnsemble();
        if (legacy is null && !hasRoomLegacy) return;
        ct.ThrowIfCancellationRequested();
        lock (gate)
        {
            if (legacy is not null)
            {
                var backup = LegacyBackupLocation(roomRoot);
                Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(legacy));
            }
            if (fromWorkspace && legacy is not null)
            {
                var latest = LoadEnsembleFile(path);
                ReplaceInPlace(legacy, latest);
            }
            if (hasRoomLegacy) RemoveLegacyRoomData();
        }
    }

    private void MigrateFromCurrent(string path, JsonObject ensemble, CancellationToken ct)
    {
        // A brand-new Room has no legacy on-disk record; still write the same
        // migration backup before publishing its first Library.
        ValidateLegacyEnsemble(ensemble);
        var root = SplitSingle(ensemble, out var state, out var context, out var messages, out var blocks);
        ValidateRoot(root);
        ValidateHistories(messages, blocks, state);
        var staging = path + "." + WorkspaceIds.New() + ".tmp";
        try
        {
            using (var created = new LibraryDb(staging, true))
            {
                created.Begin([], "versionchange", 1);
                created.CreateStore(Store, new());
                created.CreateStore(MessagesStore, new() { ["skipFullText"] = true });
                created.CreateStore(BlocksStore, new() { ["skipFullText"] = true });
                created.CreateStore(ContextStore, new() { ["skipFullText"] = true });
                created.CreateStore(ObservationsStore, new() { ["skipFullText"] = true });
                created.Commit();
            }
            using (var writer = new LibraryDb(staging, true))
            {
                writer.ObserveCommits(_ => { });
                writer.Begin([Store, MessagesStore, BlocksStore, ContextStore, ObservationsStore], "readwrite");
                writer.Host(() =>
                {
                    writer.Put(Store, RootKey, root, add: true);
                    writer.Put(ContextStore, ContextKey, context, add: true);
                    foreach (var (id, rows) in messages)
                        if (rows is not null) writer.Put(MessagesStore, id, rows, add: true);
                    foreach (var (id, rows) in blocks)
                        if (rows is not null) writer.Put(BlocksStore, id, rows, add: true);
                    writer.Commit();
                });
            }
            ValidateFile(staging);
            if (!JsonNode.DeepEquals(LoadEnsembleFile(staging), ensemble))
                throw new InvalidDataException("Chats migration verification failed.");
            ct.ThrowIfCancellationRequested();
            var backup = LegacyBackupLocation(roomRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            if (!File.Exists(backup)) AtomicFile.Write(backup, JsonValues.Serialize(ensemble));
            File.Move(staging, path);
        }
        finally { File.Delete(staging); }
    }
}
