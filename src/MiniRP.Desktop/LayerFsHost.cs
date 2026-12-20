using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

// Host-owned adapter to the bundled, pinned LayerFS bridge. A workspace
// command never chooses the Store, executable, tree directory or conversion input.
internal sealed partial class LayerFsHost(string workspace)
{
    internal static string Uuid(string value) =>
        Guid.TryParseExact(value, "D", out var guid) && guid != Guid.Empty && guid.ToString("D") == value
            ? value : throw new IOException("Invalid workspace identifier.");

    internal static string RunId(string value) =>
        value.Length == 12 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') ?
            value : throw new IOException("Invalid workspace run.");

    internal static void Unlinked(string path)
    {
        for (string? entry = Path.GetFullPath(path); entry is not null; entry = Path.GetDirectoryName(entry))
        {
            try
            {
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked workspace path.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static void PrivateDirectory(string path)
    {
        Unlinked(path);
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            if (File.GetUnixFileMode(path) != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute))
                throw new IOException("The workspace directory must be private.");
        }
    }

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int OpenDirectory(string path, int flags);
    [LibraryImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static partial int SyncDirectory(int fd);
    [LibraryImport("libc", EntryPoint = "close")]
    private static partial int CloseDirectory(int fd);
    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DurableMove(string source, string target, uint flags);

    private static string WindowsNativePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    internal static void PublishState(string temporary, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!DurableMove(WindowsNativePath(temporary), WindowsNativePath(target), 1 | 8))
                throw new IOException("Could not publish the workspace revision marker.", new Win32Exception(Marshal.GetLastPInvokeError()));
            return;
        }
        File.Move(temporary, target, overwrite: true);
        var fd = OpenDirectory(Path.GetDirectoryName(target)!, 0);
        if (fd < 0) throw new IOException("Could not open the workspace directory for synchronization.");
        try
        {
            if (SyncDirectory(fd) != 0)
                throw new IOException("Could not synchronize the workspace revision marker.", new Win32Exception(Marshal.GetLastPInvokeError()));
        }
        finally { _ = CloseDirectory(fd); }
    }

    internal static JsonObject Reference(JsonObject value)
    {
        var revision = value.GetString("revision");
        var tree = value.GetString("tree");
        static bool Hex(string text) => text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
        if (tree.Length != 64 || !Hex(tree) || revision.Length != 66 || !Hex(revision) ||
            revision[..2] is not ("12" or "32"))
            throw new IOException("Invalid LayerFS revision.");
        return new() { ["project"] = Uuid(value.GetString("project")), ["branch"] = Uuid(value.GetString("branch")),
            ["revision"] = revision, ["tree"] = tree };
    }

