using System.Collections.Concurrent;
using System.IO.Compression;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentContainer(AgentContainer.Rooms rooms, AgentAssets assets, MemoryDb db, string preset, string room,
    string? presetDatabase = null, Action? notificationQueued = null)
{
    internal const string StateKey = "_context/container";
    internal const string Storage = "containers";
    internal const string JobPrefix = "_context/shell-job/";
    internal static string ShellJobsHook => WorkspaceSkill.Contract.Url("shellJobs");
    private const int HeaderSize = 64 * 1024;
    private const int LegacyChunk = 4 * 1024 * 1024;
    internal const int Chunk = 256 * 1024;
    private const long LegacyCapacity = 512L * 1024 * 1024;
    private const int MaxSynchronousOutput = 1024 * 1024;
    private static readonly ConcurrentDictionary<(string Database, string Key), byte> Jobs = new();
    private static readonly ConcurrentDictionary<string, byte> ActiveRuns = new();
    internal static bool ActiveRun(string directory) => ActiveRuns.ContainsKey(directory);

    private static readonly Lock BlobLock = new();

    // A checkpoint or import may reuse old content while maintenance scans the sessions.
    internal static bool ReuseBlob(string path)
    {
        lock (BlobLock)
        {
            if (!File.Exists(path)) return false;
            if (File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-1))
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return true;
        }
    }

    internal static void PruneBlob(string path, DateTime old)
    {
        lock (BlobLock)
        {
            if (File.GetLastWriteTimeUtc(path) < old) File.Delete(path);
        }
    }

    internal AgentWorkspace Workspace => new(RunTyped, WorkspaceFile,
        presetDatabase ?? preset + "/" + room, () => rooms.ShellJobs.Open(db, HarnessExecution.Current));

    private static string JobDatabase(MemoryDb db) => Path.GetFullPath(db.Path);

    internal sealed class JobHooks
    {
        private readonly Lock gate = new();
        private readonly Dictionary<(string Database, string Owner), WeakReference<SkillHook<ShellResult[]>>> sources = new();

        internal FlowSession.Binding Open(MemoryDb db, HarnessExecution? caller)
        {
            var owner = caller?.Subject ?? "";
            var key = (JobDatabase(db), owner);
            lock (gate)
            {
                if (!sources.TryGetValue(key, out var reference) || !reference.TryGetTarget(out var source))
                {
                    foreach (var dead in sources.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToArray())
                        sources.Remove(dead);
                    RecoverJobs(db);
                    source = WorkspaceSkill.NewShellJobs();
                    sources[key] = new(source);
                    Publish(db, caller);
                }
                // An active binding keeps its source alive across session replacements.
                return source.Source.Binding with { Authorize = asset => source.Source.Binding.Authorize(asset) };
            }
        }

        internal void Publish(MemoryDb db, HarnessExecution? caller)
        {
            lock (gate)
            {
                var owner = caller?.Subject ?? "";
                if (!sources.TryGetValue((JobDatabase(db), owner), out var reference) || !reference.TryGetTarget(out var source)) return;
                source.Publish(db.Query("""
                    SELECT key,content FROM entries WHERE key GLOB ? AND
                        (json_extract(content, '$.owner') = ? OR
                         (? = 1 AND coalesce(json_extract(content, '$.owner'), '') = ''))
                    ORDER BY updated_at DESC, rowid DESC LIMIT 128
                    """, JobPrefix + "*", owner, caller?.Kind == "plugin" ? 0 : 1)
                    .Select(row => ReadShellResult(JsonValues.ParseObject(row["content"]), row["key"])).ToArray());
            }
        }
    }

    private Task<JsonObject> WorkspaceFile(JsonObject request, string? staging, CancellationToken ct) =>
        rooms.Use(preset, room, presetDatabase, async vm =>
        {
            if (!vm.SupportsFileSystem) throw new IOException("This workspace image does not support ContainerFS.");
            var method = request.GetString("method");
            PluginRuntime.AssetContent? upload = null;
            if (method == "write")
            {
                var length = new FileInfo(staging!).Length;
                if (length > MessageAttachments.MaxAssetBytes) throw new IOException("File exceeds the mailbox transfer limit.");
                upload = new("application/octet-stream", length, token => PluginAssetStore.ReadFile(staging!, token));
            }
            var response = await vm.Command(request, upload, ct);
            if (response.GetString("error") is { Length: > 0 } error) throw new IOException(error);
            if (method == "read")
            {
                var size = response.GetInt32("size", -1);
                if (size < 0 || size > MessageAttachments.MaxAssetBytes) throw new IOException("Invalid workspace transfer size.");
                await using var source = vm.ReadOutput();
                await using var target = new FileStream(staging!, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                await CopyExactly(source, target, size, ct);
            }
            return response;
        }, ct);

    public AgentSkill Skill(string role)
    {
        var workspace = Workspace;
        var shell = workspace.Shell;
        return WorkspaceSkill.Contract.Bind(role, false,
            [shell with { Behavior = shell.Behavior with { Result = SkillResult.Shell } }],
            new() { ["shellJobs"] = (workspace.OpenShellJobs(), WorkspaceSkill.DescribeHooks().Single()) }, linuxFiles: workspace,
            important: "Prefer FFmpeg and Curl for media and network operations when available.",
            instructions: "Commands start in /workspace, which is saved with this " + (presetDatabase is null ? "room. " : "preset. ") +
                "Background processes remain active while the workspace is open. " +
                "Collect api.Hooks.stateFlow((await api.Skills.open('minirp://skills/minirp.api/workspace')).shellJobs) and match dbKey. " +
                "Use api.Storage.getContainer('workspace'), api.ContainerFS and api.Assets to transfer files.");
    }

    private async Task<ShellResult> RunTyped(ShellInput input, CancellationToken ct)
    {
        var seconds = input.Seconds ?? 0;
        var memory = Math.Clamp(input.MemoryMiB ?? 2048, 256, 2048);
        return input.Async == true
            ? await StartShell(input.Command, seconds, memory, ct)
            : ReadShellResult(await Run(input.Command, seconds, memory, assets.Output, null, ct));
    }

    private static ShellResult ReadShellResult(JsonObject? result, string? jobKey = null) =>
        new(result?["exit_code"]?.GetValue<int>(), result?["output"]?.GetValue<string>(),
            result?["output_truncated"]?.GetValue<bool>(), result?["output_bytes"]?.GetValue<int>(),
            result?["status"]?.GetValue<string>(), jobKey ?? result?["db_key"]?.GetValue<string>(),
            result.GetString("asset_url") is { Length: > 0 } url ? new AssetURL(url) : null,
            result?["error"]?.GetValue<string>(), result?["timed_out"]?.GetValue<bool>(),
            result?["size"]?.GetValue<int>(), result?["instruction"]?.GetValue<string>());

    internal static JsonObject? ReadOwnedShellJob(MemoryDb db, string key, HarnessExecution? caller)
    {
        if (db.Get(key) is not { } text) return null;
        var state = JsonValues.ParseObject(text);
        var owner = state.GetString("owner");
        return (owner.Length > 0 ? caller?.Subject != owner : caller?.Kind == "plugin") ? null : state;
    }

    private async Task<ShellResult> StartShell(string command, int seconds, int memory, CancellationToken ct)
    {
        var output = await assets.Output.Store("", "shell-output.txt", "text/plain", null, ct);
        var url = output.GetString("asset_url");
        var key = JobPrefix + WorkspaceIds.New();
        var connection = MemoryDb.OpenScratch(db.Path);
        var caller = HarnessExecution.Current;
        var owner = caller?.Subject ?? "";
        Jobs[(JobDatabase(db), key)] = 0;
        var status = new JsonObject { ["db_key"] = key, ["asset_url"] = url, ["status"] = "running", ["owner"] = owner };
        try { db.Write(key, JsonValues.Serialize(status), internalWrite: true); }
        catch
        {
            Jobs.TryRemove((JobDatabase(db), key), out _);
            connection.Dispose();
            throw;
        }
        var started = ReadShellResult(status, key);
        rooms.ShellJobs.Publish(db, caller);
        _ = Task.Run(() => CompleteShell(command, seconds, memory, connection, key, url, caller));
        return started;
    }

    private async Task CompleteShell(string command, int seconds, int memory, MemoryDb connection, string key, string url,
        HarnessExecution? caller)
    {
        using (connection)
        {
            var status = new JsonObject { ["asset_url"] = url, ["status"] = "failed", ["owner"] = caller?.Subject ?? "" };
            try
            {
                using var assetConnection = assets.DatabasePath == connection.Path ? null : MemoryDb.OpenScratch(assets.DatabasePath);
                var result = await Run(command, seconds, memory,
                    assets.Output.WithDatabase(assetConnection ?? connection), url, rooms.Lifetime);
                if (result["exit_code"] is { } code) status["exit_code"] = code.DeepClone();
                if (result["timed_out"] is { } timedOut) status["timed_out"] = timedOut.DeepClone();
                if (result["error"] is { } error) status["error"] = error.DeepClone();
                else if (result.GetInt32("exit_code", -1) == 0) status["status"] = "success";
            }
            catch (OperationCanceledException) when (rooms.Lifetime.IsCancellationRequested)
            { status["error"] = "The shell job was interrupted before it finished."; }
            catch (Exception error) { status["error"] = error.Message; }
            ToolDiagnostics.AnnotateResult("shell", "container", status, SkillResult.Shell);
            try
            {
                connection.Write(key, JsonValues.Serialize(status), internalWrite: true);
                var queued = AgentRun.QueueShellUpdate(connection, key, status);
                rooms.ShellJobs.Publish(connection, caller);
                if (queued) notificationQueued?.Invoke();
            }
            catch (Exception error) when (error is InvalidOperationException or IOException)
            {
                System.Diagnostics.Trace.TraceError("Could not update shell job {0}: {1}", key, error.Message);
            }
            finally { Jobs.TryRemove((JobDatabase(connection), key), out _); }
        }
    }

    internal static bool IsJobKey(string key) => key.StartsWith(JobPrefix, StringComparison.Ordinal);

    internal static void RecoverJobs(MemoryDb db)
    {
        var database = JobDatabase(db);
        foreach (var row in db.Query("SELECT key, content FROM entries WHERE key GLOB '_context/shell-job/*'"))
        {
            var key = row["key"];
            if (Jobs.ContainsKey((database, key))) continue;
            var status = JsonValues.ParseObject(db.Get(key) ?? "{}");
            if (status.GetString("status") != "running") continue;
            MarkInterrupted(db, key, status);
        }
    }

    private static void MarkInterrupted(MemoryDb db, string key, JsonObject status)
    {
        status["status"] = "failed";
        status["error"] = "The shell job was interrupted before it finished.";
        ToolDiagnostics.AnnotateResult("shell", "container", status, SkillResult.Shell);
        db.Write(key, JsonValues.Serialize(status), internalWrite: true);
        AgentRun.QueueShellUpdate(db, key, status);
    }

    private Task<JsonObject> Run(string command, int seconds, int memory,
        AgentToolOutput output, string? outputUrl, CancellationToken ct)
        => rooms.Use(preset, room, presetDatabase, async vm =>
        {
            var request = new JsonObject { ["op"] = "shell", ["command"] = command,
                ["seconds"] = seconds, ["memory_mib"] = memory, ["size"] = 0, ["asset_output"] = outputUrl is not null };
            var response = await vm.Command(request, null, ct);
            var error = response.GetString("error");
            if (error.Length > 0 && !response.ContainsKey("exit_code")) throw new IOException(error);
            response.Remove("id");
            response.Remove("frozen");
            if (response.ContainsKey("size") || outputUrl is not null)
            {
                JsonObject stored;
                if (response.ContainsKey("size"))
                {
                    var size = response.GetInt32("size", -1);
                    if (size < 0 || size > MessageAttachments.MaxAssetBytes) throw new IOException("Invalid shell output size.");
                    await using var result = vm.ReadOutput();
                    if (outputUrl is null)
                    {
                        var bytes = new byte[Math.Min(size, MaxSynchronousOutput)];
                        await result.ReadExactlyAsync(bytes, ct);
                        var complete = size == bytes.Length;
                        var text = new char[bytes.Length];
                        var length = Encoding.UTF8.GetDecoder().GetChars(bytes, text, flush: complete);
                        response["output"] = new string(text, 0, length);
                        response.Remove("size");
                        if (!complete)
                        {
                            response["output_truncated"] = true;
                            response["output_bytes"] = size;
                        }
                        return response;
                    }
                    stored = await output.StoreStream("shell-output.txt", "text/plain", outputUrl,
                        (destination, token) => CopyExactly(result, destination, size, token), ct);
                }
                else stored = await output.Store(response.GetString("output"), "shell-output.txt", "text/plain", outputUrl, ct);
                response.Remove("output");
                foreach (var (field, value) in stored) response[field] = JsonValues.Clone(value);
            }
            return response;
        }, ct);

    private static JsonArray QemuArguments(bool microVm, bool initialize)
    {
        string Block(string drive, int address) => microVm
            ? $"virtio-blk-device,drive=minirp-{drive},serial=minirp-{drive}"
            : $"virtio-blk-pci,drive=minirp-{drive},addr=0x{address:x}";
        var boot = "console=ttyS0 rdinit=/init quiet panic=-1";
        if (microVm) boot += " reboot=t minirp.microvm=1";
        if (initialize) boot += " minirp.initialize=1";
        return new(
            "-machine", microVm ? "microvm,acpi=off,x-option-roms=off" : "q35", "-cpu", "qemu64",
            "-m", "2048", "-object", "memory-backend-ram,id=room-ram,size=2G,prealloc=off",
            "-machine", "memory-backend=room-ram",
            "-smp", "2", "-nodefaults", "-no-user-config", "-display", "none", "-monitor", "none", "-no-reboot",
            "-serial", "file:console.log", "-kernel", "{kernel}", "-initrd", "{initrd}",
            "-append", boot,
            "-drive", "file={rootfs},if=none,id=minirp-root,format=raw,readonly=on",
            "-device", Block("root", 5),
            "-drive", "file=workspace.raw,if=none,id=minirp-workspace,format=raw,discard=unmap,detect-zeroes=unmap",
            "-device", Block("workspace", 6),
            "-drive", "file=mailbox.raw,if=none,id=minirp-mailbox,format=raw",
            "-device", Block("mailbox", 7),
            "-netdev", "user,id=outbound", "-device",
            microVm ? "virtio-net-device,netdev=outbound" : "virtio-net-pci,netdev=outbound,addr=0x8,romfile=");
    }

    internal static async Task Restore(string root, string preset, string path, JsonObject? previous, CancellationToken ct)
    {
        var (size, block, chunks) = previous is null ? (LegacyCapacity, Chunk, new Dictionary<long, string>()) : Layout(previous);
        await using var disk = File.Create(path);
        SparseDisk.Initialize(disk, size, Chunk);
        var bytes = new byte[block];
        foreach (var (index, hash) in chunks)
        {
            await ReadChunk(Blob(root, preset, hash), hash, bytes, ct);
            await SparseDisk.RestorePages(disk, index * block, bytes, ct);
        }
    }

    internal static async Task<JsonObject> Checkpoint(string root, string preset, string path, string image, CancellationToken ct)
    {
        var chunks = new JsonObject();
        var bytes = new byte[Chunk];
        await using var disk = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (disk.Length < LegacyCapacity || disk.Length % Chunk != 0) throw new IOException("Invalid workspace disk size.");
        foreach (var index in SparseDisk.Blocks(disk, Chunk, ct))
        {
            var read = 0;
            while (read < bytes.Length)
            {
                var count = await RandomAccess.ReadAsync(disk.SafeFileHandle, bytes.AsMemory(read), index * Chunk + read, ct);
                if (count == 0) throw new EndOfStreamException();
                read += count;
            }
            if (!bytes.AsSpan().ContainsAnyExcept((byte)0)) continue;
            var hash = Hash(bytes);
            chunks[index.ToString(CultureInfo.InvariantCulture)] = hash;
            var target = Blob(root, preset, hash);
            await WriteChunk(target, bytes, ct);
        }
        return new() { ["version"] = 3, ["image"] = image, ["bytes"] = disk.Length, ["chunks"] = chunks };
    }

    internal static IEnumerable<string> References(JsonObject state) => Layout(state).Chunks.Values;

    internal static int BlockSize(JsonObject state) => state.GetInt32("version", 1) == 3 ? Chunk : LegacyChunk;

    private static (long Size, int Block, Dictionary<long, string> Chunks) Layout(JsonObject state)
    {
        if (!IsHash(state.GetString("image"))) throw new InvalidDataException("Invalid container image.");
        var chunks = new Dictionary<long, string>();
        if (state.GetInt32("version", 1) == 1 && state["chunks"] is JsonArray legacy && legacy.Count == LegacyCapacity / LegacyChunk)
        {
            for (var i = 0; i < legacy.Count; i++)
            {
                if (legacy[i] is not JsonValue item || !item.TryGetValue<string>(out var hash) || hash.Length > 0 && !IsHash(hash))
                    throw new InvalidDataException("Invalid container disk extent.");
                if (hash.Length > 0) chunks[i] = hash;
            }
            return (LegacyCapacity, LegacyChunk, chunks);
        }
        var block = BlockSize(state);
        if (state.GetInt32("version") is not (2 or 3) || state["chunks"] is not JsonObject extents ||
            state["bytes"] is not JsonValue value || !value.TryGetValue<long>(out var size) ||
            size < LegacyCapacity || size % block != 0)
            throw new InvalidDataException("Invalid container checkpoint.");
        foreach (var (key, node) in extents)
        {
            if (!long.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index >= size / block || key != index.ToString(CultureInfo.InvariantCulture) ||
                node is not JsonValue item || !item.TryGetValue<string>(out var hash) || !IsHash(hash))
                throw new InvalidDataException("Invalid container disk extent.");
            chunks.Add(index, hash);
        }
        return (size, block, chunks);
    }

    internal static string Blob(string root, string preset, string hash) => Path.Combine(root, Storage, WorkspaceIds.Require(preset), hash);
    internal static bool IsHash(string hash) => hash.Length == 64 && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal const int MaxChunkFileBytes = LegacyChunk + 65536;
    internal static async Task ValidateChunk(string path, string hash, CancellationToken ct, int expected = 0)
    {
        if (expected == 0)
        {
            using var file = File.OpenRead(path);
            expected = file.ReadByte() == 3 ? Chunk : LegacyChunk;
        }
        await ReadChunk(path, hash, new byte[expected], ct);
    }

    internal static async Task WriteChunk(string target, byte[] bytes, CancellationToken ct)
    {
        if (ReuseBlob(target)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + "." + JsonValues.NewId() + ".tmp";
        try
        {
            await using (var file = File.Create(temporary, 65536, FileOptions.Asynchronous))
            {
                file.WriteByte(3);
                await using var encoded = new BrotliStream(file, CompressionLevel.Fastest);
                await encoded.WriteAsync(bytes, ct);
            }
            ct.ThrowIfCancellationRequested();
            // Another branch may have published the same immutable chunk while we encoded it.
            // Replacing it can fail on Windows when a restore already has the winning file open.
            try { File.Move(temporary, target); }
            catch (IOException) when (ReuseBlob(target)) { }
        }
        finally { File.Delete(temporary); }
    }

    internal static async Task ReadChunk(string path, string hash, byte[] bytes, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        if (file.Length > MaxChunkFileBytes) throw new InvalidDataException("A container checkpoint is too large.");
        if (bytes.Length != LegacyChunk && file.ReadByte() != 3)
            throw new InvalidDataException("Invalid workspace chunk header.");
        using Stream decoded = bytes.Length != LegacyChunk
            ? new BrotliStream(file, CompressionMode.Decompress)
            : new GZipStream(file, CompressionMode.Decompress);
        await decoded.ReadExactlyAsync(bytes, ct);
        if (decoded.ReadByte() != -1 || Hash(bytes) != hash)
            throw new InvalidDataException("A container checkpoint failed verification.");
    }
    internal static string Hash(byte[] bytes)
    {
        return ContentHash.Hex(bytes);
    }

    private static async Task CopyExactly(Stream input, Stream output, long length, CancellationToken ct)
    {
        var bytes = new byte[65536];
        while (length > 0)
        {
            var count = (int)Math.Min(bytes.Length, length);
            await input.ReadExactlyAsync(bytes.AsMemory(0, count), ct);
            await output.WriteAsync(bytes.AsMemory(0, count), ct);
            length -= count;
        }
    }
}
