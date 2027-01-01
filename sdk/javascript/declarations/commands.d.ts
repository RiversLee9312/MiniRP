import type { AssetURL, UUID } from "./common.js";
import type { TaskController } from "./flows.js";

export interface ShellInput {
    /** Bash command of 1 to 12,000 characters. The host selects the invoking Agent's workspace. */
    command: string;
    /** Nonnegative integer. Zero or omission disables the command deadline. */
    seconds?: number;
    /** Integer memory limit in MiB, clamped to 256–2048. Defaults to 2048. */
    memoryMiB?: number;
}
export interface ShellController extends TaskController {}
export interface ShellOutput {
    exitCode?: number;
    /** Complete merged stdout and stderr for this state; not replaced by an Asset based on size. */
    output?: string;
    /** Retained for old persisted results. */
    outputTruncated?: boolean;
    /** Retained for old persisted results. */
    outputBytes?: number;
    status?: string;
    id?: UUID;
    /** Fixed complete output Asset for a Shell job. */
    assetUrl?: AssetURL;
    error?: string;
    timedOut?: boolean;
    size?: number;
    instruction?: string;
}
/** @deprecated Use ShellOutput. */
export type ShellResult = ShellOutput;
export interface NativeCommand {
    args: string[];
    readAssets?: AssetURL[];
    writeAssets?: AssetURL[];
    stdinAsset?: AssetURL;
    assetUrl?: AssetURL;
    seconds?: number;
}
export interface CommandResult {
    exitCode: number;
    stderr?: string;
    assetUrl?: AssetURL;
    writtenAssets: AssetURL[];
    bytes: number;
    timedOut?: boolean;
    /** Non-empty ffprobe standard output. */
    output?: string;
}
