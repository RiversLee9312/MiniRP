#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

// Exercise the published host without the build machine's PATH or working directory.
var root = Path.GetFullPath(args.Single());
AppContext.SetData("APP_CONTEXT_BASE_DIRECTORY", root + Path.DirectorySeparatorChar);
Environment.SetEnvironmentVariable("PATH", Environment.SystemDirectory);
SetErrorMode(3);
var scratch = Directory.CreateTempSubdirectory("MiniRP tools ");
var original = Environment.CurrentDirectory;
try
{
    Environment.CurrentDirectory = scratch.FullName;
    await CheckWebShutdown();
    await Run("curl/minirp-curl.exe", ["--disable", "--version"]);
    var firmware = Path.Combine(root, "qemu/firmware");
    foreach (var file in new[] { "bios-256k.bin", "linuxboot_dma.bin", "kvmvapic.bin" })
        if (new FileInfo(Path.Combine(firmware, file)).Length == 0) throw new IOException(file);
    await Run("qemu/qemu-system-x86_64.exe", ["-L", firmware, "-machine", "q35", "-accel", "tcg",
        "-nodefaults", "-no-user-config", "-display", "none", "-S", "-qmp", "stdio",
        "-netdev", "user,id=test", "-device", "virtio-net-pci,netdev=test,romfile="], checkQmp: true);

    Assembly.LoadFrom(Path.Combine(root, "MiniRP.Protocol.dll"));
    var host = Assembly.LoadFrom(Path.Combine(root, "minirp.dll"));
    var sampler = host.GetType("MiniRP.Desktop.AgentMediaSampler", true)!.GetMethod("Sample")!;
    await Run("ffmpeg/ffmpeg.exe", ["-v", "error", "-f", "lavfi", "-i", "color=s=32x24:d=0.4",
        "-f", "lavfi", "-i", "sine=d=0.4", "-c:v", "libx264", "-c:a", "aac", "-f", "matroska", "pipe:1"],
        output: "asset-source-video");
    // The FFprobe skill and attachment previews use separate host entry points.
    const string run = "0123456789ab";
    const string url = "minirp://assets/minirp.media/input";
    var directory = Directory.CreateDirectory(Path.Combine(scratch.FullName, "ffmpeg-runs", run));
    File.Copy("asset-source-video", Path.Combine(directory.FullName, "input"));
    var commands = host.GetType("MiniRP.Desktop.AssetCommandHost", true)!;
    var instance = Activator.CreateInstance(commands, scratch.FullName);
    var probe = new JsonObject
    {
        ["run"] = run, ["tool"] = "ffprobe", ["seconds"] = 15,
        ["args"] = new JsonArray("-v", "error", "-show_streams", "-of", "json", url),
        ["files"] = new JsonArray(new JsonObject
        {
            ["url"] = new JsonObject { ["type"] = "asset", ["href"] = url }, ["name"] = "input"
        })
    };
    var handle = commands.GetMethod("Handle", BindingFlags.Instance | BindingFlags.NonPublic)!;
    var invalid = (JsonObject)probe.DeepClone();
    invalid["files"]![0]!["url"] = url;
    try
    {
        await (Task<JsonObject>)handle.Invoke(instance, [invalid, CancellationToken.None])!;
        throw new InvalidOperationException("FFprobe accepted a raw Asset URL.");
    }
    catch (IOException error) when (error.Message.Contains("typed Asset URL", StringComparison.Ordinal)) { }
    var response = await (Task<JsonObject>)handle.Invoke(instance, [probe, CancellationToken.None])!;
    if (response["exit_code"]!.GetValue<int>() != 0 ||
        JsonNode.Parse(File.ReadAllText(Path.Combine(directory.FullName, "stdout")))?["streams"]?.AsArray().Count != 2)
        throw new IOException($"FFprobe asset command failed: {response}");
    Console.WriteLine("Passed FFprobe asset command");
    await Sample("video", "video_metadata");
    await Sample("video", "video_encode");
    await Sample("video", "audio_clip");
    await Sample("video", "video_frame");
    File.Move("asset-sample-video_frame", "asset-source-image");
    await Sample("image", "image_metadata");
    await Sample("image", "image_preview");
    await Sample("image", "image_decode");
    foreach (var format in new[] { "jpeg", "png", "webp" }) await Sample("image", "image_encode", format);

    async Task Sample(string source, string mode, string format = "")
    {
        var output = "asset-sample-" + mode + format;
        var request = new JsonObject { ["source"] = "asset-source-" + source, ["output"] = output,
            ["mode"] = mode, ["format"] = format };
        var result = await (Task<JsonObject>)sampler.Invoke(null, [scratch.FullName, request, CancellationToken.None])!;
        if (mode.EndsWith("_metadata", StringComparison.Ordinal)
            ? result["width"]!.GetValue<int>() != 32 || result["height"]!.GetValue<int>() != 24
            : new FileInfo(output).Length == 0) throw new IOException(mode);
        Console.WriteLine($"Passed {mode} {format}");
    }
}
finally
{
    Environment.CurrentDirectory = original;
    scratch.Delete(true);
}

