namespace MiniRP.Core;

internal sealed record AssetCommandInput(string[] Args, AssetURL[]? ReadAssets, AssetURL[]? WriteAssets,
    AssetURL? StdinAsset, AssetURL? AssetUrl, int? Seconds);
internal sealed record AssetCommandResult(int ExitCode, string? Stderr, string? Output, AssetURL? AssetUrl,
    AssetURL[] WrittenAssets, int Bytes, bool? TimedOut);
internal sealed record ShellInput(string Command, int? Seconds, int? MemoryMiB);
internal sealed record ShellOutput(int? ExitCode, string? Output, bool? OutputTruncated, int? OutputBytes,
    string? Status, string? Id, AssetURL? AssetUrl, string? Error, bool? TimedOut, int? Size, string? Instruction);
internal interface ShellController { }

[Skill("Curl", "Transfer data using curl with authorized Assets.", SkillAccess.Public, "chat", "env", "preset", "temporary", "copilot")]
internal interface ICurl
{
    [Action("Run curl with argument tokens in args. Declare each input in readAssets and each writable destination in writeAssets; stdinAsset may provide input. Requires HTTP permission and a declared origin. Use Secrets for credentials. Returns exitCode, stderr and writtenAssets; seconds limits execution.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("FFmpeg", "Convert, trim, and combine media.", SkillAccess.Public, "chat", "env", "preset", "temporary", "copilot")]
internal interface IFFmpeg
{
    [Action("Run FFmpeg with argument tokens in args. Use -nostdin, -y and an explicit format. Declare each -i URL in readAssets. For file output use the exact URL in args and writeAssets. For stdout use pipe:1 with assetUrl as destination and omit it from writeAssets. Example args for a still: [\"-nostdin\",\"-y\",\"-i\",src,\"-frames:v\",\"1\",\"-c:v\",\"mjpeg\",\"-f\",\"image2pipe\",\"pipe:1\"] with readAssets:[src], assetUrl:dst. Check exitCode, timedOut and stderr before using assetUrl or writtenAssets. seconds limits execution.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("FFprobe", "Inspect media streams, codecs, and duration.", SkillAccess.Public, "chat", "env", "preset", "temporary", "copilot")]
internal interface IFFprobe
{
    [Action("Inspect media with ffprobe argument tokens. Declare input URLs in readAssets. Returns exitCode and complete non-empty standard output in output, plus an output Asset when available. Check stderr on failure.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("Workspace", "Run Bash in the current Linux workspace.", SkillAccess.Public, "chat", "env", "preset", "temporary", "copilot")]
internal interface IWorkspace
{
    [Action("Run Bash in the current Linux workspace and return its complete result in this execution. stdout and stderr are merged; output above the guest limit fails clearly.")]
    Task<ShellOutput> Shell(ShellInput input, CancellationToken token);

    [Action("Start Bash in the current Linux workspace and return a ValueTask with ShellOutput State. The shell job is owned by this session's Outbox and survives the creating exec. Use task.watch(), task.readHistory(), and task.controller.cancel().")]
    Task<SkillValueTask<ShellController, ShellOutput>> StartShell(ShellInput input, CancellationToken token);
}
