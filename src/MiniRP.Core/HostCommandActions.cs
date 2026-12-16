namespace MiniRP.Core;

internal sealed record AssetCommandInput(string[] Args, AssetURL[]? ReadAssets, AssetURL[]? WriteAssets,
    AssetURL? StdinAsset, AssetURL? AssetUrl, int? Seconds);
internal sealed record AssetCommandResult(int ExitCode, string? Stderr, string? Output, AssetURL? AssetUrl,
    AssetURL[] WrittenAssets, int Bytes, bool? TimedOut);
internal sealed record ShellInput(string Command, int? Seconds, int? MemoryMiB, bool? Async);
internal sealed record ShellResult(int? ExitCode, string? Output, bool? OutputTruncated, int? OutputBytes,
    string? Status, string? DbKey, AssetURL? AssetUrl, string? Error, bool? TimedOut, int? Size, string? Instruction);

[Skill("Curl", "Transfer data using curl with authorized Assets.", SkillAccess.Public, "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot")]
internal interface ICurl
{
    [Action("Run curl arguments; declare every input and writable output Asset.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("FFmpeg", "Convert, trim, and combine media.", SkillAccess.Public, "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot")]
internal interface IFFmpeg
{
    [Action("Run ffmpeg arguments with authorized input and output Assets.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("FFprobe", "Inspect media streams, codecs, and duration.", SkillAccess.Public, "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot")]
internal interface IFFprobe
{
    [Action("Run ffprobe arguments with authorized input Assets.")]
    Task<AssetCommandResult> Run(AssetCommandInput input, CancellationToken token);
}

[Skill("Workspace", "Run Bash in the current Linux workspace.", SkillAccess.Public, "chat", "env", "preset", "search", "fetch", "plugin", "temporary", "copilot")]
internal interface IWorkspace
{
    [Action("Run a Bash command, optionally as an asynchronous job.")]
    Task<ShellResult> Shell(ShellInput input, CancellationToken token);
}
