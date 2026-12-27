using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal static class ConversationStorage
{
    private static readonly EnumerationOptions Safe = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
    private static readonly EnumerationOptions Recursive = new() { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true, IgnoreInaccessible = false };

    public static void Capture(MemoryDb db, string path, Action<MemoryDb>? apply = null, bool paused = false)
    {
        var snapshot = path + ".tmp";
        try
        {
            db.SnapshotSession(snapshot, branchHistory: true, paused: paused);
            if (apply is not null)
            {
                using var copy = MemoryDb.OpenScratch(snapshot);
                apply(copy);
            }
            using var input = File.OpenRead(snapshot);
            VersionBlocks.Save(path, input);
        }
        finally { File.Delete(snapshot); }
    }

    internal static bool Exists(string path) => File.Exists(path + VersionBlocks.Extension) || HasLegacy(path);

    private static bool HasLegacy(string path) => File.Exists(path) || File.Exists(path + ".gz");

    public static Stream Open(string path)
    {
        if (File.Exists(path + VersionBlocks.Extension))
        {
            try { return VersionBlocks.Open(path); }
            // VersionBlocks translates malformed JSON into InvalidDataException. Keep the original
            // failure when no rollback copy exists, including for a missing or unreadable block.
            catch (IOException) when (HasLegacy(path)) { }
            catch (InvalidDataException) when (HasLegacy(path)) { }
        }
        return OpenLegacy(path);
    }

    private static Stream OpenLegacy(string path) => File.Exists(path) ? File.OpenRead(path) :
        new GZipStream(File.OpenRead(path + ".gz"), CompressionMode.Decompress);

    public static void WriteWorld(string path, string json)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(json));
        VersionBlocks.Save(path, input);
    }

    public static async Task MaintainAsync(string root, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // EnumerationOptions excludes linked children, but follows a linked starting directory.
        // Stop before any cleanup if the root of a reference scan or deletion is redirected.
        foreach (var area in new[] { "versions", VersionBlocks.Area, "trash", "conversations", "preset_sessions",
            "attachments", AgentContainer.Storage, AgentContainer.LayerMigrationArea, "container-runs", "curl-runs", "ffmpeg-runs", "checkpoint-runs" })
        {
            var directory = Path.Combine(root, area);
            if (Directory.Exists(directory) && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) return;
        }
        var now = DateTime.UtcNow;
        foreach (var trash in ShortIdDirectories(root, "trash", ct))
        {
            ct.ThrowIfCancellationRequested();
            await TryAsync(() => PackTrash(trash, ct));
        }
        var trashRoot = Path.Combine(root, "trash");
        var old = now.AddDays(-30);
        if (Directory.Exists(trashRoot))
            foreach (var file in Directory.EnumerateFiles(trashRoot, "*.zip", Safe).Where(file => VersionName(file[..^4])))
            {
                ct.ThrowIfCancellationRequested();
                if (File.GetLastWriteTimeUtc(file) < old) Try(() => File.Delete(file));
            }
        foreach (var run in ShortIdDirectories(root, "container-runs", ct))
        {
            ct.ThrowIfCancellationRequested();
            if (!AgentContainer.ActiveRun(run) && Directory.GetLastWriteTimeUtc(run) < now.AddDays(-1))
                Try(() => DeleteDirectory(run, ct));
        }
        foreach (var directory in new[] { "curl-runs", "ffmpeg-runs", "checkpoint-runs" })
        foreach (var run in ShortIdDirectories(root, directory, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.GetLastWriteTimeUtc(run) < now.AddDays(-1)) Try(() => DeleteDirectory(run, ct));
        }
        await TryAsync(() => PruneVersions(root, old, ct));
        Try(() => PruneBlocks(root, old, ct));
        await TryAsync(() => PruneSessionFiles(root, old, ct));
    }

    // SQLite needs random access. Expand one archived database to disk, then
    // scan its pages in the same way as a live database, even for large rooms.
    private static async Task ScanSnapshot(string root, Func<Stream, Task> restore,
        Action<string> scan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var temporary = Path.Combine(root, "asset-scan-" + JsonValues.NewId());
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                await restore(output);
            ct.ThrowIfCancellationRequested();
            scan(temporary);
        }
        finally { File.Delete(temporary); }
    }

    internal static Task ScanArchivedRoom(string root, Stream input, Action<JsonNode?> visit, CancellationToken ct) =>
        ScanSnapshot(root, output => input.CopyToAsync(output, ct), path => RoomLibrary.Scan(path, visit, ct), ct);

    internal static Task ScanArchivedChats(string root, Stream input, Action<JsonNode?> visit, CancellationToken ct) =>
        ScanSnapshot(root, output => input.CopyToAsync(output, ct), path => ChatsLibrary.Scan(path, visit, ct), ct);

    private static async Task PruneSessionFiles(string root, DateTime old, CancellationToken ct)
    {
        var attachments = Path.Combine(root, "attachments");
        var candidates = Directory.Exists(attachments)
            ? Cancellable(Directory.EnumerateFiles(attachments, AgentAssetStorage.FilePrefix + "*", Safe), ct)
                .Where(file => File.GetLastWriteTimeUtc(file) < old)
                .ToDictionary(file => Path.GetFileName(file), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

        var chunks = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var storage = Path.Combine(root, AgentContainer.Storage);
        if (Directory.Exists(storage))
        {
            foreach (var folder in Directories(root, AgentContainer.Storage, ct).Where(d => WorkspaceIds.IsValid(Path.GetFileName(d))))
            foreach (var file in Directory.EnumerateFiles(folder, "*", Safe))
            {
                ct.ThrowIfCancellationRequested();
                var hash = Path.GetFileName(file);
                if (!AgentContainer.IsHash(hash) || File.GetLastWriteTimeUtc(file) >= old) continue;
                if (!chunks.TryGetValue(hash, out var files)) chunks.Add(hash, files = []);
                files.Add(file);
            }
        }
        // Migration maps are explicit offline rollback records. Their raw
        // checkpoint blocks remain reachable even after history is compacted.
        if (chunks.Count != 0)
        {
            var migration = Path.Combine(root, AgentContainer.LayerMigrationArea);
            if (Directory.Exists(migration))
                foreach (var folder in Directory.EnumerateDirectories(migration, "*", Safe))
                foreach (var file in Directory.EnumerateFiles(folder, "*.json", Recursive))
                {
                    ct.ThrowIfCancellationRequested();
                    if (file.EndsWith(".pending.json", StringComparison.Ordinal)) continue;
                    var map = JsonValues.ParseObject(File.ReadAllText(file));
                    foreach (var (_, disk) in map.GetObject("legacy"))
                        if (disk is JsonObject original)
                            foreach (var hash in AgentContainer.References(original)) chunks.Remove(hash);
                }
        }
        if (candidates.Count == 0 && chunks.Count == 0) return;

        void KeepDocument(JsonNode? node)
        {
            ct.ThrowIfCancellationRequested();
            if (node is JsonArray array)
                foreach (var item in array) KeepDocument(item);
            if (node is not JsonObject document) return;
            foreach (var (_, link) in document.GetObject("asset_links"))
                candidates.Remove(link.GetObject("attachment").GetString("id"));
            foreach (var (_, child) in document) KeepDocument(child);
        }

        void KeepDatabase(string file)
        {
            using var db = MemoryDb.ReadOnly(file);
            if (candidates.Count > 0)
                foreach (var id in Cancellable(AgentAssetStorage.Files(db), ct)) candidates.Remove(id);
            if (chunks.Count > 0 && db.HasEntriesTable() && db.Get(AgentContainer.StateKey) is { } state)
                foreach (var hash in Cancellable(AgentContainer.References(JsonValues.ParseObject(state)), ct)) chunks.Remove(hash);
        }

        async Task KeepLegacySnapshot(Stream input, bool compressed)
        {
            using var gzip = compressed ? new GZipStream(input, CompressionMode.Decompress, leaveOpen: true) : null;
            await ScanSnapshot(root, output => (gzip ?? input).CopyToAsync(output, ct), KeepDatabase, ct);
        }

        foreach (var area in new[] { "conversations", "preset_sessions", "versions", "trash" })
        {
            var directory = Path.Combine(root, area);
            if (!Directory.Exists(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*", Recursive))
            {
                ct.ThrowIfCancellationRequested();
                if (candidates.Count == 0 && chunks.Count == 0) return;
                if (IsRoomLibrary(file)) RoomLibrary.Scan(file, KeepDocument, ct);
                else if (Path.GetFileName(file) == ChatsLibrary.FileName) ChatsLibrary.Scan(file, KeepDocument, ct);
                else if (file.EndsWith(".sqlite", StringComparison.Ordinal)) KeepDatabase(file);
                else if (file.EndsWith(".sqlite.blocks", StringComparison.Ordinal))
                {
                    // Read each representation independently. A failed scan must not authorize deletion.
                    await ScanSnapshot(root, output => VersionBlocks.RestoreAsync(root, VersionBlocks.Read(file), output, ct), KeepDatabase, ct);
                }
                else if (area == "versions" && file.EndsWith(".json.blocks", StringComparison.Ordinal))
                {
                    await using var input = await VersionBlocks.OpenAsync(file[..^VersionBlocks.Extension.Length], ct);
                    KeepDocument(JsonNode.Parse(input));
                }
                else if (file.EndsWith(".sqlite.gz", StringComparison.Ordinal))
                {
                    using var input = File.OpenRead(file);
                    await KeepLegacySnapshot(input, compressed: true);
                }
                else if (Path.GetFileName(file) == RunTraceJournal.FileName)
                {
                    foreach (var record in RunTraceJournal.ReadRecords(file)) KeepDocument(record["event"]);
                }
                else if (area == "versions" && file.EndsWith(".json.gz", StringComparison.Ordinal))
                {
                    using var input = File.OpenRead(file);
                    using var gzip = new GZipStream(input, CompressionMode.Decompress);
                    KeepDocument(JsonNode.Parse(gzip));
                }
                else if (file.EndsWith(".json", StringComparison.Ordinal))
                {
                    using var input = File.OpenRead(file);
                    KeepDocument(JsonNode.Parse(input));
                }
                else if (area == "trash" && Path.GetDirectoryName(file) == directory &&
                         file.EndsWith(".zip", StringComparison.Ordinal))
                {
                    using var archive = ZipFile.OpenRead(file);
                    foreach (var entry in archive.Entries)
                    {
                        ct.ThrowIfCancellationRequested();
                        var compressed = entry.Name.EndsWith(".sqlite.gz", StringComparison.Ordinal);
                        if (IsRoomLibrary(entry.Name))
                        {
                            using var input = entry.Open();
                            await ScanArchivedRoom(root, input, KeepDocument, ct);
                        }
                        else if (entry.Name == ChatsLibrary.FileName)
                        {
                            using var input = entry.Open();
                            await ScanArchivedChats(root, input, KeepDocument, ct);
                        }
                        else if (compressed || entry.Name.EndsWith(".sqlite", StringComparison.Ordinal))
                        {
                            using var input = entry.Open();
                            await KeepLegacySnapshot(input, compressed);
                        }
                        else if (entry.Name == RunTraceJournal.FileName)
                        {
                            using var input = entry.Open();
                            using var reader = new StreamReader(input);
                            while (reader.ReadLine() is { } line)
                            {
                                if (line.Length == 0) continue;
                                try { KeepDocument(JsonNode.Parse(line)); }
                                catch (System.Text.Json.JsonException) { }
                            }
                        }
                        else if (entry.Name.EndsWith(".json", StringComparison.Ordinal))
                        {
                            using var input = entry.Open();
                            KeepDocument(JsonNode.Parse(input));
                        }
                    }
                }
            }
        }
        foreach (var file in chunks.Values.SelectMany(files => files))
        {
            ct.ThrowIfCancellationRequested();
            Try(() => AgentContainer.PruneBlob(file, old));
        }
        foreach (var file in candidates.Values)
        {
            ct.ThrowIfCancellationRequested();
            Try(() => File.Delete(file));
        }
    }

    internal static async Task<int> MigrateAsync(string root, Action<int, int> progress, CancellationToken ct,
        Action? onInvalidRoom = null)
    {
        ct.ThrowIfCancellationRequested();
        foreach (var area in new[] { "versions", VersionBlocks.Area, "conversations" })
        {
            var directory = Path.Combine(root, area);
            if (Directory.Exists(directory) && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Redirected storage directory.");
        }
        var work = new List<(string Path, string[]? Rooms)>();
        foreach (var version in ShortIdDirectories(root, "versions", ct))
            if (!File.Exists(Path.Combine(version, "blocks-v1"))) work.Add((version, null));
        foreach (var directory in Directories(root, "conversations", ct))
        {
            var preset = Path.GetFileName(directory);
            if (!WorkspaceIds.IsValid(preset)) continue;
            var rooms = Cancellable(Directory.EnumerateFiles(directory, "*.json", Safe), ct)
                .Where(file => !File.Exists(Path.ChangeExtension(file, ".library")))
                .Select(file => Path.GetFileNameWithoutExtension(file)).Where(WorkspaceIds.IsValid).ToArray();
            if (rooms.Length > 0) work.Add((preset, rooms));
        }
        var total = work.Sum(group => group.Rooms?.Length ?? 1);
        if (total == 0) return 0;
        progress(0, total);
        var completed = 0;
        var failed = 0;
        var gate = new Lock();
        var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 4) };
        await Parallel.ForEachAsync(work, options, async (group, token) =>
        {
            // Only one writer per preset. Independent snapshots share immutable, content-addressed blocks.
            for (var i = 0; i < (group.Rooms?.Length ?? 1); i++)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (group.Rooms is null) await CompactVersion(group.Path, token);
                    else Workspace.MigrateRoom(root, group.Path, group.Rooms[i], token);
                }
                // Local data damage cannot be repaired by retrying the entire startup.
                // Leave the original in place. Select and the next startup retry it.
                // I/O failures and incomplete snapshot migration still gate startup.
                catch (Exception error) when (group.Rooms is not null && onInvalidRoom is not null &&
                    error is JsonException or InvalidDataException)
                {
                    onInvalidRoom();
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    Interlocked.Increment(ref failed);
                }
                lock (gate)
                {
                    completed++;
                    if (completed < total && completed % Math.Max(1, total / 100) == 0) progress(completed, total);
                }
            }
        });
        return failed;
    }

    private static async Task CompactVersion(string version, CancellationToken ct)
    {
        if (File.Exists(Path.Combine(version, "blocks-v1"))) return;
        foreach (var file in Directory.EnumerateFiles(version, "*", Safe))
        {
            ct.ThrowIfCancellationRequested();
            var path = file.EndsWith(".gz", StringComparison.Ordinal) ? file[..^3] : file;
            if (!path.EndsWith(".json", StringComparison.Ordinal) && !path.EndsWith(".sqlite", StringComparison.Ordinal)) continue;
            if (File.Exists(path + VersionBlocks.Extension)) continue;
            using var input = OpenLegacy(path);
            var provisional = path + "." + JsonValues.NewId() + ".tmp";
            try
            {
                await VersionBlocks.SaveAsync(provisional, input, ct);
                await using var restored = await VersionBlocks.OpenAsync(provisional, ct);
                using var original = OpenLegacy(path);
                VerifyMigration(original, restored, ct);
                ct.ThrowIfCancellationRequested();
                File.Move(provisional + VersionBlocks.Extension, path + VersionBlocks.Extension);
            }
            finally { File.Delete(provisional + VersionBlocks.Extension); }
        }
        MarkCompact(version);
    }

    internal static void VerifyMigration(Stream original, Stream restored, CancellationToken ct)
    {
        if (!WorkspaceTransfer.SameContents(original, restored, ct))
            throw new InvalidDataException("Snapshot migration verification failed.");
    }

    internal static void MarkCompact(string version) => AtomicFile.Write(Path.Combine(version, "blocks-v1"), "1");

    private static void PruneBlocks(string root, DateTime old, CancellationToken ct)
    {
        var area = Path.Combine(root, VersionBlocks.Area);
        if (!Directory.Exists(area)) return;
        var unused = Cancellable(Directory.EnumerateFiles(area, "*", Safe), ct)
            .Where(file => AgentContainer.IsHash(Path.GetFileName(file)) && File.GetLastWriteTimeUtc(file) < old)
            .ToHashSet(StringComparer.Ordinal);
        if (unused.Count == 0) return;
        foreach (var folder in Directories(root, "versions", ct))
        foreach (var file in Directory.EnumerateFiles(folder, "*.blocks", Safe))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var hash in Cancellable(VersionBlocks.Read(file).Hashes, ct)) unused.Remove(VersionBlocks.Blob(root, hash));
        }
        foreach (var blob in unused)
        {
            ct.ThrowIfCancellationRequested();
            AgentContainer.PruneBlob(blob, old);
        }
    }

    private static bool IsRoomLibrary(string path) =>
        path.EndsWith(".library", StringComparison.Ordinal) && WorkspaceIds.IsValid(Path.GetFileNameWithoutExtension(path));

    private static async Task PruneVersions(string root, DateTime old, CancellationToken ct)
    {
        var unused = ShortIdDirectories(root, "versions", ct)
            .Where(folder => Directory.GetLastWriteTimeUtc(folder) < old)
            .ToDictionary(folder => Path.GetFileName(folder), StringComparer.Ordinal);
        if (unused.Count == 0) return;
        void KeepReferences(JsonNode? node)
        {
            ct.ThrowIfCancellationRequested();
            if (node is JsonArray array)
                foreach (var child in array) KeepReferences(child);
            if (node is not JsonObject document) return;
            unused.Remove(document.GetString("version"));
            foreach (var (_, child) in document) KeepReferences(child);
        }
        void KeepFile(string file)
        {
            using var input = File.OpenRead(file);
            ct.ThrowIfCancellationRequested();
            KeepReferences(JsonNode.Parse(input));
        }
        void KeepRooms(string directory)
        {
            // The retained JSON backup can refer to older versions than the
            // migrated Library. Scan both representations independently.
            foreach (var file in Directory.EnumerateFiles(directory, "*.json", Safe).Where(file => Path.GetFileName(file) != "preset.json"))
                KeepFile(file);
            foreach (var file in Directory.EnumerateFiles(directory, "*.library", Safe).Where(IsRoomLibrary))
            {
                ct.ThrowIfCancellationRequested();
                RoomLibrary.Scan(file, KeepReferences, ct);
            }
            foreach (var file in Directory.EnumerateFiles(directory, ChatsLibrary.FileName, Safe))
            {
                ct.ThrowIfCancellationRequested();
                ChatsLibrary.Scan(file, KeepReferences, ct);
            }
        }
        foreach (var preset in Directories(root, "conversations", ct)) KeepRooms(preset);
        foreach (var preset in Directories(root, "preset_sessions", ct))
        {
            var transcript = Path.Combine(preset, "blocks.json");
            if (File.Exists(transcript)) KeepFile(transcript);
        }
        var trash = Path.Combine(root, "trash");
        if (Directory.Exists(trash))
        {
            foreach (var folder in ShortIdDirectories(root, "trash", ct))
            {
                KeepRooms(folder);
                var rooms = Path.Combine(folder, "conversations");
                if (Directory.Exists(rooms)) KeepRooms(rooms);
                var transcript = Path.Combine(folder, "preset-session", "blocks.json");
                if (File.Exists(transcript)) KeepFile(transcript);
            }
            foreach (var file in Directory.EnumerateFiles(trash, "*.zip", Safe).Where(file => VersionName(file[..^4])))
            {
                using var archive = ZipFile.OpenRead(file);
                foreach (var entry in Cancellable(archive.Entries, ct).Where(entry => (entry.Name.EndsWith(".json", StringComparison.Ordinal) || IsRoomLibrary(entry.Name) || entry.Name == ChatsLibrary.FileName) &&
                    entry.Name != "preset.json" && (entry.Name == entry.FullName ||
                    entry.FullName == "conversations/" + entry.Name || entry.FullName == "preset-session/blocks.json")))
                {
                    using var input = entry.Open();
                    if (IsRoomLibrary(entry.Name)) await ScanArchivedRoom(root, input, KeepReferences, ct);
                    else if (entry.Name == ChatsLibrary.FileName) await ScanArchivedChats(root, input, KeepReferences, ct);
                    else KeepReferences(JsonNode.Parse(input));
                }
            }
        }
        foreach (var folder in unused.Values)
        {
            ct.ThrowIfCancellationRequested();
            Try(() => DeleteDirectory(folder, ct));
        }
    }

    private static async Task PackTrash(string folder, CancellationToken ct)
    {
        if (HasLinks(folder, ct)) return;
        var archive = folder + ".zip";
        if (File.Exists(archive)) return;
        var temporary = archive + ".tmp";
        try
        {
            File.Delete(temporary);
            await ZipFile.CreateFromDirectoryAsync(folder, temporary, CompressionLevel.Fastest, false, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, archive);
            // Once published, finish the handoff so a retry cannot leave two trash entries.
            DeleteDirectory(folder, CancellationToken.None);
        }
        finally { File.Delete(temporary); }
    }

    private static void DeleteDirectory(string folder, CancellationToken ct)
    {
        if (!HasLinks(folder, ct)) Directory.Delete(folder, recursive: true);
    }

    private static bool HasLinks(string folder, CancellationToken ct)
    {
        foreach (var file in Directory.EnumerateFileSystemEntries(folder))
        {
            ct.ThrowIfCancellationRequested();
            var attributes = File.GetAttributes(file);
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory) && HasLinks(file, ct))
                return true;
        }
        return false;
    }

    // Check before filtering and building candidate sets. Most files in a large
    // block store may be too recent to ever reach the deletion loop.
    private static IEnumerable<T> Cancellable<T>(IEnumerable<T> entries, CancellationToken ct)
    {
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            yield return entry;
        }
    }

    private static IEnumerable<string> Directories(string root, string name, CancellationToken ct)
    {
        var directory = Path.Combine(root, name);
        return Directory.Exists(directory) ? Cancellable(Directory.EnumerateDirectories(directory, "*", Safe), ct) : [];
    }

    // Versions, trash entries and scratch runs all use the short ID generated by JsonValues.NewId.
    private static IEnumerable<string> ShortIdDirectories(string root, string area, CancellationToken ct) =>
        Directories(root, area, ct).Where(VersionName);

    private static bool VersionName(string directory)
    {
        var name = Path.GetFileName(directory);
        return name.Length == 12 && name.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    // Skip unverified data on a failed scan. Cancellation must propagate to the queue.
    internal static bool CanSkip(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or JsonException or InvalidOperationException;

    private static void Try(Action action)
    {
        try { action(); }
        catch (Exception error) when (CanSkip(error)) { }
    }

    private static async Task TryAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception error) when (CanSkip(error)) { }
    }
}
