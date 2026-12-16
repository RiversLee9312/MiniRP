namespace MiniRP.Core;

internal sealed record AssetCommandInput(string[] Args, AssetURL[]? ReadAssets, AssetURL[]? WriteAssets,
    AssetURL? StdinAsset, AssetURL? AssetUrl, int? Seconds);
internal sealed record AssetCommandResult(int ExitCode, string? Stderr, string? Output, AssetURL? AssetUrl,
    AssetURL[] WrittenAssets, int Bytes, bool? TimedOut);
internal sealed record ShellInput(string Command, int? Seconds, int? MemoryMiB, bool? Async);
internal sealed record ShellWaitInput(string DbKey);
internal sealed record ShellResult(int? ExitCode, string? Output, bool? OutputTruncated, int? OutputBytes,
    string? Status, string? DbKey, AssetURL? AssetUrl, string? Error, bool? TimedOut, int? Size, string? Instruction);

[Skill("Curl", "Transfer data using curl with authorized Assets.", SkillAccess.Public, "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot")]
internal interface ICurl
{
    [Action("Run curl with argument tokens in args. Declare each input in readAssets and each writable destination in writeAssets; stdinAsset may provide input. Requires HTTP permission and a declared origin. Use Secrets for credentials. Returns exitCode, stderr and writtenAssets; seconds limits execution.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("FFmpeg", "Convert, trim, and combine media.", SkillAccess.Public, "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot")]
internal interface IFFmpeg
{
    [Action("Run FFmpeg with argument tokens in args. Use -nostdin, -y and an explicit format. Declare each -i URL in readAssets. For file output use the exact URL in args and writeAssets. For stdout use pipe:1 with assetUrl as destination and omit it from writeAssets. Example args for a still: [\"-nostdin\",\"-y\",\"-i\",src,\"-frames:v\",\"1\",\"-c:v\",\"mjpeg\",\"-f\",\"image2pipe\",\"pipe:1\"] with readAssets:[src], assetUrl:dst. Check exitCode, timedOut and stderr before using assetUrl or writtenAssets. seconds limits execution.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("FFprobe", "Inspect media streams, codecs, and duration.", SkillAccess.Public, "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot")]
internal interface IFFprobe
{
    [Action("Inspect media with ffprobe argument tokens. Declare input URLs in readAssets. Returns exitCode and output for small responses, or an output Asset when available. Check stderr on failure.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("Workspace", "Run Bash in the current Linux workspace.", SkillAccess.Public, "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot")]
internal interface IWorkspace
{
    [Action("Run a Bash command in the current Agent Linux workspace. Supply command, optional seconds and memoryMiB. By default await the result; async:true returns a dbKey for waitShell. Output may be truncated. Requires an available workspace and permission. Example: const job = await api.Workspace.shell({command: \"pwd\", async: true}); then await api.Workspace.waitShell({dbKey: job.dbKey}).")]
    Task<ShellResult> Shell(ShellInput input, CancellationToken token);

    [Action("Wait for the asynchronous shell job identified by dbKey in this session. Returns terminal status, exit code and available output or output Asset. Cancelling the wait leaves the job running.")]
    Task<ShellResult> WaitShell(ShellWaitInput input, CancellationToken token);
}
