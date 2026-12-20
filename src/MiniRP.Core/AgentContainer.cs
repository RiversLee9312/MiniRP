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
    internal const string GuestArchitecture = "aarch64";
    internal const string JobPrefix = "_context/shell-job/";
    internal const string JobRollbackPrefix = "_context/shell-job-rollback/";
    private const int HeaderSize = 64 * 1024;
    private const int LegacyChunk = 4 * 1024 * 1024;
    internal const int Chunk = 256 * 1024;
    private const long LegacyCapacity = 512L * 1024 * 1024;
    private const int MaxSynchronousOutput = 1024 * 1024;
    private static readonly ConcurrentDictionary<(string Database, string Key), ActiveShellJob> Jobs = new();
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
        presetDatabase ?? preset + "/" + room, StartShell, WaitShell, CancelShell,
        id => rooms.ShellJobs.Watch(db, id, HarnessExecution.Current));

    private static string JobDatabase(MemoryDb db) => Path.GetFullPath(db.Path);

    private sealed class ActiveShellJob(CancellationToken lifetime) : IDisposable
    {
        private enum Phase { Running, CancelRequested, Completing }

        private readonly Lock gate = new();
        private readonly CancellationTokenSource execution = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Phase phase;
        private Task cancelling = Task.CompletedTask;

        internal CancellationToken Token => execution.Token;
        internal Task Wait => completion.Task;

        internal bool Cancel()
        {
            lock (gate)
            {
                if (phase != Phase.Running || lifetime.IsCancellationRequested) return false;
                phase = Phase.CancelRequested;
                cancelling = execution.CancelAsync();
                return true;
            }
        }

        internal string Finish(string outcome)
        {
            lock (gate)
            {
                var status = phase == Phase.CancelRequested ? "cancelled" : outcome;
                phase = Phase.Completing;
                return status;
            }
        }

        internal async Task Close()
        {
            completion.TrySetResult();
            try { await cancelling; }
            catch (AggregateException error) { System.Diagnostics.Trace.TraceError("Shell cancellation failed: {0}", error.Message); }
            finally { Dispose(); }
        }

        public void Dispose() => execution.Dispose();
    }

    internal sealed class ShellJobFlows
    {
        private readonly Lock gate = new();
        private readonly Dictionary<(string Database, string Key), WeakReference<FlowTopic>> watchedJobs = new();

        internal FlowSession.Binding Watch(MemoryDb db, string id, HarnessExecution? caller)
        {
            var key = JobPrefix + WorkspaceIds.Require(id);
            var identity = (JobDatabase(db), key);
            JsonObject ReadAuthorized() => ReadOwnedShellJob(db, key, caller) ??
                throw new UnauthorizedAccessException("This Shell job is unavailable in the current session.");
            lock (gate)
            {
                var status = ReadAuthorized();
                if (status.GetString("status") == "running" && !Jobs.ContainsKey(identity))
                {
                    RecoverJobs(db);
                    status = ReadAuthorized();
                }
                if (!watchedJobs.TryGetValue(identity, out var reference) || !reference.TryGetTarget(out var topic))
                {
                    foreach (var dead in watchedJobs.Where(pair => !pair.Value.TryGetTarget(out _)).Select(pair => pair.Key).ToArray())
                        watchedJobs.Remove(dead);
                    topic = new();
                    watchedJobs[identity] = new(topic);
                    PublishJob(topic, status, key);
                }
                return new(topic, _ => { ReadAuthorized(); }, mode =>
                {
                    if (mode != "state") throw new ArgumentException("Shell jobs use StateFlow.");
                    ReadAuthorized();
                }, caller is { Kind: "agent" } ? FlowOrigin.ShellJob(caller.Subject, id) : null);
            }
        }

        internal void PublishJob(MemoryDb db, JsonObject status, string key)
        {
            lock (gate)
            {
                if (watchedJobs.TryGetValue((JobDatabase(db), key), out var reference) && reference.TryGetTarget(out var topic))
                    PublishJob(topic, status, key);
            }
        }

        private static void PublishJob(FlowTopic topic, JsonObject status, string key)
        {
            topic.Emit(ShellJobValue(status, key[JobPrefix.Length..]), null);
            if (status.GetString("status") != "running") topic.Complete();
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
            [shell with { Behavior = shell.Behavior with { Result = SkillResult.Shell } }, .. workspace.ShellControls],
            new(), linuxFiles: workspace,
            important: "The Linux workspace uses ARM64. Rebuild incompatible native dependencies as needed. Prefer FFmpeg and Curl for media and network operations when available.",
            instructions: "Commands start in /workspace, which is saved with this " + (presetDatabase is null ? "room. " : "preset. ") +
                "Use startShell for a Bash job that can outlive this execution. Wait or request cancellation by job ID. " +
                "Use api.Storage.getContainer('workspace'), api.ContainerFS and api.Assets to transfer files.",
            streams: [WorkspaceSkill.MethodWatchShell.Bind(workspace.ReadShell)]);
    }

    private async Task<ShellResult> RunTyped(ShellInput input, CancellationToken ct)
    {
        var seconds = input.Seconds ?? 0;
        var memory = MemoryLimit(input.MemoryMiB);
        return ReadShellResult(await Run(input.Command, seconds, memory, assets.Output, null, ct));
    }

    private static int MemoryLimit(int? requested) => Math.Clamp(requested ?? 2048, 256, 2048);

    private static ShellResult ReadShellResult(JsonObject? result, string? id = null) =>
        new(result?["exit_code"]?.GetValue<int>(), result?["output"]?.GetValue<string>(),
            result?["output_truncated"]?.GetValue<bool>(), result?["output_bytes"]?.GetValue<int>(),
            result?["status"]?.GetValue<string>(), id,
            result?["asset_url"] is { } url ? new AssetURL(AssetUrlValue.Read(url)) : null,
            result?["error"]?.GetValue<string>(), result?["timed_out"]?.GetValue<bool>(),
            result?["size"]?.GetValue<int>(), result?["instruction"]?.GetValue<string>());

    internal static JsonNode ShellJobValue(JsonObject status, string id) =>
        WorkspaceSkill.MethodWaitShell.WriteResult(ReadShellResult(status, id));

    internal static JsonObject? ReadOwnedShellJob(MemoryDb db, string key, HarnessExecution? caller)
    {
        if (db.Get(key) is not { } text || ReadShellRecord(text) is not { } state) return null;
        var owner = state.GetString("owner");
        return owner.Length != 0 && caller?.Subject == owner ? state : null;
    }

    internal static JsonObject? ReadShellRecord(string content)
    {
        try
        {
            if (JsonNode.Parse(content) is not JsonObject state) return null;
            if (state["asset_url"] is JsonValue legacy && legacy.TryGetValue<string>(out var href))
                state["asset_url"] = AssetUrlValue.Write(AssetUrlValue.RequireHref(href));
            else if (state["asset_url"] is { } address) _ = AssetUrlValue.Read(address);
            return state;
        }
        catch (Exception error) when (error is ArgumentException or System.Text.Json.JsonException) { return null; }
    }

    private async Task<ShellResult> WaitShell(ShellJobRequest input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = JobPrefix + WorkspaceIds.Require(input.Id);
        var caller = HarnessExecution.Current;
        var status = OwnedShellJob(key, caller);
        if (status.GetString("status") == "running")
        {
            if (Jobs.TryGetValue((JobDatabase(db), key), out var active)) await active.Wait.WaitAsync(ct);
            else RecoverJobs(db);
            status = OwnedShellJob(key, caller);
            if (status.GetString("status") == "running") throw new IOException("The Shell job has no saved result.");
        }
        return ReadShellResult(status, input.Id);
    }

    private Task<CancelReceipt> CancelShell(ShellJobRequest input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = JobPrefix + WorkspaceIds.Require(input.Id);
        var status = OwnedShellJob(key, HarnessExecution.Current);
        return Task.FromResult(new CancelReceipt(status.GetString("status") == "running" &&
            Jobs.TryGetValue((JobDatabase(db), key), out var active) && active.Cancel()));
    }

    private JsonObject OwnedShellJob(string key, HarnessExecution? caller) => ReadOwnedShellJob(db, key, caller) ??
        throw new UnauthorizedAccessException("This Shell job is unavailable in the current session.");

    private async Task<ShellJob> StartShell(ShellInput input, CancellationToken ct)
    {
        var caller = HarnessExecution.Current ?? throw new UnauthorizedAccessException("A current execution is required to start a Shell job.");
        var output = await assets.Output.Store("", "shell-output.txt", "text/plain", null, ct);
        var url = output.GetString("asset_url");
        var id = WorkspaceIds.New();
        var key = JobPrefix + id;
        var connection = MemoryDb.OpenScratch(db.Path);
        var owner = caller.Subject;
        var identity = (JobDatabase(db), key);
        var active = new ActiveShellJob(rooms.Lifetime);
        if (!Jobs.TryAdd(identity, active))
        {
            active.Dispose();
            connection.Dispose();
            throw new InvalidOperationException("The Shell job ID is already active.");
        }
        var status = new JsonObject { ["asset_url"] = AssetUrlValue.Write(url), ["status"] = "running", ["owner"] = owner };
        try
        {
            ct.ThrowIfCancellationRequested();
            db.Write(key, JsonValues.Serialize(status), internalWrite: true);
        }
        catch
        {
            Jobs.TryRemove(identity, out _);
            active.Dispose();
            connection.Dispose();
            throw;
        }
        using (ExecutionContext.SuppressFlow())
            _ = Task.Run(() => CompleteShell(input, connection, key, url, owner, active));
        return new(id, new AssetURL(url));
    }

    private async Task CompleteShell(ShellInput input, MemoryDb connection, string key, string url, string owner, ActiveShellJob active)
    {
        var identity = (JobDatabase(connection), key);
        try
        {
            using var ownedDatabase = connection;
            var status = new JsonObject { ["asset_url"] = AssetUrlValue.Write(url), ["status"] = "failed", ["owner"] = owner };
            try
            {
                using var assetConnection = assets.DatabasePath == connection.Path ? null : MemoryDb.OpenScratch(assets.DatabasePath);
                var result = await Run(input.Command, input.Seconds ?? 0, MemoryLimit(input.MemoryMiB),
                    assets.Output.WithDatabase(assetConnection ?? connection), url, active.Token);
                if (result["exit_code"] is { } code) status["exit_code"] = code.DeepClone();
                if (result["timed_out"] is { } timedOut) status["timed_out"] = timedOut.DeepClone();
                if (result["instruction"] is { } instruction) status["instruction"] = instruction.DeepClone();
                if (result["error"] is { } error) status["error"] = error.DeepClone();
                else if (result.GetInt32("exit_code", -1) == 0) status["status"] = "success";
            }
            catch (OperationCanceledException) when (active.Token.IsCancellationRequested)
            {
                status["status"] = "interrupted";
                status["error"] = "The Shell job was interrupted before it finished.";
            }
            catch (Exception error) { status["error"] = error.Message; }
            status["status"] = active.Finish(status.GetString("status"));
            if (status.GetString("status") == "cancelled") status["error"] = "The Shell job was cancelled.";
            ToolDiagnostics.AnnotateResult("shell", "container", status, SkillResult.Shell);
            try
            {
                var (saved, notify) = SaveShellResult(connection, key, status);
                if (saved) rooms.ShellJobs.PublishJob(connection, status, key);
                if (notify) notificationQueued?.Invoke();
            }
            catch (Exception error) when (error is InvalidOperationException or IOException)
            {
                System.Diagnostics.Trace.TraceError("Could not update shell job {0}: {1}", key, error.Message);
            }
        }
        finally
        {
            Jobs.TryRemove(identity, out _);
            await active.Close();
        }
    }


    internal static void RecoverJobs(MemoryDb db)
    {
        var database = JobDatabase(db);
        foreach (var row in db.Query("""
            SELECT key,content,CASE WHEN json_valid(content) THEN json_type(content, '$.asset_url') END AS asset_type
              FROM entries WHERE key GLOB '_context/shell-job/*'
                AND CASE WHEN json_valid(content) THEN
                    json_extract(content, '$.status') = 'running' OR json_type(content, '$.asset_url') = 'text' END
            """))
        {
            var key = row["key"];
            var content = row["content"];
            var status = ReadShellRecord(content);
            if (status is null) continue;
            if (row["asset_type"] == "text") MigrateShellAddress(db, key, content, status);
            if (status.GetString("status") == "running" && !Jobs.ContainsKey((database, key)))
                MarkInterrupted(db, key, status);
        }
    }

    private static void MigrateShellAddress(MemoryDb db, string key, string original, JsonObject status)
    {
        db.Atomic(() =>
        {
            if (db.Get(key) != original) return;
            var date = DateTimeOffset.UtcNow.ToString("O");
            db.Execute("INSERT OR IGNORE INTO entries(key, content, revision, updated_at) VALUES(?,?,1,?)",
                JobRollbackPrefix + key[JobPrefix.Length..], original, date);
            db.Execute("UPDATE entries SET content=?, revision=revision+1, updated_at=? WHERE key=?",
                JsonValues.Serialize(status), date, key);
        });
    }

    private static void MarkInterrupted(MemoryDb db, string key, JsonObject status)
    {
        status["status"] = "interrupted";
        status["error"] = "The shell job was interrupted before it finished.";
        ToolDiagnostics.AnnotateResult("shell", "container", status, SkillResult.Shell);
        SaveShellResult(db, key, status);
    }

    private static (bool Saved, bool Notify) SaveShellResult(MemoryDb db, string key, JsonObject result)
    {
        var saved = false;
        var notify = false;
        db.Atomic(() =>
        {
            var old = db.Get(key);
            if (old is null || JsonValues.ParseObject(old).GetString("status") != "running") return;
            db.Execute("UPDATE entries SET content=?, revision=revision+1, updated_at=? WHERE key=?",
                JsonValues.Serialize(result), DateTimeOffset.UtcNow.ToString("O"), key);
            saved = true;
            notify = AgentHookJournal.QueueShellFlows(db, key, result);
        });
        return (saved, notify);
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
            if (vm.NativeDependencyNotice is { } notice)
                response["instruction"] = notice;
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

    internal static JsonArray QemuArguments(bool scanLegacy)
    {
        string Block(string drive) => $"virtio-blk-device,drive=minirp-{drive},serial=minirp-{drive}";
        var boot = "console=ttyAMA0 rdinit=/init quiet panic=-1";
        if (scanLegacy) boot += " minirp.scan_legacy=1";

        return new(
            "-machine", "virt,gic-version=3", "-cpu", "cortex-a72",
            "-m", "2048", "-object", "memory-backend-ram,id=room-ram,size=2G,prealloc=off",
            "-machine", "memory-backend=room-ram",
            "-smp", "2", "-nodefaults", "-no-user-config", "-display", "none", "-monitor", "none", "-no-reboot",
            "-serial", "file:console.log", "-kernel", "{kernel}", "-initrd", "{initrd}",
            "-append", boot,
            "-drive", "file={rootfs},if=none,id=minirp-root,format=raw,readonly=on",
            "-device", Block("root"),
            "-fsdev", "local,id=minirp-workspace,path={workspace},security_model=mapped-xattr",
            "-device", "virtio-9p-device,fsdev=minirp-workspace,mount_tag=minirp-workspace",
            "-drive", "file=mailbox.raw,if=none,id=minirp-mailbox,format=raw",
            "-device", Block("mailbox"),
            "-netdev", "user,id=outbound", "-device",
            "virtio-net-device,netdev=outbound");
    }

    internal static async Task Restore(string root, string preset, string path, JsonObject? previous, CancellationToken ct)
    {
        var (size, block, chunks) = previous is null ? (LegacyCapacity, Chunk, new Dictionary<long, string>()) : Layout(previous);
        await using var disk = File.Create(path);
        // The old volume is a read-only migration source or an offline
        // recovery artifact. Reproduce its declared byte length exactly.
        SparseDisk.EnableHoles(disk);
        disk.SetLength(size);
        var bytes = new byte[block];
        foreach (var (index, hash) in chunks)
        {
            await ReadChunk(Blob(root, preset, hash), hash, bytes, ct);
            await SparseDisk.RestorePages(disk, index * block, bytes, ct);
        }
    }

    internal static async Task VerifyRestoredDisk(string path, JsonObject state, CancellationToken ct)
    {
        var (size, block, chunks) = Layout(state);
        await using var disk = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (disk.Length != size) throw new IOException("The legacy source length changed during migration.");
        var bytes = new byte[block];
        var zero = Hash(bytes);
        var remaining = new Dictionary<long, string>(chunks);
        foreach (var index in SparseDisk.Blocks(disk, block, ct))
        {
            var read = 0;
            while (read < bytes.Length)
            {
                var count = await RandomAccess.ReadAsync(disk.SafeFileHandle, bytes.AsMemory(read), index * block + read, ct);
                if (count == 0) throw new EndOfStreamException();
                read += count;
            }
            var actual = Hash(bytes);
            if (actual != (remaining.Remove(index, out var expected) ? expected : zero))
                throw new IOException("The legacy source blocks changed during migration.");
        }
        if (remaining.Values.Any(hash => hash != zero))
            throw new IOException("The legacy source lost allocated data during migration.");
    }

    internal static async Task<JsonObject> Checkpoint(string root, string preset, string path, string image, CancellationToken ct,
        JsonObject? previous = null)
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
        var snapshot = new JsonObject { ["version"] = 4, ["guest_arch"] = GuestArchitecture,
            ["image"] = image, ["bytes"] = disk.Length, ["chunks"] = chunks };
        if (previous is not null)
        {
            // The first ARM64 checkpoint retains the exact pre-migration disk.
            // Later checkpoints retain that single rollback point.
            var rollback = IsLegacyCheckpoint(previous) ? previous : LegacyRollback(previous);
            if (rollback is not null) snapshot["rollback"] = rollback.DeepClone();
        }
        return snapshot;
    }

    internal static bool IsLegacyCheckpoint(JsonObject state) => state.GetInt32("version", 1) is >= 1 and <= 3;

    internal static JsonObject? LegacyRollback(JsonObject state)
    {
        if (!state.ContainsKey("rollback")) return null;
        if (state.GetInt32("version") != 4 || state["rollback"] is not JsonObject rollback ||
            !IsLegacyCheckpoint(rollback) || rollback.ContainsKey("rollback"))
            throw new InvalidDataException("Invalid workspace rollback checkpoint.");
        _ = Layout(rollback);
        return rollback;
    }

    internal static IEnumerable<(string Hash, int BlockSize)> ChunkReferences(JsonObject state)
    {
        if (IsLayerCheckpoint(state))
        {
            if (OriginalLayerDisk(state) is { } original)
                foreach (var chunk in ChunkReferences(original)) yield return chunk;
            yield break;
        }
        var (_, block, chunks) = Layout(state);
        foreach (var hash in chunks.Values) yield return (hash, block);
        if (LegacyRollback(state) is { } rollback)
        {
            var (_, rollbackBlock, rollbackChunks) = Layout(rollback);
            foreach (var hash in rollbackChunks.Values) yield return (hash, rollbackBlock);
        }
    }

    internal static IEnumerable<string> References(JsonObject state)
    {
        if (IsLayerCheckpoint(state))
            return OriginalLayerDisk(state) is { } original ? References(original) : Array.Empty<string>();
        var hashes = Layout(state).Chunks.Values;
        return LegacyRollback(state) is { } rollback
            ? hashes.Concat(Layout(rollback).Chunks.Values) : hashes;
    }

    internal static int BlockSize(JsonObject state) => state.GetInt32("version", 1) is 3 or 4 ? Chunk : LegacyChunk;

    private static (long Size, int Block, Dictionary<long, string> Chunks) Layout(JsonObject state)
    {
        if (!IsHash(state.GetString("image"))) throw new InvalidDataException("Invalid container image.");
        if (state.GetInt32("version") == 4 && state.GetString("guest_arch") != GuestArchitecture)
            throw new InvalidDataException("Invalid workspace architecture.");
        _ = LegacyRollback(state);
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
        if (state.GetInt32("version") is not (2 or 3 or 4) || state["chunks"] is not JsonObject extents ||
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
