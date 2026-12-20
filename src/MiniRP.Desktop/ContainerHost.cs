using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MiniRP.Protocol;

namespace MiniRP.Desktop;

internal sealed class ContainerHost(string workspace)
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly ConcurrentDictionary<string, Running> runs = new();
    private readonly LayerFsHost layerFs = new(workspace);
    private Runtime? runtime;
    private sealed record Runtime(string Qemu, string Image, string ImageId);

    private sealed class Running(Process process, PersistentWorkspace directory, string mailbox)
    {
        internal readonly SemaphoreSlim Gate = new(1);
        internal bool Closed;
        internal Process Process => process;
        internal PersistentWorkspace Directory => directory;

        internal void RequireFrozen()
        {
            using var file = new FileStream(mailbox, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bytes = new byte[65536];
            file.ReadExactly(bytes);
            var length = Array.IndexOf(bytes, (byte)0);
            var reply = JsonNode.Parse(bytes.AsSpan(0, length < 0 ? bytes.Length : length)) as JsonObject;
            if (reply is null || !reply.GetBoolean("frozen") || reply.ContainsKey("op"))
                throw new IOException("The Linux workspace is not frozen.");
        }
        internal async Task Shutdown(CancellationToken ct)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonValues.Serialize(new JsonObject
                { ["op"] = "shutdown", ["id"] = Guid.NewGuid().ToString("N")[..12] }));
            Array.Resize(ref bytes, 65536);
            await using (var file = new FileStream(mailbox, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 1, true))
            {
                await file.WriteAsync(bytes, ct);
                await file.FlushAsync(ct);
            }
            await process.WaitForExitAsync(ct);
            if (process.ExitCode != 0) throw new IOException("The Linux workspace did not shut down cleanly.");
        }
    }

    public async Task<JsonObject> Handle(JsonObject request, CancellationToken ct)
    {
        var kind = request.GetString("kind");
        if (kind == "layerfs_store") return await layerFs.Handle(request, ct);
        if (kind is "container_opened" or "container_checkpoint" or "container_published" or "container_stop")
        {
            var id = LayerFsHost.RunId(request.GetString("run"));
            if (!runs.TryGetValue(id, out var running)) throw new IOException("The workspace is closed.");
            await running.Gate.WaitAsync(ct);
            try
            {
                if (running.Closed || running.Process.HasExited) throw new IOException("The workspace is closed.");
                if (kind == "container_opened") return running.Directory.Opened;
                if (kind == "container_published")
                {
                    running.Directory.Published(request);
                    return new();
                }
                running.RequireFrozen();
                if (kind == "container_checkpoint") return await running.Directory.Capture(request, ct);
                // The guest already froze all workspace descendants and
                // flushed the mounted filesystem. Preserve that boundary.
                await running.Shutdown(ct);
                running.Directory.Closed(request);
                running.Closed = true;
                return new();
            }
            finally { running.Gate.Release(); }
        }

        if (kind == "container_runtime")
        {
            await gate.WaitAsync(ct);
            try
            {
                runtime = await Find(ct);
                return new() { ["image"] = runtime.ImageId, ["room_vm"] = true, ["guest_arch"] = "aarch64",
                    ["workspace_storage"] = "layerfs", ["backend"] = "qemu" };
            }
            finally { gate.Release(); }
        }
        if (kind != "container_run") throw new IOException("Unknown workspace operation.");
        Runtime selected;
        await gate.WaitAsync(ct);
        try { selected = runtime ??= await Find(ct); }
        finally { gate.Release(); }
        if (request.GetString("image") != selected.ImageId || await VerifyImage(selected.Image, ct) != selected.ImageId ||
            request.GetString("backend") != "qemu")
            throw new IOException("The container image changed.");

        var runId = LayerFsHost.RunId(request.GetString("run"));
        var run = Path.Combine(workspace, "container-runs", runId);
        LayerFsHost.Unlinked(run);
        using var directory = new PersistentWorkspace(workspace, layerFs, request);
        await directory.Prepare(request, ct);
        var info = new ProcessStartInfo(selected.Qemu) { WorkingDirectory = run, UseShellExecute = false,
            CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-accel");
        info.ArgumentList.Add("tcg,tb-size=32");
        foreach (var value in request.GetArray("arguments"))
        {
            var argument = JsonValues.GetText(value).Replace("{kernel}", Path.Combine(selected.Image, "kernel"), StringComparison.Ordinal)
                .Replace("{initrd}", Path.Combine(selected.Image, "initrd.img"), StringComparison.Ordinal)
                .Replace("{rootfs}", Path.Combine(selected.Image, "root.squashfs").Replace(",", ",,"), StringComparison.Ordinal)
                .Replace("{workspace}", directory.Tree.Replace(",", ",,"), StringComparison.Ordinal);
            info.ArgumentList.Add(argument);
        }
        using var process = DesktopProcess.Start(info) ?? throw new IOException("Could not start QEMU.");
        var instance = new Running(process, directory, Path.Combine(run, "mailbox.raw"));
        if (!runs.TryAdd(runId, instance))
        {
            await LayerFsHost.Stop(process);
            throw new IOException("Duplicate workspace run.");
        }
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(ct);
            var errors = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            await output;
            var detail = await errors;
            await instance.Gate.WaitAsync(ct);
            try
            {
                if (!instance.Closed && process.ExitCode != 0)
                    throw new IOException($"QEMU exited with code {process.ExitCode}: " + detail[..Math.Min(detail.Length, 1000)].Trim());
                return new();
            }
            finally { instance.Gate.Release(); }
        }
        finally
        {
            await instance.Gate.WaitAsync();
            try
            {
                runs.TryRemove(runId, out _);
                await LayerFsHost.Stop(process);
                instance.Closed = true;
            }
            finally { instance.Gate.Release(); }
        }
    }
    private static async Task<Runtime> Find(CancellationToken ct)
    {
        var image = Path.GetFullPath(Environment.GetEnvironmentVariable("MINIRP_CONTAINER_IMAGE") ??
            Path.Combine(AppContext.BaseDirectory, "container-image"));
        var exe = OperatingSystem.IsWindows() ? "qemu-system-aarch64.exe" : "qemu-system-aarch64";
        var qemu = Environment.GetEnvironmentVariable("MINIRP_QEMU");
        if (string.IsNullOrWhiteSpace(qemu))
            qemu = DesktopExecutable.Find(exe, Path.Combine(AppContext.BaseDirectory, "qemu"));
        if (string.IsNullOrWhiteSpace(qemu) || !File.Exists(qemu))
            throw new IOException("Install the MiniRP ARM64 container image and QEMU to use the container skill.");
        return new(Path.GetFullPath(qemu), image, await VerifyImage(image, ct));
    }

    private static async Task<string> VerifyImage(string image, CancellationToken ct)
    {
        var manifest = Path.Combine(image, "SHA256SUMS");
        if (!File.Exists(manifest) ||
            !File.Exists(Path.Combine(image, "ROOM_VM")) || !File.Exists(Path.Combine(image, "ARM64_VIRT")) ||
            !File.Exists(Path.Combine(image, "HOST_FFMPEG")) || !File.Exists(Path.Combine(image, "LAYERFS_WORKSPACE")))
            throw new IOException("Install the MiniRP ARM64 container image and QEMU to use the container skill.");
        if (new FileInfo(manifest).Length is < 1 or > 1024) throw new IOException("Invalid container image manifest.");
        var sums = await File.ReadAllBytesAsync(manifest, ct);
        if (sums.Length is < 1 or > 1024) throw new IOException("Invalid container image manifest.");
        var expected = System.Text.Encoding.ASCII.GetString(sums).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var files = new[] { "kernel", "initrd.img", "root.squashfs" };
        if (expected.Length != files.Length) throw new IOException("Invalid container image manifest.");
        for (var index = 0; index < files.Length; index++)
        {
            await using var stream = File.OpenRead(Path.Combine(image, files[index]));
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
            if (expected[index].TrimEnd('\r') != hash + "  " + files[index])
                throw new IOException("Container image checksum mismatch.");
        }
        return Convert.ToHexStringLower(SHA256.HashData(sums));
    }
}
