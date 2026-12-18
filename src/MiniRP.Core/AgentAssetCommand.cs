using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed class AgentAssetCommand(HostPort port, string root,
    Func<string, PluginRuntime.AssetContent> open,
    Func<string, Func<Stream, CancellationToken, Task<JsonObject>>> prepareWrite,
    Func<string, Stream, CancellationToken, Task<string>> capture)
{
    internal AgentAssetCommand(HostPort port, AgentAssets assets, string root)
        : this(port, root, url => assets.Open(url, new()), assets.PrepareWrite, async (tool, stream, ct) =>
        {
            var stored = await assets.Output.StoreStream(tool + "-output",
                tool == "ffprobe" ? "text/plain" : "application/octet-stream", null,
                (output, token) => stream.CopyToAsync(output, token), ct);
            return stored.GetString("asset_url");
        }) { }

    private sealed record Destination(string Url, string Name, Func<Stream, CancellationToken, Task<JsonObject>> Write);

    internal AgentSkill Curl(string role) => Bind("curl", role, true);

    internal AgentSkill Media(string tool, bool canCreateAssets, string role) => Bind(tool, role, canCreateAssets);

    private AgentSkill Bind(string tool, string role, bool canCreateAssets)
    {
        var instruction = "Declare every input and output Asset and use its exact URL in command arguments. " +
            "Use pipe:0 and pipe:1 for standard input and output. " +
            (canCreateAssets ? "Create output files through api.Storage and api.ContainerFS. " : "Use pipe:1 for new output. ") +
            (tool == "ffprobe" ? "For metadata use -v error -show_streams -show_format -of json. " : "") +
            (tool == "ffmpeg" ? "Specify the output format, use -nostdin and -y, and use minirp:frame-%d for image sequences. " : "") +
            "Commands run on the host without a Linux workspace.";
        var (contract, action) = Command(tool, null);
        action = action with { Behavior = action.Behavior with { Result = SkillResult.Command } };
        return contract.Bind(role, false, [action], new(), instructions: instruction);
    }

    internal Task<JsonNode?> InvokePlugin(PluginPackage caller, string tool, JsonObject input, CancellationToken ct) =>
        Command(tool, caller).Action.Execute(input, ct);

    private (NativeSkillContract Contract, SkillAction Action) Command(string tool, PluginPackage? caller)
    {
        Task<AssetCommandResult> Execute(AssetCommandInput input, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (caller is not null && tool == "curl") input = PluginNetwork.Validate(caller, input);
            return Run(tool, input, ct);
        }
        return tool switch
        {
            "curl" => (CurlSkill.Contract, CurlSkill.MethodRun.Bind(Execute)),
            "ffmpeg" => (FFmpegSkill.Contract, FFmpegSkill.MethodRun.Bind(Execute)),
            "ffprobe" => (FFprobeSkill.Contract, FFprobeSkill.MethodRun.Bind(Execute)),
            _ => throw new ArgumentException("Unknown host command.")
        };
    }

    private async Task<AssetCommandResult> Run(string tool, AssetCommandInput command, CancellationToken ct)
    {
        var media = tool is "ffmpeg" or "ffprobe";
        var arguments = new JsonArray(command.Args.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
        if (arguments.Count is 0 or > 128 || JsonValues.Serialize(arguments).Length > 32768 ||
            command.Args.Any(value => value.Contains('\0')))
            throw new ArgumentException($"Supply up to 128 {tool} arguments.");
        var reads = Urls(command.ReadAssets);
        var writes = Urls(command.WriteAssets);
        var stdout = command.AssetUrl?.Value ?? "";
        if (writes.Contains(stdout, StringComparer.Ordinal)) throw new ArgumentException("Use a separate Asset for stdout.");
        var destinations = writes.Select((url, index) => new Destination(url, "write-" + index, prepareWrite(url))).ToArray();
        var writeStdout = stdout.Length > 0 ? prepareWrite(stdout) : null;
        var id = JsonValues.NewId();
        var directory = Path.Combine(root, media ? "ffmpeg-runs" : "curl-runs", id);
        Directory.CreateDirectory(directory);
        try
        {
            var files = new JsonArray();
            if (command.StdinAsset?.Value is { Length: > 0 } stdin) await Stage(stdin, "stdin");
            foreach (var destination in destinations)
            {
                if (reads.Contains(destination.Url, StringComparer.Ordinal)) await Stage(destination.Url, destination.Name);
                files.AddNode(new JsonObject { ["url"] = AssetUrlValue.Write(destination.Url), ["name"] = destination.Name, ["write"] = true });
            }
            foreach (var url in reads.Except(writes, StringComparer.Ordinal))
            {
                var name = "read-" + files.Count;
                await Stage(url, name);
                files.AddNode(new JsonObject { ["url"] = AssetUrlValue.Write(url), ["name"] = name, ["write"] = false });
            }

            if (media)
                foreach (var file in files.OfType<JsonObject>())
                {
                    var index = Array.IndexOf(reads, AssetUrlValue.Read(file["url"]));
                    if (index >= 0) file["sequence"] = "minirp:frame-" + index;
                }

            var reply = await port.CallHost(media ? "ffmpeg_run" : "curl_download", new()
            {
                ["tool"] = tool, ["run"] = id, ["args"] = arguments,
                ["seconds"] = command.Seconds ?? 0, ["files"] = files
            }, ct);
            var exit = reply.GetInt32("exit_code", -1);
            var written = new List<AssetURL>();
            if (exit == 0)
            {
                if (media)
                    foreach (var destination in destinations)
                        ValidateOutput(Path.Combine(directory, destination.Name));
                foreach (var destination in destinations)
                {
                    var file = Path.Combine(directory, destination.Name);
                    if (!File.Exists(file)) continue;
                    await using var input = Read(file);
                    await destination.Write(input, ct);
                    written.Add(new(destination.Url));
                }
            }
            var output = Path.Combine(directory, "stdout");
            await using var contents = Read(output);
            if (writeStdout is null && (contents.Length > 0 || exit == 0 && written.Count == 0) || exit != 0 && contents.Length > 0)
            {
                stdout = await capture(tool, contents, ct);
            }
            else if (writeStdout is not null && exit == 0) await writeStdout(contents, ct);
            else if (exit != 0) stdout = "";
            if (tool == "ffprobe" && contents.Length is > 0 and <= 12 * 1024)
            {
                contents.Position = 0;
                using var reader = new StreamReader(contents, leaveOpen: true);
                reply["output"] = await reader.ReadToEndAsync(ct);
            }
            return new(exit, reply["stderr"]?.GetValue<string>(), reply["output"]?.GetValue<string>(),
                stdout.Length == 0 ? null : new AssetURL(stdout), [..written], checked((int)contents.Length),
                reply["timed_out"]?.GetValue<bool>());
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        async Task Stage(string url, string name)
        {
            var staged = await AssetCodecs.Stage(directory, open(url), "stage-", MessageAttachments.MaxAssetBytes, ct);
            File.Move(staged, Path.Combine(directory, name));
        }
    }

    private static FileStream Read(string path) => ValidateOutput(path).OpenRead();

    private static FileInfo ValidateOutput(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 || file.Length > MessageAttachments.MaxAssetBytes)
            throw new IOException("Missing or invalid command output file.");
        return file;
    }

    private static string[] Urls(AssetURL[]? assets)
    {
        var urls = (assets ?? []).Select(item => item.Value).Distinct(StringComparer.Ordinal).ToArray();
        if (urls.Length > 8 || urls.Any(url => PluginUrls.Route(url, "assets").Length == 0))
            throw new ArgumentException("Supply up to eight Asset URLs per access list.");
        return urls;
    }
}
