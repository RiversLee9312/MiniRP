import type { MiniRPApi } from "./api.js";
import type { AssetBody, AssetChange, AssetWriter, ContainerFS, ContainerURL, PathURL } from "./assets.js";
import type { AssetURL, Json, JsonObject, UUID } from "./common.js";
import type { SharedFlow } from "./flows.js";
import type { GeneratedAgentSkills } from "./generated-skills.js";
import type { Ripgrep, RipgrepBytes, RipgrepReplaceOptions } from "./ripgrep.js";
import type { SkillClient, SkillInfo, SkillURL } from "./skills.js";

export type FixedAgentLibraryKind = "memory" | "history" | "flows" | "catalog" | "manual" | "world";
export type ContextAgentLibraryKind = "knowledge" | "searchCache";
export type CodeModeLibraryKind = FixedAgentLibraryKind | ContextAgentLibraryKind | "chats";
export type PluginOnlyLibraryKind = "state" | "sessions";
export type AgentContainerKind = "session" | "workspace" | "pluginDraft" | "preset";
export type EmptyStorageScope = Record<string, never>;
export type ContextLibraryScope = { context: "room" | "preset" };
export interface LibraryAvailability<K extends string = string> {
    kind: K;
    title: string;
    modes: readonly ("read" | "modify" | "watch")[];
}
export interface LibraryDirectory<K extends string = string> {
    libraries: (LibraryAvailability<K> & {scope: JsonObject})[];
    queries: (LibraryAvailability<K> & {scopeSchema: JsonObject})[];
}
export interface ContainerDirectoryEntry<K extends string = string> {
    kind: K;
    title: string;
    scope: JsonObject;
}
export type ChatLibraryScope = { view: "directory" } | { view: "manage" } |
    ({ view: "history"; query?: string; before?: number; limit?: number } &
        ({ chat: UUID; current?: never } | { chat?: never; current: true }));
export interface CodeModeSkillSummary {
    name: string;
    url: SkillURL;
    displayName: string;
    description: string;
    /** Present when this active Skill exposes a client through open(url). */
    callable?: boolean;
    documentation?: AssetURL;
    important?: string;
    active: boolean;
}
export interface CodeModeSkillInfo extends SkillInfo {
    displayName: string;
    callable?: boolean;
    active: true;
    symbol?: string;
    tools?: readonly JsonObject[];
}

/** The caller-specific declarations consumed by the host contract generator. */
export interface AgentStorage {
    /** List the currently authorized Libraries and their query scopes. */
    listLibraries(): Promise<LibraryDirectory<CodeModeLibraryKind>>;
    /** List the available session, workspace, draft and preset containers with their scopes. */
    listContainers(): Promise<ContainerDirectoryEntry<AgentContainerKind>[]>;
    /** Obtain a ContainerURL for an available container. Pass an empty scope object. */
    getContainerAssetURL?(kind: AgentContainerKind, scope: EmptyStorageScope): Promise<ContainerURL>;
    /** Obtain an AssetURL for a Library in the current execution context. Pass an empty scope object. */
    getLibraryAssetURL(kind: FixedAgentLibraryKind, scope: EmptyStorageScope): Promise<AssetURL>;
    /** Obtain an AssetURL for the current room or preset's Library. Use listLibraries to find the available context. */
    getLibraryAssetURL(kind: ContextAgentLibraryKind, scope: ContextLibraryScope): Promise<AssetURL>;
    /** Obtain an AssetURL for the chats directory, management or history view. */
    getLibraryAssetURL(kind: "chats", scope: ChatLibraryScope): Promise<AssetURL>;
}
export interface AgentContainerOverrides {
    /** Locate or create a file relative to an authorized container or directory. */
    getFile(root: ContainerURL, path: string, options?: { create?: boolean; mime?: string }): Promise<PathURL>;
}
export interface AgentAssetIO {
    /** Collect committed changes to an authorized Asset. */
    watch(url: AssetURL): SharedFlow<AssetChange>;
    /** Read the bytes of an authorized Asset. Use await using or close. */
    openRead(url: AssetURL): Promise<AssetBody>;
    /** Write an authorized Asset through a standard byte stream. Closing commits. */
    openWrite(url: AssetURL): Promise<AssetWriter>;
    /** Open an authorized Asset. @deprecated Use openRead. */
    open(url: AssetURL): Promise<AssetBody>;
    /** Replace authorized Asset bytes. @deprecated Use openWrite and pipeTo. */
    write(url: AssetURL, source: Blob | Uint8Array | ArrayBuffer | globalThis.AsyncIterable<Uint8Array>): Promise<void>;
}
export interface AgentSkills<Map extends object = CodeModeSkillMap> {
    /** All visible Skills, including inactive entries. */
    list(): Promise<readonly CodeModeSkillSummary[]>;
    /** List the currently active Skills. */
    listActive(): Promise<readonly (CodeModeSkillSummary & { active: true })[]>;
    /** Reflect an active Skill by its canonical URL or unique short name. */
    inspect(url: SkillURL | Capitalize<string>): Promise<CodeModeSkillInfo>;
    /** Open the authorized active Skill with the same members as the direct API. */
    open<K extends Extract<keyof Map, string>>(id: K | AgentSkillURL<K>): Promise<NonNullable<Map[K]>>;
    /** Open a dynamically provided Skill with an explicitly declared contract. */
    open<T = Record<string, (input?: JsonObject) => Promise<Json>>>(id: SkillURL | Capitalize<string>): Promise<SkillClient<T>>;
}
interface AgentClientContracts {
    Storage: AgentStorage;
    ContainerFS: AgentContainerOverrides;
    Assets: AgentAssetIO;
    Skills: AgentSkills;
    CheckpointRipgrep: CheckpointRipgrep;
}

