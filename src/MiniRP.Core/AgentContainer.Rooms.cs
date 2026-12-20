using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class AgentContainer
{
    internal sealed class Rooms(HostPort port, string root)
    {
        private readonly SemaphoreSlim gate = new(1);
        private Selection? selected;
        private RoomVm? current;
        private int closing;
        internal CancellationToken Lifetime => port.Lifetime;
        internal ShellJobFlows ShellJobs { get; } = new();

        internal sealed record Selection(string Preset, string Room, string Database);

        internal void Select(Selection? selection)
        {
            if (selection == Volatile.Read(ref selected)) return;
            Volatile.Write(ref selected, selection);
            if (Volatile.Read(ref current) is { } vm && vm.Target != selection) vm.Interrupt();
            QueueSelection(selection);
        }

        private void QueueSelection(Selection? selection) => _ = Task.Run(async () =>
        {
            try
            {
                await gate.WaitAsync(Lifetime);
                try
                {
                    if (selection != Volatile.Read(ref selected)) return;
                    if (current?.Target != selection) await StopCurrent();
                }
                finally { gate.Release(); }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
            {
                // Tool calls retry and report startup failures when the runtime is needed.
                System.Diagnostics.Trace.WriteLine(error.Message);
            }
        });

        internal async Task<JsonObject> Use(string preset, string room, string? presetDatabase, Func<RoomVm, Task<JsonObject>> action,
            CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                if (Volatile.Read(ref closing) != 0) throw new InvalidOperationException("The workspace is closing.");
                var selection = presetDatabase is null ? Volatile.Read(ref selected) :
                    File.Exists(presetDatabase) ? new Selection(preset, room, presetDatabase) : null;
                if (selection is null || selection.Preset != preset || selection.Room != room)
                    throw new InvalidOperationException("The container's room is closed.");
                var vm = await Open(selection, ct);
                ct.ThrowIfCancellationRequested();
                // Boot may finish after the user selects another room.
                if (presetDatabase is null && selection != Volatile.Read(ref selected))
                    throw new InvalidOperationException("The container's room is closed.");
                return await action(vm);
            }
            finally { gate.Release(); }
        }

        internal async Task ClosePreset(string preset, CancellationToken ct)
        {
            if (Volatile.Read(ref current) is not { } vm || vm.Target.Preset != preset) return;
            vm.Interrupt();
            await gate.WaitAsync(ct);
            try
            {
                if (current?.Target.Preset == preset) await StopCurrent();
            }
            finally { gate.Release(); }
        }

        internal async Task Flush(string preset, string room, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                if (current is { Alive: true } vm && (preset.Length == 0 || vm.Target.Preset == preset) &&
                    (room.Length == 0 || vm.Target.Room == room)) await vm.Save(ct);
            }
            finally { gate.Release(); }
        }

        internal async Task PrepareShutdown(CancellationToken ct)
        {
            Interlocked.Exchange(ref closing, 1);
            Volatile.Read(ref current)?.Interrupt();
            await gate.WaitAsync(ct);
            try { await StopCurrent(); }
            finally { gate.Release(); }
        }

        internal async Task Shutdown()
        {
            await gate.WaitAsync();
            try { await StopCurrent(save: false); }
            finally { gate.Release(); }
        }

        private async Task<RoomVm> Open(Selection selection, CancellationToken ct)
        {
            if (current is { Alive: true, Retiring: false } vm && vm.Target == selection) return vm;
            await StopCurrent();
            var opened = new RoomVm(port, root, selection);
            try { await opened.Start(ct); }
            catch { await opened.Stop(save: false); throw; }
            return current = opened;
        }

        private async Task StopCurrent(bool save = true)
        {
            if (current is not { } vm) return;
            current = null;
            await vm.Stop(save);
        }
    }

    internal sealed class RoomVm(HostPort port, string root, Rooms.Selection selection)
    {
        private readonly string id = JsonValues.NewId();
        private readonly CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(port.Lifetime);
        private int retiring;
        private Task<JsonObject>? runner;
        private JsonObject? checkpoint;
        private string image = "";
        private string Mailbox => Path.Combine(DirectoryPath, "mailbox.raw");
        private LayerReference? reference;
        internal string DirectoryPath => Path.Combine(root, "container-runs", id);
        internal Rooms.Selection Target => selection;
        internal bool Alive => !lifetime.IsCancellationRequested && runner is { IsCompleted: false };
        internal bool Retiring => Volatile.Read(ref retiring) != 0;
        internal void Interrupt() => Interlocked.Exchange(ref retiring, 1);
        private bool supportsUnlimitedShell;
        internal bool SupportsFileSystem { get; private set; }
        internal string? NativeDependencyNotice { get; private set; }
        internal int Materializations { get; private set; }
        internal long BytesMaterialized { get; private set; }

        internal async Task Start(CancellationToken ct)
        {
            var runtime = await port.CallHost("container_runtime", new(), ct, TimeSpan.FromSeconds(15));
            image = runtime.GetString("image");
            if (!IsHash(image) || !runtime.GetBoolean("room_vm") || runtime.GetString("workspace_storage") != LayerStorage ||
                runtime.GetString("guest_arch") != GuestArchitecture)
                throw new IOException("Install the MiniRP ARM64 container image.");
            var backend = runtime.GetString("backend", "qemu");
            if (backend is not ("qemu" or "proot")) throw new IOException("Unknown workspace backend.");
            using (var db = MemoryDb.OpenScratch(selection.Database))
                checkpoint = db.Get(StateKey) is { } saved ? JsonValues.ParseObject(saved) : null;
            Directory.CreateDirectory(DirectoryPath);
            ActiveRuns.TryAdd(DirectoryPath, 0);
            var pendingPath = Path.Combine(root, LayerMigrationArea, selection.Preset, selection.Room + ".pending.json");
            WorkspaceTransfer.EnsureUnlinked(pendingPath, root);
            var identity = checkpoint is null ? "empty" : Hash(Encoding.UTF8.GetBytes(JsonValues.Serialize(checkpoint)));
            var existing = File.Exists(pendingPath) ? JsonValues.ParseObject(await File.ReadAllTextAsync(pendingPath, ct)) : null;
            if (existing is not null && existing.GetString("source") != identity)
            {
                // A crash just after publishing the initial reference can
                // leave the pending marker behind, but only its own branch
                // can supersede it.
                if (checkpoint is null || !IsLayerCheckpoint(checkpoint) ||
                    LayerState(checkpoint).Project != LayerReference.Read(existing.GetObject("reference")).Project ||
                    LayerState(checkpoint).Branch != LayerReference.Read(existing.GetObject("reference")).Branch)
                    throw new IOException("An earlier workspace open was interrupted. Its original checkpoint and working directory were retained.");
                File.Delete(pendingPath);
                existing = null;
            }
            reference = existing is null
                ? await OpenLayerWorkspace(port, root, selection, checkpoint, ct)
                : LayerReference.Read(existing.GetObject("reference"));
            await new LayerStore(port, selection.Preset).Verify(reference, ct);
            AtomicFile.Write(pendingPath, JsonValues.Serialize(new JsonObject
            { ["source"] = identity, ["reference"] = reference.Write() }));
            using (var mailbox = File.Create(Mailbox))
            {
                SparseDisk.EnableHoles(mailbox);
                mailbox.SetLength(HeaderSize + MessageAttachments.MaxAssetBytes + 4096);
            }
            var launch = reference.Write();
            launch["run"] = id;
            launch["image"] = image;
            launch["backend"] = backend;
            launch["preset"] = selection.Preset;
            launch["workspace"] = selection.Room;
            launch["scan_legacy"] = checkpoint is not null && !IsLayerCheckpoint(checkpoint);
            if (backend == "qemu") launch["arguments"] = QemuArguments(launch.GetBoolean("scan_legacy"));
            runner = port.CallHost("container_run", launch, lifetime.Token);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.Token);
            limit.CancelAfter(TimeSpan.FromMinutes(10));
            var ready = await WaitFor(reply => reply.ContainsKey("ready"), limit.Token);
            if (!ready.GetBoolean("ready")) throw new IOException(ready.GetString("error", "The container did not boot."));
            if (ready.GetString("guest_arch") != GuestArchitecture ||
                ready.GetString("backend", "qemu") != backend ||
                !ready.GetBoolean("workspace_verified") || ready.GetString("workspace_storage") != LayerStorage)
                throw new IOException("The ARM64 workspace could not be verified.");
            var prepared = await port.CallHost("container_opened", new() { ["run"] = id }, ct, TimeSpan.FromSeconds(30));
            Materializations = prepared.GetInt32("materializations");
            BytesMaterialized = prepared["bytes_materialized"]?.GetValue<long>() ?? 0;
            var opened = LayerReference.Read(prepared.GetObject("reference"));
            if (opened.Project != reference.Project || LayerReference.Read(prepared.GetObject("requested")) != reference)
                throw new IOException("The workspace was opened at a different LayerFS branch.");
            await new LayerStore(port, selection.Preset).Verify(opened, ct);
            reference = opened;
            AtomicFile.Write(pendingPath, JsonValues.Serialize(new JsonObject
            { ["source"] = identity, ["reference"] = opened.Write() }));
            await PublishLayerCheckpoint(opened, ct);
            File.Delete(pendingPath);
            supportsUnlimitedShell = ready.GetBoolean("unlimited_shell");
            SupportsFileSystem = ready.GetBoolean("workspace_fs");
            var legacyFiles = ready.GetInt32("legacy_native_files");
            var incomplete = ready.GetBoolean("legacy_scan_incomplete");
            if (legacyFiles > 0 || incomplete)
            {
                var notice = legacyFiles > 0 ? $"Detected {legacyFiles} legacy x86/x86-64 ELF files in the ARM64 workspace. " : "";
                if (incomplete) notice += "The native-file scan reached its limit. ";
                NativeDependencyNotice = notice + "Rebuild incompatible executables, Python native extensions and npm native dependencies for Linux ARM64 when needed.";
            }
        }

        internal FileStream ReadOutput()
        {
            var stream = OpenMailbox(FileAccess.Read);
            stream.Position = HeaderSize;
            return stream;
        }

        internal async Task<JsonObject> Command(JsonObject request, PluginRuntime.AssetContent? source, CancellationToken ct)
        {
            if (source is not null)
            {
                await using var stream = OpenMailbox(FileAccess.Write);
                stream.Position = HeaderSize;
                await using var input = new AssetStream(source, ct);
                await input.CopyToAsync(stream, ct);
                request["size"] = stream.Position - HeaderSize;
            }
            ct.ThrowIfCancellationRequested();
            var shell = request.GetString("op") == "shell";
            // Older guests require a positive timeout even for commands without a requested deadline.
            if (shell && !supportsUnlimitedShell && request.GetInt32("seconds") <= 0)
                request["seconds"] = int.MaxValue;
            var reply = await Exchange(request, shell ? null : 105,
                shell ? () => Retiring || ct.IsCancellationRequested : null);
            if (reply.GetBoolean("frozen"))
            {
                try
                {
                    await Capture(lifetime.Token);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    var details = reply.GetString("error");
                    reply["error"] = (details.Length > 0 ? details + " " : "") + "The workspace checkpoint failed: " + error.Message;
                }
                try { await Resume(); }
                catch (IOException error)
                {
                    var details = reply.GetString("error");
                    reply["error"] = (details.Length > 0 ? details + " " : "") + error.Message;
                }
            }
            return reply;
        }

        internal async Task Save(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var reply = await Exchange(new() { ["op"] = "checkpoint" }, 30);
            if (!reply.GetBoolean("frozen")) throw new IOException(reply.GetString("error", "Could not freeze the workspace."));
            try { await Capture(lifetime.Token); }
            finally { await Resume(); }
        }

        private async Task Capture(CancellationToken ct)
        {
            var previous = reference ?? throw new IOException("The workspace has not started.");
            var next = await new LayerStore(port, selection.Preset).Capture(id, previous, ct);
            reference = next;
            await PublishLayerCheckpoint(next, ct);
        }

        private async Task PublishLayerCheckpoint(LayerReference next, CancellationToken ct)
        {
            var state = LayerCheckpoint(next, image, checkpoint);
            state["workspace"] = selection.Room;
            if (!JsonNode.DeepEquals(checkpoint, state)) PublishCheckpoint(state, required: true, ct);
            var acknowledgement = next.Write();
            acknowledgement["run"] = id;
            acknowledgement["preset"] = selection.Preset;
            acknowledgement["workspace"] = selection.Room;
            await port.CallHost("container_published", acknowledgement, ct, TimeSpan.FromSeconds(30));
        }
        private void PublishCheckpoint(JsonObject next, bool required, CancellationToken ct)
        {
            if (!File.Exists(selection.Database))
            {
                if (required) throw new IOException("The workspace session is closed.");
                return;
            }
            using var db = MemoryDb.OpenScratch(selection.Database);
            db.UpdateInternal(StateKey, stored =>
            {
                ct.ThrowIfCancellationRequested();
                var current = stored is null ? null : JsonValues.ParseObject(stored);
                if (!JsonNode.DeepEquals(current, checkpoint))
                    throw new IOException("The workspace checkpoint changed during this operation.");
                return JsonValues.Serialize(next);
            });
            checkpoint = next;
        }

        private async Task Resume()
        {
            var reply = await Exchange(new() { ["op"] = "resume" }, 10);
            if (reply.GetBoolean("frozen") || reply.GetString("error").Length > 0)
            {
                lifetime.Cancel();
                throw new IOException("Could not resume the workspace after its checkpoint.");
            }
        }

        internal async Task Stop(bool save)
        {
            try
            {
                if (save && Alive)
                {
                    if (!File.Exists(selection.Database)) throw new IOException("The workspace session is closed.");
                    var frozen = await Exchange(new() { ["op"] = "checkpoint" }, 30);
                    if (!frozen.GetBoolean("frozen")) throw new IOException("Could not freeze the closing workspace.");
                    await Capture(lifetime.Token);
                    var stop = reference!.Write();
                    stop["run"] = id;
                    stop["preset"] = selection.Preset;
                    stop["workspace"] = selection.Room;
                    await port.CallHost("container_stop", stop, lifetime.Token, TimeSpan.FromSeconds(30));
                    if (runner is not null) await runner.WaitAsync(TimeSpan.FromSeconds(30), lifetime.Token);
                }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or TimeoutException or OperationCanceledException)
            { System.Diagnostics.Trace.WriteLine(error.Message); if (save) throw; }
            finally
            {
                lifetime.Cancel();
                if (runner is not null)
                {
                    try { await runner; }
                    catch (Exception error) when (error is IOException or OperationCanceledException) { System.Diagnostics.Trace.WriteLine(error.Message); }
                }
                lifetime.Dispose();
                ActiveRuns.TryRemove(DirectoryPath, out _);
                try { if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private async Task<JsonObject> Exchange(JsonObject request, int? seconds, Func<bool>? interrupted = null)
        {
            using var timeout = seconds is null ? null : CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            if (seconds is int limit) timeout!.CancelAfter(TimeSpan.FromSeconds(limit));
            var token = timeout?.Token ?? lifetime.Token;
            var requestId = JsonValues.NewId();
            request["id"] = requestId;
            try
            {
                await Send(request, token);
                return await WaitFor(reply => reply.GetString("id") == requestId && !reply.ContainsKey("op"), token,
                    interrupted, requestId);
            }
            catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
            {
                lifetime.Cancel();
                throw new IOException("The container did not respond in time.");
            }
            catch (IOException) { lifetime.Cancel(); throw; }
        }

        private async Task Send(JsonObject request, CancellationToken ct)
        {
            var bytes = Encoding.UTF8.GetBytes(JsonValues.Serialize(request));
            if (bytes.Length >= HeaderSize) throw new ArgumentException("The guest request is too large.");
            await using var stream = OpenMailbox(FileAccess.Write);
            // Put op first, then publish the full header in one write after the payload.
            Array.Resize(ref bytes, HeaderSize);
            await stream.WriteAsync(bytes, ct);
        }

        private async Task<JsonObject> WaitFor(Func<JsonObject, bool> match, CancellationToken ct,
            Func<bool>? interrupted = null, string requestId = "")
        {
            await using var stream = OpenMailbox(FileAccess.Read);
            var bytes = new byte[HeaderSize];
            long? interruptedAt = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (interrupted?.Invoke() == true)
                {
                    await using var control = OpenMailbox(FileAccess.Write);
                    control.Position = HeaderSize + MessageAttachments.MaxAssetBytes;
                    await control.WriteAsync(Encoding.ASCII.GetBytes(requestId), ct);
                    interrupted = null;
                    interruptedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                }
                if (interruptedAt is long at && System.Diagnostics.Stopwatch.GetElapsedTime(at) > TimeSpan.FromSeconds(45))
                    throw new IOException("The container did not acknowledge cancellation.");
                stream.Position = 0;
                await stream.ReadExactlyAsync(bytes, ct);
                var length = Array.IndexOf(bytes, (byte)0);
                if (length != 0)
                {
                    try
                    {
                        if (JsonNode.Parse(bytes.AsSpan(0, length < 0 ? HeaderSize : length)) is JsonObject reply && match(reply)) return reply;
                    }
                    catch (JsonException) { }
                }
                if (runner is { IsCompleted: true })
                {
                    await runner;
                    throw new IOException("The container stopped before acknowledging the request.");
                }
                await Task.Delay(20, ct);
            }
        }

        private FileStream OpenMailbox(FileAccess access) => new(Mailbox, FileMode.Open, access, FileShare.ReadWrite, 1, useAsync: true);
    }
}