    internal async Task<JsonObject> Handle(JsonObject request, CancellationToken ct)
    {
        var preset = Uuid(request.GetString("preset"));
        var op = request.GetString("operation");
        if (op is not ("ensure" or "project-init" or "branch-fork" or "inspect" or "snapshot-commit" or "backup" or "verify-backup" or "restore"))
            throw new IOException("Unknown LayerFS host operation.");
        var payload = new JsonObject { ["op"] = op };
        foreach (var field in new[] { "project", "branch", "revision", "expected", "tree" })
            if (request[field] is { } value) payload[field] = value.DeepClone();
        if (op is "backup" or "verify-backup" or "restore")
        {
            var owner = Uuid(request.GetString("source_preset"));
            if (op != "restore" && owner != preset) throw new IOException("Unexpected workspace archive scope.");
            var parent = Path.Combine(workspace, "trash", "archive-" + RunId(request.GetString("archive")), "layerfs", owner);
            Unlinked(parent);
            // The Core stages imported ZIP entries in its own new archive directory.
            // Restrict that scoped directory before handing its file to LayerFS.
            if (!OperatingSystem.IsWindows() && Directory.Exists(parent))
                File.SetUnixFileMode(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            PrivateDirectory(parent);
            var archive = Path.Combine(parent, "store.tar");
            Unlinked(archive);
            if (op == "backup" ? File.Exists(archive) : !File.Exists(archive)) throw new IOException("Invalid LayerFS archive.");
            payload[op == "backup" ? "output" : "input"] = archive;
            var roots = request.GetArray("roots").OfType<JsonObject>().Select(Reference).ToArray();
            if (roots.Length == 0 || roots.Length != request.GetArray("roots").Count) throw new IOException("Invalid LayerFS archive scope.");
            payload["roots"] = new JsonArray(roots);
        }
        if (request.GetString("legacy_run") is { Length: > 0 } migration)
        {
            if (op != "snapshot-commit") throw new IOException("Invalid legacy workspace operation.");
            var dir = Path.Combine(workspace, "container-runs", RunId(migration));
            Unlinked(dir);
            var source = Path.Combine(dir, "legacy.raw");
            var archive = Path.Combine(dir, "legacy.tar");
            Unlinked(source);
            await ConvertLegacy(source, archive, ct);
            payload["input"] = archive;
        }
        return await Invoke(preset, payload, ct);
    }

    private static string Bridge(string name) => Path.Combine(AppContext.BaseDirectory, "layerfs",
        name + (OperatingSystem.IsWindows() ? ".exe" : ""));

    private static async Task ConvertLegacy(string source, string archive, CancellationToken ct)
    {
        if (!File.Exists(source) || File.Exists(archive)) throw new IOException("Invalid legacy workspace source.");
        var info = new ProcessStartInfo(Bridge("minirp-layerfs-legacy"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(source)! };
        info.ArgumentList.Add(Path.GetFileName(source));
        info.ArgumentList.Add(Path.GetFileName(archive));
        using var child = DesktopProcess.Start(info) ?? throw new IOException("The legacy workspace importer is unavailable.");
        try
        {
            var stdout = child.StandardOutput.ReadToEndAsync(ct);
            var stderr = child.StandardError.ReadToEndAsync(ct);
            await child.WaitForExitAsync(ct);
            await stdout;
            await stderr;
            if (child.ExitCode != 0 || !File.Exists(archive))
                throw new IOException("The legacy disk could not be safely migrated. The original checkpoint was retained.");

        }
        finally { await Stop(child); }
    }

    internal static async Task Stop(Process process)
    {
        if (process.HasExited) return;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        await process.WaitForExitAsync();
    }

    internal async Task<JsonObject> Invoke(string preset, JsonObject payload, CancellationToken ct)
    {
        var directory = Path.Combine(workspace, "layerfs", Uuid(preset));
        Unlinked(directory);
        PrivateDirectory(directory);
        payload.Remove("tree"); // The immutable tree is checked on the response, not supplied to Store operations.
        payload["store"] = directory;
        var info = new ProcessStartInfo(Bridge("minirp-layerfs"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory };
        using var child = DesktopProcess.Start(info) ?? throw new IOException("The LayerFS runtime is unavailable.");
        try
        {
            var stdout = child.StandardOutput.ReadToEndAsync(ct);
            var stderr = child.StandardError.ReadToEndAsync(ct);
            await child.StandardInput.WriteLineAsync(JsonValues.Serialize(payload).AsMemory(), ct);
            child.StandardInput.Close();
            await child.WaitForExitAsync(ct);
            var reply = JsonNode.Parse(await stdout) as JsonObject ?? throw new IOException("Invalid LayerFS response.");
            await stderr;
            if (child.ExitCode != 0 || !reply.GetBoolean("ok"))
                throw new IOException("LayerFS operation failed (" + reply.GetObject("error").GetString("code", "Unknown") + ").");
            foreach (var field in new[] { "project", "branch" })
                if (payload[field] is { } scope)
                {
                    if (reply[field] is { } returned && !JsonNode.DeepEquals(scope, returned))
                        throw new IOException("LayerFS returned a different workspace scope.");
                    reply[field] = scope.DeepClone();
                }
            return reply;
        }
        finally { await Stop(child); }
    }
}

internal sealed class PersistentWorkspace : IDisposable
{
    private readonly LayerFsHost store;
    private readonly string preset;
    private readonly string room;
    private readonly FileStream lease;
    private readonly string statePath;
    private JsonObject state;
    internal string Tree { get; }
    internal JsonObject Reference => LayerFsHost.Reference(state.GetObject("reference"));
    private int materializations;
    private long bytesMaterialized;
    internal JsonObject Opened => new() { ["reference"] = Reference, ["requested"] = state["requested"]?.DeepClone(),
        ["materializations"] = materializations, ["bytes_materialized"] = bytesMaterialized };

    internal PersistentWorkspace(string workspace, LayerFsHost store, JsonObject request)
    {
        this.store = store;
        preset = LayerFsHost.Uuid(request.GetString("preset"));
        room = LayerFsHost.Uuid(request.GetString("workspace"));
        var directory = Path.Combine(workspace, "workspace-layerfs", "working", preset, room);
        LayerFsHost.Unlinked(directory);
        LayerFsHost.PrivateDirectory(directory);
        statePath = Path.Combine(directory, "state.json");
        Tree = Path.Combine(directory, "guest-workspace");
        var lockPath = Path.Combine(directory, "lease");
        foreach (var path in new[] { statePath, Tree, lockPath }) LayerFsHost.Unlinked(path);
        lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try { state = File.Exists(statePath) ? JsonNode.Parse(File.ReadAllText(statePath))!.AsObject() : new(); }
        catch { lease.Dispose(); throw; }
    }

    private void Write(string phase, JsonObject reference, JsonObject? published, JsonObject? transition = null, JsonObject? requested = null)
    {
        var next = new JsonObject { ["version"] = 1, ["phase"] = phase,
            ["reference"] = reference.DeepClone(), ["published"] = published?.DeepClone(),
            ["transition"] = transition?.DeepClone(), ["requested"] = requested?.DeepClone() };
        var temporary = statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temporary, options))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(JsonValues.Serialize(next));
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            LayerFsHost.PublishState(temporary, statePath);
        }
        finally { File.Delete(temporary); }
        state = next;
    }

