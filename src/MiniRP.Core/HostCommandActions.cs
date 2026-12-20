namespace MiniRP.Core;

internal sealed record AssetCommandInput(string[] Args, AssetURL[]? ReadAssets, AssetURL[]? WriteAssets,
    AssetURL? StdinAsset, AssetURL? AssetUrl, int? Seconds);
internal sealed record AssetCommandResult(int ExitCode, string? Stderr, string? Output, AssetURL? AssetUrl,
    AssetURL[] WrittenAssets, int Bytes, bool? TimedOut);
internal sealed record ShellInput(string Command, int? Seconds, int? MemoryMiB);
internal sealed record ShellResult(int? ExitCode, string? Output, bool? OutputTruncated, int? OutputBytes,
    string? Status, string? Id, AssetURL? AssetUrl, string? Error, bool? TimedOut, int? Size, string? Instruction);
internal sealed record ShellJob(string Id, AssetURL Output);
internal sealed record ShellJobRequest(string Id);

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
    [Action("Run Bash in the current Linux workspace and return its result in this execution.")]
    Task<ShellResult> Shell(ShellInput input, CancellationToken token);

    [Action("Start Bash as a background job and return its ID and output Asset. Wait for a result using waitShell.")]
    Task<ShellJob> StartShell(ShellInput input, CancellationToken token);

    [Action("Return the terminal result of a Shell job you own. Ending this wait leaves the job running.")]
    Task<ShellResult> WaitShell(ShellJobRequest input, CancellationToken token);

    [Action("Observe the current state of a Shell job you own. The stream ends after its terminal result.", RegisteredFlow = true)]
    IAsyncEnumerable<ShellResult> WatchShell(ShellJobRequest input, CancellationToken token);

    [Action("Request cancellation of a running Shell job you own.")]
    Task<CancelReceipt> CancelShell(ShellJobRequest input, CancellationToken token);

}