async Task CheckWebShutdown()
{
    var name = Guid.NewGuid().ToString("N");
    using var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    var info = new ProcessStartInfo(Path.Combine(root, "minirp.exe"))
    {
        UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
        ArgumentList = { "--desktop-backend", Path.Combine(scratch.FullName, "workspace"), name,
            Path.Combine(scratch.FullName, "browser"), "Service" }
    };
    info.Environment["TEMP"] = info.Environment["TMP"] = scratch.FullName;
    using var backend = Process.Start(info)!;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    try
    {
        await pipe.WaitForConnectionAsync(timeout.Token);
        var line = await backend.StandardOutput.ReadLineAsync(timeout.Token);
        if (line?.StartsWith("MiniRP WebUI:", StringComparison.Ordinal) != true)
            throw new IOException("Web backend did not start.");
        scratch.GetDirectories("minirp-web-*").Single().Delete();
        pipe.Dispose();
        await backend.WaitForExitAsync(timeout.Token);
        if (backend.ExitCode != 0) throw new IOException("Web shutdown failed after temporary directory cleanup.");
        Console.WriteLine("Passed Web shutdown after temporary directory cleanup");
    }
    finally { if (!backend.HasExited) backend.Kill(true); }
}

async Task Run(string name, string[] arguments, bool checkQmp = false, string? output = null)
{
    var info = new ProcessStartInfo(Path.Combine(root, name)) { UseShellExecute = false,
        RedirectStandardInput = checkQmp, RedirectStandardOutput = output != null || checkQmp };
    foreach (var arg in arguments) info.ArgumentList.Add(arg);
    using var process = Process.Start(info)!;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    try
    {
        if (checkQmp)
        {
            var greeting = await process.StandardOutput.ReadLineAsync(timeout.Token);
            if (greeting == null || JsonNode.Parse(greeting)?["QMP"]?["version"] == null)
                throw new IOException($"QEMU failed to initialize: {greeting}");
            // The paused VM has no writable drives. End it after the QMP handshake.
            process.Kill();
            await process.WaitForExitAsync(timeout.Token);
            Console.WriteLine("Passed QEMU initialization");
            return;
        }
        if (output != null)
        {
            await using var file = File.Create(output);
            await process.StandardOutput.BaseStream.CopyToAsync(file, timeout.Token);
        }
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode != 0) throw new IOException($"{name} exited with 0x{process.ExitCode:X8}");
        Console.WriteLine($"Passed {name}");
    }
    finally { if (!process.HasExited) process.Kill(true); }
}

[DllImport("kernel32.dll")]
static extern uint SetErrorMode(uint mode);