/** Local replacement operations remain available in a read-only checkpoint. */
export interface CheckpointRipgrep extends Pick<Ripgrep, "search"> {
    /** Replace contents of a string in memory. */
    replace(options: {string:string;blob?:never;asset?:never;path?:never} & RipgrepReplaceOptions<string>): Promise<{value?:string;changes:number}>;
    /** Replace contents of a byte sequence in memory. */
    replace<T extends RipgrepBytes>(options: {blob:T;string?:never;asset?:never;path?:never} & RipgrepReplaceOptions<RipgrepBytes>): Promise<{value?:T;changes:number}>;
}

type AgentLibrary = Pick<MiniRPApi["Library"], "read"> & Partial<Omit<MiniRPApi["Library"], "read">>;
/** File capabilities in Agent Code Mode. Discovery and every call recheck the active Skills. */
export interface CodeModeFiles {
    readonly Storage: AgentStorage;
    readonly ContainerFS?: Omit<ContainerFS, "getFile"> & AgentContainerOverrides;
    readonly Assets?: AgentAssetIO & NonNullable<GeneratedAgentSkills["Assets"]>;
    readonly Text: Pick<MiniRPApi["Text"], "encode" | "decode">;
    readonly Hooks: Pick<MiniRPApi["Hooks"], "stateFlow" | "sharedFlow">;
    readonly Harness: MiniRPApi["Harness"];
    readonly Library?: AgentLibrary;
    readonly Ripgrep: Ripgrep;
}
type BaseAgentSkill = "Assets" | "Library" | "Skills" | "CodeMode" | "Subagents" | "Search" | "PluginDev" | "WorldState" | "PresetEditing";
export type AgentSkillURL<K extends string> = SkillURL & { readonly href: `minirp://skills/${K extends BaseAgentSkill ? "minirp.base" : "minirp.api"}/${K}` };
/** Capabilities are projected according to role, activation, and the current execution. */
export interface CodeModeSkillMap extends CodeModeFiles, Omit<GeneratedAgentSkills, "Assets"> {
    readonly Skills: AgentSkills;
    readonly CodeMode?: object;
    readonly WorldState?: object;
    readonly PresetEditing?: object;
}
export interface CodeModeApi extends CodeModeSkillMap {}
/** A checkpoint exposes discovery and read-only session history and local text operations. */
export interface CheckpointCodeModeApi extends Pick<CodeModeFiles, "Text" | "Hooks" | "Harness"> {
    readonly Storage: Omit<AgentStorage, "getContainerAssetURL">;
    readonly Library: Pick<MiniRPApi["Library"], "read">;
    readonly Ripgrep: CheckpointRipgrep;
    readonly Skills: AgentSkills<Omit<CheckpointCodeModeApi, "Skills">>;
}
export type CodeModeCommunications = NonNullable<GeneratedAgentSkills["Communications"]>;
export type InboxFlowSubscription = Awaited<ReturnType<NonNullable<CodeModeCommunications["inboxStatus"]>>>["subscriptions"][number];

export type ChatAgentLifecycleRequest = {
    request: UUID;
    participant: string;
    accepted: boolean;
    lifecycle: "starting" | "stopping" | "enabled" | "disabled";
    requested: "enabled" | "disabled";
    status: "pending" | "deferred" | "completed" | "failed" | "cancelled";
    error?: string;
};