    private async Task<JsonObject> Invoke(string op, JsonObject reference, CancellationToken ct, bool tree = false)
    {
        var request = (JsonObject)reference.DeepClone();
        request["op"] = op;
        if (tree)
        {
            request["input_tree"] = Tree;
            request["index"] = room;
            request["tree_format"] = "qemu-mapped-xattr";
        }
        return await store.Invoke(preset, request, ct);
    }

    private async Task<JsonObject> Head(JsonObject reference, CancellationToken ct) =>
        LayerFsHost.Reference(await Invoke("inspect", new() { ["project"] = reference.GetString("project"),
            ["branch"] = reference.GetString("branch") }, ct));

    internal async Task Prepare(JsonObject request, CancellationToken ct)
    {
        var target = LayerFsHost.Reference(request);
        var requested = (JsonObject)target.DeepClone();
        if (state.Count == 0)
        {
            if (Directory.Exists(Tree)) throw new IOException("An unregistered workspace directory was preserved.");
            Directory.CreateDirectory(Tree);
            Write("applying", target, null);
        }
        else if (state.GetInt32("version") != 1 || !Directory.Exists(Tree))
            throw new IOException("The persisted workspace directory is missing or invalid.");

        var applied = Reference;
        var published = state["published"] as JsonObject;
        var phase = state.GetString("phase");
        if (phase == "active")
        {
            // The directory may have changes beyond the last saved reference.
            // Only its proven branch is eligible for crash recovery.
            var head = await Head(applied, ct);
            if (!JsonNode.DeepEquals(target, applied) && !JsonNode.DeepEquals(target, published) && !JsonNode.DeepEquals(target, head) && !JsonNode.DeepEquals(target, state["requested"]))
                throw new IOException("An interrupted workspace has unpublished changes. Recover its previous conversation before switching revisions.");
            target = await Commit(head, ct);
            Write("active", target, published, requested: requested);
            return;
        }
        if (phase == "applying")
        {
            if (!JsonNode.DeepEquals(target, applied))
                throw new IOException("A workspace revision change was interrupted. Reopen that revision to complete recovery.");
            await Materialize(target, state["transition"] as JsonObject, ct);
        }
        else if (phase == "clean")
        {
            if (!JsonNode.DeepEquals(target, applied))
            {
                Write("applying", target, published, applied);
                await Materialize(target, applied, ct);
            }
        }
        else throw new IOException("Invalid persisted workspace state.");

        var current = await Head(target, ct);
        if (!JsonNode.DeepEquals(current, target))
        {
            // Restoring a historical snapshot must create a new branch.
            var fork = (JsonObject)target.DeepClone();
            fork["branch"] = Guid.NewGuid().ToString("D");
            target = LayerFsHost.Reference(await Invoke("branch-fork", fork, ct));
        }
        Write("active", target, published, requested: requested);
    }

    private async Task Materialize(JsonObject target, JsonObject? from, CancellationToken ct)
    {
        if (from is not null && target.GetString("tree") == from.GetString("tree")) return;
        var arguments = (JsonObject)target.DeepClone();
        if (from is not null) arguments["from"] = from.GetString("revision");
        var result = await Invoke("materialize", arguments, ct, tree: true);
        ++materializations;
        bytesMaterialized += (result["bytes_written"]?.GetValue<long>() ?? 0);
    }

    private async Task<JsonObject> Commit(JsonObject previous, CancellationToken ct)
    {
        var arguments = (JsonObject)previous.DeepClone();
        arguments["expected"] = previous.GetString("revision");
        return LayerFsHost.Reference(await Invoke("snapshot-commit", arguments, ct, tree: true));
    }

    internal async Task<JsonObject> Capture(JsonObject request, CancellationToken ct)
    {
        var reference = Reference;
        Require(reference, request);
        var head = await Head(reference, ct);
        var next = await Commit(head, ct);
        Write("active", next, state["published"] as JsonObject);
        return next;
    }

    internal void Published(JsonObject request)
    {
        var reference = Reference;
        Require(reference, request);
        Write("active", reference, reference);
    }

    internal void Closed(JsonObject request)
    {
        var reference = Reference;
        Require(reference, request);
        if (!JsonNode.DeepEquals(reference, state["published"])) throw new IOException("The final workspace revision was not published.");
        Write("clean", reference, reference);
    }

    private static void Require(JsonObject reference, JsonObject request)
    {
        if (!JsonNode.DeepEquals(reference, LayerFsHost.Reference(request))) throw new IOException("The workspace revision changed.");
    }

    public void Dispose() => lease.Dispose();
}
