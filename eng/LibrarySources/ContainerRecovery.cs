using System.Text.Json.Nodes;
using MiniRP.Core;

internal static class ContainerRecovery
{
    private const string LockFile = ".minirp-desktop-host.lock";

    internal static async Task Run(string source, string preset, string room, string? destination, CancellationToken ct)
    {
        source = Path.GetFullPath(source);
        preset = WorkspaceIds.Require(preset);
        var database = room == "preset"
            ? SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(source, preset))
            : SessionFiles.Conversation(Path.Combine(source, "conversations", preset, WorkspaceIds.Require(room)), "chat");
        CheckUnlinked(database);
        if (!File.Exists(database)) throw new IOException("The source session does not exist.");
        var lockPath = Path.Combine(source, LockFile);
        CheckUnlinked(lockPath);
        // Require the application to be closed. Hold any existing desktop
        // ownership lock read-only for the duration of the recovery.
        using var lease = File.Exists(lockPath) ? File.Open(lockPath, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        var rollback = await Verify(source, preset, database, ct);
        if (destination is null) return;

        destination = Path.GetFullPath(destination);
        var parent = Path.GetDirectoryName(destination) ?? throw new IOException("Choose a new recovery directory.");
        CheckUnlinked(parent);
        if (!Directory.Exists(parent) || File.Exists(destination) || Directory.Exists(destination) ||
            IsWithin(source, destination) || IsWithin(destination, source))
            throw new IOException("Choose a new recovery directory outside the source workspace.");

        var stage = Path.Combine(parent, ".minirp-recovery-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            CopyFolder(source, stage, ct, top: true);
            var copyDatabase = Path.Combine(stage, Path.GetRelativePath(source, database));
            var copied = await Verify(stage, preset, copyDatabase, ct);
            if (!JsonNode.DeepEquals(rollback, copied)) throw new IOException("The source checkpoint changed during recovery.");
            using (var db = MemoryDb.OpenScratch(copyDatabase))
                db.WriteInternal((AgentContainer.StateKey, JsonValues.Serialize(copied)));
            using (var db = MemoryDb.ReadOnly(copyDatabase))
                if (!JsonNode.DeepEquals(copied, JsonValues.ParseObject(db.Get(AgentContainer.StateKey)!)))
                    throw new IOException("The recovery checkpoint could not be verified.");
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    internal static async Task ExportOriginal(string source, string preset, string room, string destination, CancellationToken ct)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        preset = WorkspaceIds.Require(preset);
        var database = room == "preset" ? SessionFiles.PresetDatabase(SessionFiles.PresetDirectory(source, preset)) :
            SessionFiles.Conversation(Path.Combine(source, "conversations", preset, WorkspaceIds.Require(room)), "chat");
        CheckUnlinked(database);
        var lockPath = Path.Combine(source, LockFile);
        CheckUnlinked(lockPath);
        using var lease = File.Exists(lockPath) ? File.Open(lockPath, FileMode.Open, FileAccess.Read, FileShare.None) : null;
        JsonObject state;
        using (var db = MemoryDb.ReadOnly(database))
            state = JsonValues.ParseObject(db.Get(AgentContainer.StateKey) ?? throw new IOException("No workspace checkpoint found."));
        var original = AgentContainer.IsLayerCheckpoint(state) ? AgentContainer.OriginalLayerDisk(state) : state;
        if (original is null) throw new IOException("This workspace has no original legacy disk.");
        var parent = Path.GetDirectoryName(destination) ?? throw new IOException("Choose a new offline recovery directory.");
        CheckUnlinked(parent);
        if (!Directory.Exists(parent) || File.Exists(destination) || Directory.Exists(destination) ||
            IsWithin(source, destination) || IsWithin(destination, source))
            throw new IOException("Choose a new recovery directory outside the source workspace.");
        var stage = Path.Combine(parent, ".minirp-legacy-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var hashes = new List<string>();
            async Task WriteDisk(string name, JsonObject checkpoint)
            {
                foreach (var (chunkHash, _) in AgentContainer.ChunkReferences(checkpoint).Distinct())
                    CheckUnlinked(AgentContainer.Blob(source, preset, chunkHash));
                var path = Path.Combine(stage, name);
                await AgentContainer.Restore(source, preset, path, checkpoint, ct);
                await AgentContainer.VerifyRestoredDisk(path, checkpoint, ct);
                await using var disk = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
                disk.Flush(flushToDisk: true);
                var hash = await System.Security.Cryptography.SHA256.HashDataAsync(disk, ct);
                hashes.Add(Convert.ToHexStringLower(hash) + "  " + name);
            }

            void WriteMetadata(string name, string content)
            {
                using var file = new FileStream(Path.Combine(stage, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                // The checksum file must be readable by ordinary sha256sum/shasum.
                file.Write(System.Text.Encoding.UTF8.GetBytes(content));
                file.Flush(flushToDisk: true);
            }

            await WriteDisk("workspace.raw", original);
            if (AgentContainer.LegacyRollback(original) is { } rollback)
                await WriteDisk("pre-arm64.raw", rollback);
            WriteMetadata("checkpoint.json", JsonValues.Serialize(original));
            WriteMetadata("SHA256SUMS", string.Join("\n", hashes) + "\n");
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage, destination);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
    }

    private static async Task<JsonObject> Verify(string root, string preset, string database, CancellationToken ct)
    {
        JsonObject state;
        using (var db = MemoryDb.ReadOnly(database))
            state = JsonValues.ParseObject(db.Get(AgentContainer.StateKey) ?? throw new IOException("No container checkpoint found."));
        var disk = AgentContainer.IsLayerCheckpoint(state) ? AgentContainer.OriginalLayerDisk(state) : state;
        var rollback = disk is null ? null : AgentContainer.LegacyRollback(disk);
        if (rollback is null) throw new IOException("No pre-ARM64 checkpoint found.");
        foreach (var (hash, blockSize) in AgentContainer.ChunkReferences(rollback).Distinct())
        {
            ct.ThrowIfCancellationRequested();
            var blob = AgentContainer.Blob(root, preset, hash);
            CheckUnlinked(blob);
            await AgentContainer.ValidateChunk(blob, hash, ct, blockSize);
        }
        return rollback;
    }

    private static void CopyFolder(string source, string destination, CancellationToken ct, bool top = false)
    {
        foreach (var path in Directory.EnumerateFileSystemEntries(source))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (top && name == LockFile) continue;
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A linked path prevents a safe offline recovery.");
            var target = Path.Combine(destination, name);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                Directory.CreateDirectory(target);
                CopyFolder(path, target, ct);
            }
            else File.Copy(path, target);
        }
    }

    private static void CheckUnlinked(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A linked path prevents a safe offline recovery.");
        }
    }

    private static bool IsWithin(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}
