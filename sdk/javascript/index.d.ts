export type Json = null | boolean | number | string | Json[] | { [name: string]: Json };
export type JsonObject = { [name: string]: Json };
export type PluginUrlScheme = "minirp" | "minichat";
export type ActionURL = `minirp://actions/${string}/${string}`;
/** A raw stream field. Peek does not subscribe. Each next waits for a new emission. */
export interface AsyncIterable<T> {
    current(): Promise<T | undefined>;
    next(): Promise<T>;
}
export interface StateSource<T> { emit(value: T): Promise<void> }
export type StateSources<T> = {
    readonly [K in keyof T as T[K] extends AsyncIterable<unknown> ? K : never]:
        T[K] extends AsyncIterable<infer S> ? StateSource<S> : never
};
export interface SharedFlow<T> { [Symbol.asyncIterator](): AsyncIterableIterator<T> }
export interface StateFlow<T> extends SharedFlow<T> { current(): Promise<T | undefined> }
type VariantKeys<T> = T extends unknown ? keyof T : never;
/** Object variants are closed. A single call cannot supply selectors from another branch. */
export type ActionVariant<T, All = T> = T extends Blob | Uint8Array | ArrayBuffer ? T :
    T extends readonly unknown[] ? { [I in keyof T]: ActionVariant<T[I]> } :
    T extends object ? { [K in keyof T]: ActionVariant<T[K]> } &
        { [K in Exclude<VariantKeys<All>, keyof T>]?: never } : T;
export type ActionStub<T> = { readonly [M in keyof T]: T[M] extends AsyncIterable<infer S>
    ? AsyncIterable<S> : T[M] extends (...args: infer P) => Promise<infer R>
    ? (...args: { [I in keyof P]: ActionVariant<P[I]> }) => Promise<ActionVariant<R>> : never };
export type HookUrl = `${PluginUrlScheme}://hooks/${string}/${string}`;
export type EventUrl = HookUrl;
export type AssetURL = `${PluginUrlScheme}://assets/${string}/${string}`;
/** Created by the host when a file is shared with an Agent. Use the URL supplied by the host. */
export type WorkspaceAssetURL = `minirp://assets/minirp.attachments/${string}`;
export type AssetToolResult = AssetURL | readonly AssetURL[];
export type LibraryAgent = SessionAgent | "copilot" | "plugin" | "model-help" | "title" | "media-description" | "plugin-generation";
/** IDs reference public Assets declared in the same signed manifest. */
export interface PluginLibraryDeclaration {
    asset: string;
    title: string;
    /** Agent access within the plugin's scope. Omitted read allows all roles. Omitted write allows none. */
    access?: { read?: readonly (LibraryAgent | "*")[]; write?: readonly (LibraryAgent | "*")[] };
    entries: readonly { asset: string; title: string; description?: string }[];
}
export type UUID = `${string}-${string}-${string}-${string}-${string}`;
export interface PluginManifestIdentity {
    /** Public application/vnd.sqlite3 Assets containing a template/root record owned by this plugin. */
    agentTemplates?: readonly AssetURL[];
    id: string;
    packageName: string;
    /** Defaults to packageName. Sharing a group requires the same verified signing certificate. */
    groupId?: string;
    /** Canonical lowercase UUID of the owning preset. */
    presetId?: UUID;
    libraries?: readonly PluginLibraryDeclaration[];
}
export interface AgentTemplate {
    role: LibraryAgent;
    name: string;
    instructions: string;
}
export interface RoomLoadingDeclaration {
    /** Maps ensemble character IDs to their positive integer progress ceilings, starting from zero. */
    progress: Readonly<Record<string, number>>;
}
export type BackgroundVariants = Readonly<Partial<Record<"square" | "landscape" | "portrait", string>>>;
export type PluginAssetDeclaration = {
    id: string;
    mimeType: string;
    accessibility?: "private" | "protected" | "public";
    writable?: boolean;
    /** IDs of alternate media Assets in this manifest. */
    backgroundVariants?: BackgroundVariants;
} & ({ type: "file"; path: string } | { type: "dynamic"; handler: HookUrl })
  & ({ listenable: true; changeEvent: EventUrl } | { listenable?: false; changeEvent?: never });
/** Display-only RFC 6901 pointers into fields already declared in manifest.library. */
export type ManifestTextPointer = `/${string}`;
export interface PluginManifestI18n {
    defaultLocale?: string;
    locales: Readonly<Record<string, Readonly<Partial<Record<ManifestTextPointer, string>>>>>;
}

export interface CardDeclaration {
    id: string;
    title: string;
    program: string;
    state?: string;
    /** Translatable labels exposed as $labels in the card program. */
    labels?: Readonly<Record<string, string>>;
}
export type RuntimeTranslationCatalog = Readonly<Partial<Record<string, string>>>;
export interface RuntimeI18n {
    defaultLocale?: string;
    locales: Readonly<Record<string, RuntimeTranslationCatalog>>;
    /** Original messages used if neither the requested nor the default locale defines a key. */
    source?: RuntimeTranslationCatalog;
}
export type I18nArgument = string | number | boolean | null | undefined;
export type Translate = (locale: string | null | undefined, key: string, ...values: I18nArgument[]) => string;
export interface SettingDeclaration {
    key: string;
    type: "group" | "page" | "boolean" | "choice" | "text" | "link" | "markdown" | "openui";
    assetUrl?: AssetURL;
    title?: string;
    description?: string;
    titles?: Readonly<Record<string, string>>;
    /** PNG, JPEG or WebP Asset declared by this plugin. */
    icon?: AssetURL;
    default?: string | boolean | null;
    multiline?: boolean;
    content?: string;
    markdown?: string;
    url?: HookUrl;
    items?: readonly SettingDeclaration[];
    options?: readonly { value: string; title: string }[];
}
export type ConversationAgent = "chat" | "env" | "preset";
export type SessionAgent = ConversationAgent | "search" | "fetch" | "temporary";
/** References read-only card IDs in the same signed manifest's root cards array. */
export type SkillToolPresentationDeclaration =
    | { arguments: string; result?: string }
    | { arguments?: string; result: string };
export type SkillURL = `minirp://skills/${string}/${string}`;
type Visibility = "private" | "protected" | "public";
type PluginCaller = Visibility | "*" | "same-signer" | {packageName: string; signer: string};
type Callers<T> = readonly [T, ...T[]];
/** Visibility further limits the explicit caller lists. At least one nonempty list is required. */
export type SkillAccess = { visibility?: Visibility } & (
    { agents: Callers<LibraryAgent>; plugins?: Callers<PluginCaller> } |
    { plugins: Callers<PluginCaller>; agents?: Callers<LibraryAgent> }
);
export interface SkillInfo {
    name: string;
    title?: string;
    description: string;
    important?: string;
    documentation: AssetURL;
    service?: ActionURL;
}
export type SkillDeclaration = SkillInfo & {
    access: SkillAccess;
    service: ActionURL;
    display?: Record<string, {title?: string; presentation?: SkillToolPresentationDeclaration}>;
    assetResults?: readonly string[];
    cards?: readonly string[];
    stateEntries?: readonly string[];
};
export interface AvailableSkill extends SkillInfo { url: SkillURL }
type HostSkillMap = {
    [K in Exclude<keyof MiniRPApi, "environment"> as K extends "Sessions" ? "harness" :
        K extends "Harness" | "Ripgrep" ? K :
        K extends "FFmpeg" | "FFprobe" ? Lowercase<K> : Uncapitalize<K>]: MiniRPApi[K]
};
export interface PluginSkills {
    /** List Skills visible in this preset, with their documentation Asset URLs. */
    list(): Promise<AvailableSkill[]>;
    /** Return the public description of one authorized Skill by its stable URL. */
    inspect(url: SkillURL): Promise<AvailableSkill>;
    /** Resolve a visible Skill to its bound API. The host checks access again on each call. */
    open<K extends keyof HostSkillMap>(url: `minirp://skills/minirp.api/${K}`): Promise<HostSkillMap[K]>;
    open<T>(url: SkillURL): Promise<ActionStub<T>>;
}
export type Scope = "session" | "room" | "chat" | "preset";
export type RoomTarget = { preset?: UUID; room?: UUID };
export type ReadTarget = RoomTarget & { chat?: UUID };
export type ChatTarget = ReadTarget & { agent?: ConversationAgent };
export type Page = { offset?: number; limit?: number };

export interface Environment {
    /** The locale of this invocation. Older hosts can omit this field. */
    readonly locale?: string | null;
    readonly session?: string | null;
    readonly chat?: UUID | null;
    readonly room?: UUID | null;
    readonly participant?: string | null;
    readonly preset?: UUID | null;
    readonly agent?: SessionAgent | "title" | null;
}

export interface SelectedFile {
    id: string;
    name: string;
    mime: string;
}

export interface Message {
    role: "user" | "assistant" | "system";
    agent: string;
    text: string;
    participant?: string | null;
    speaker?: string | null;
}

export interface Queued { queued: true; request: string }
export interface Accepted { accepted: true }
export interface AssetBody {
    readonly mimeType: string;
    readonly length: number | null;
    readonly body: ReadableStream<Uint8Array>;
}
export interface AssetBytes { readonly mimeType: string; readonly bytes: Uint8Array }
export interface AssetMetadata {
    readonly url: AssetURL;
    readonly package: string;
    readonly id: string;
    readonly source: "workspace_file" | "plugin" | "agent_file";
    readonly mime: string;
    readonly length: number | null;
    readonly name: string | null;
    readonly writable: boolean;
    readonly listenable: boolean;
    readonly changeEvent?: EventUrl;
}
export type TextEncoding = "utf-8" | "utf-16le" | "utf-16be" | "utf-32le" | "utf-32be" | "ascii"
    | "gb18030" | "gbk" | "big5" | "shift-jis" | "euc-jp" | "euc-kr" | "iso-8859-1" | "windows-1252" | "windows-1251";
export type TextPage = { text: string; offset: number; nextOffset: number | null };
export interface ShellInput {
    /** Bash command of 1 to 12,000 characters. The host selects the invoking Agent's workspace. */
    command: string;
    /** Nonnegative integer. Zero or omission disables the command deadline. */
    seconds?: number;
    /** Integer memory limit in MiB, clamped to 256–2048. Defaults to 2048. */
    memoryMiB?: number;
    /** Return the running job immediately. */
    async?: boolean;
}
export interface ShellResult {
    exitCode?: number;
    output?: string;
    outputTruncated?: boolean;
    outputBytes?: number;
    status?: string;
    dbKey?: string;
    assetUrl?: AssetURL;
    error?: string;
    timedOut?: boolean;
    size?: number;
    instruction?: string;
}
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
    /** Small ffprobe responses only. */
    output?: string;
}
/** Top-left source coordinates. Use pixels for images and video frames and points for PDF pages. */
export type ImageViewport = { x: number; y: number; width: number; height: number };
export interface RenderedImage extends AssetBody {
    readonly width: number;
    readonly height: number;
    readonly sourceWidth: number;
    readonly sourceHeight: number;
}
export interface StructuredState { key: string; scope: Scope; value: JsonObject; revision: number }

export type ContainerURL = `minirp://containers/${string}`;
export type PathURL = `minirp://files/${string}`;
export type AssetRight = "read" | "write" | "ownership";
export interface ContainerFS {
    /** Resolve a file relative to the container root. Set create to create a missing file. */
    getFile(root: ContainerURL, path: string, options?: { create?: boolean }): Promise<PathURL>;
    /** Resolve or create a directory relative to the container root. */
    getDirectory(root: ContainerURL, path: string, options?: { create?: boolean }): Promise<PathURL>;
    /** List immediate children of the selected directory. */
    entries(root: ContainerURL, path?: string): Promise<{url: PathURL; name: string; kind: "file" | "directory"}[]>;
    /** Inspect a file or directory without opening its contents. */
    stat(file: PathURL): Promise<{path: string; size: number; kind: "file" | "directory"}>;
    /** Move an entry to another relative path in this container. */
    move(file: PathURL, path: string): Promise<void>;
    /** Rename an entry within its current parent directory. */
    rename(file: PathURL, newName: string): Promise<void>;
    /** Remove an entry from its container. */
    remove(file: PathURL): Promise<void>;
    /** Open a file as a scoped Asset handle. Use Assets for bytes or Library for transactions. */
    open(file: PathURL, access?: readonly AssetRight[]): Promise<AssetURL>;
    /** Release the handle after closing readers and Library connections. */
    close(url: AssetURL): Promise<void>;
}

export type LibraryKey = string | number | readonly LibraryKey[];
export type LibraryRange = LibraryKey | {only?: LibraryKey; lower?: LibraryKey; upper?: LibraryKey; lowerOpen?: boolean; upperOpen?: boolean};
export interface LibraryRow<T> { key: LibraryKey; primaryKey: LibraryKey; value: T }
export interface LibraryIndex<T> {
    get(key: LibraryKey): Promise<T | undefined>;
    getKey(key: LibraryKey): Promise<LibraryKey | undefined>;
    count(query?: LibraryRange): Promise<number>;
    getAll(query?: LibraryRange, count?: number): Promise<T[]>;
    openCursor(query?: LibraryRange, direction?: "next" | "prev"): globalThis.AsyncIterable<LibraryRow<T>>;
    iterate(query?: LibraryRange, direction?: "next" | "prev"): globalThis.AsyncIterable<LibraryRow<T>>;
    search(text: string, options?: {offset?: number; limit?: number}): Promise<LibraryRow<T>[]>;
    nearest(vector: ArrayLike<number>, limit?: number): Promise<{key: LibraryKey; value: T; score: number}[]>;
}
export interface LibraryStore<T> extends LibraryIndex<T> {
    add(value: T, key?: LibraryKey): Promise<LibraryKey>;
    put(value: T, key?: LibraryKey): Promise<LibraryKey>;
    delete(key: LibraryKey): Promise<void>;
    clear(): Promise<void>;
    index(name: string): LibraryIndex<T>;
    createIndex(name: string, keyPath: string, options?: {unique?: boolean; multiEntry?: boolean; dimensions?: number}): Promise<void>;
    deleteIndex(name: string): Promise<void>;
}
export interface LibraryTransaction {
    readonly store: LibraryStore<unknown> | undefined;
    readonly done: Promise<void>;
    abort(): void;
    objectStore<T = unknown>(name: string): LibraryStore<T>;
}
export interface LibraryUpgrade extends LibraryTransaction {
    createObjectStore<T = unknown>(name: string, options?: {keyPath?: string; autoIncrement?: boolean}): Promise<LibraryStore<T>>;
    deleteObjectStore(name: string): Promise<void>;
}
export interface Library {
    /** Latest validation issue on a saved working document. Committed edits remain available for repair. */
    readonly diagnostic?: string;
    get<T = unknown>(store: string, key: LibraryKey): Promise<T | undefined>;
    getKey(store: string, key: LibraryKey): Promise<LibraryKey | undefined>;
    getAll<T = unknown>(store: string, query?: LibraryRange, count?: number): Promise<T[]>;
    count(store: string, query?: LibraryRange): Promise<number>;
    add<T>(store: string, value: T, key?: LibraryKey): Promise<LibraryKey>;
    put<T>(store: string, value: T, key?: LibraryKey): Promise<LibraryKey>;
    delete(store: string, key: LibraryKey): Promise<void>;
    clear(store: string): Promise<void>;
    readonly version: number;
    readonly objectStoreNames: string[];
    transaction(stores: string | string[], mode?: "readonly" | "readwrite"): LibraryTransaction;
    close(): Promise<void>;
}

export type RipgrepBytes = Blob | Uint8Array | ArrayBuffer;
export type RipgrepRangeEdit<T> =
    | { find: T; replace?: T; all?: boolean; start?: never; end?: never; expect?: never }
    | { start: number; end: number; replace?: T; expect?: T; find?: never; all?: never };
export type RipgrepSource = {string:string;blob?:never;asset?:never;path?:never} |
    {blob:RipgrepBytes;string?:never;asset?:never;path?:never} |
    {asset:AssetURL;string?:never;blob?:never;path?:never} |
    {path:PathURL;string?:never;blob?:never;asset?:never};
export interface RipgrepMatch {
    start:number; end:number; line:number; column:number; match:string | Uint8Array;
    groups?: Array<string | Uint8Array | null>; namedGroups?:Record<string,string | Uint8Array | null>;
    before?:Array<string | Uint8Array>; after?:Array<string | Uint8Array>;
    path?:PathURL; store?:string; key?:LibraryKey; pointer?:string; version?:string;
}
export type RipgrepEdit<T> = (RipgrepRangeEdit<T> | {find:T; regex:true; replace?:T; all?:boolean; caseSensitive?:boolean}) &
    {path?:PathURL;store?:string;key?:LibraryKey;pointer?:string;version?:string};
export interface RipgrepReplaceOptions<T> { edits:readonly RipgrepEdit<T>[]; dryRun?:boolean;
    stores?:string[]; pointers?:string[]; version?:string; encoding?:string }
export interface Ripgrep {
    /** Search one source with optional pagination and context. */
    search(options: RipgrepSource & {pattern:string | RipgrepBytes; regex?:boolean; caseSensitive?:boolean;
        before?:number; after?:number; include?:string[]; exclude?:string[]; limit?:number; offset?:number;
        mode?:'matches' | 'files' | 'count'; stores?:string[]; pointers?:string[]; version?:string; encoding?:string}): Promise<{
            matches:RipgrepMatch[]; total:number; nextOffset?:number; files?:Array<{path?:PathURL;asset?:AssetURL;count:number}>; fileCount?:number}>;
    /** Apply validated edits against original offsets. File commits are atomic per file. */
    replace(options: {string:string;blob?:never;asset?:never;path?:never} & RipgrepReplaceOptions<string>): Promise<{value?:string;changes:number}>;
    replace<T extends RipgrepBytes>(options: {blob:T;string?:never;asset?:never;path?:never} & RipgrepReplaceOptions<RipgrepBytes>): Promise<{value?:T;changes:number}>;
    replace(options: ({asset:AssetURL;path?:never}|{path:PathURL;asset?:never}) &
        {string?:never;blob?:never} & RipgrepReplaceOptions<string | RipgrepBytes>): Promise<{value?:string | RipgrepBytes;changes:number}>;
}

export interface ExecutionInfo {
    readonly uuid: string;
    readonly execution: string;
    readonly kind: "host" | "plugin" | "agent";
    readonly name: string;
}
type PluginCheck = { handler?: string; event?: JsonObject; expectedResultJson?: string; expectedResult?: Json };
/** Host group only. The runtime checks group membership on every request. */
export interface ProtectedHostSkills {
    /**
     * @agentSkill plugin-dev
     * @harnessActions
     */
    readonly Development: {
        /** Run checks on the current project without publishing. */
        pluginDebug(input: PluginCheck): Promise<Json>;
        /** Sign and publish the verified project. */
        pluginPublish(input: PluginCheck): Promise<Json>;
        /** Verify the installed deployment. */
        pluginVerify(input: PluginCheck): Promise<Json>;
        /** Remove the current deployment. */
        pluginUninstall(): Promise<Json>;
        /** Render a project card using the active preview context. */
        openUiPreview(input: {
            id: string; handler?: string; event?: JsonObject; ensemble?: boolean; width?: number;
            dark?: boolean; screenshot?: boolean;
            viewport?: { x: number; y: number; width: number; height: number };
            steps?: { control: string; value?: string }[];
        }): Promise<Json>;
    };
    /**
     * @agentSkill subagents
     * @harnessActions
     */
    readonly Subagents: {
        /** Create a worker from an authorized template. */
        subagentSpawn(input: { template: string; name: string; message: string }): Promise<Json>;
        /** List the editor's workers. */
        subagentList(): Promise<Json>;
        /** Archive a worker. */
        subagentArchive(input: { id: string }): Promise<Json>;
        /** Resume a worker. */
        subagentResume(input: { id: string }): Promise<Json>;
    };
    /** @agentSkill search-full */
    readonly Research: {
        /** Request search results or a page. */
        request(input:
            | { operation: "fetch"; input: { url: string } }
            | { operation: "search"; input: { query: string; count: number; browserFallback: boolean } }
        ): Promise<JsonObject>;
        /** Fetch with the local browser. */
        local(input: { url: string }): Promise<JsonObject>;
        /** Normalize a page. */
        normalize(input: { url: string; document: JsonObject }): Promise<JsonObject>;
        /** Read the selected backend. */
        backend(): Promise<string>;
        /** Register a document. */
        register(input: { document: JsonObject; page: boolean }): Promise<JsonObject>;
        /** Register search results. */
        registerAll(input: { documents: JsonObject[] }): Promise<JsonObject[]>;
        /** Look up a cached document. */
        cached(input: { url: string } | { query: string }): Promise<JsonObject | null>;
        /** Keep selected results. */
        retain(input: { key: string; page: boolean; urls: string[] }): Promise<JsonObject>;
    };
    /** @agentSkill assets */
    readonly AssetView: {
        /** Present an authorized resource to the current Agent. */
        present(input: { url: AssetURL; resource?: AssetBody }): Promise<JsonObject>;
    };
    readonly Image: {
        /** Inspect an image. */
        metadata(url: AssetURL): Promise<Json>;
        /** Render an image preview. */
        preview(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
    };
    readonly Viewer: {
        /** Inspect a video. */
        videoMetadata(url: AssetURL): Promise<Json>;
        /** Extract a video frame. */
        decodeFrame(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
        /** Decode an audio sample. */
        decodeAudio(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
    };
}

export type CodeModeLibraryKind = "memory" | "history" | "research" | "catalog" | "manual" | "knowledge" | "world" | "facts" | "chats";
export interface ChatLibraryScope {
    chat?: string;
    history?: boolean;
    query?: string;
    before?: number;
    limit?: number;
}
export interface CodeModeSkillInfo {
    /** True when this active Skill exposes an RPC client through open(name). */
    callable?: boolean;
    name: string;
    displayName: string;
    description: string;
    url?: SkillURL;
    symbol?: string;
    documentation?: AssetURL;
    stateLibrary?: AssetURL;
    catalog?: AssetURL;
    cards?: readonly string[];
    important?: string;
    service?: ActionURL;
    instructions?: string;
    tools?: readonly JsonObject[];
}
export type WatchSource = AssetURL | HookUrl | AsyncIterable<unknown> | {key: string};

/** File capabilities in Agent Code Mode. The host checks the active Skills on every call. */
export interface CodeModeFiles {
    readonly Storage: {
        getContainer(kind: "session" | "workspace" | "pluginDraft" | "preset"): Promise<ContainerURL>;
        /** Only chats accepts a filter. Permissions are restricted to this Agent and the active room. */
        getLibrary(kind: CodeModeLibraryKind): Promise<AssetURL>;
        getLibrary(kind: "chats", scope: ChatLibraryScope): Promise<AssetURL>;
    };
    readonly ContainerFS: Omit<ContainerFS, "getFile"> & {
        getFile(root: ContainerURL, path: string, options?: { create?: boolean; mime?: string }): Promise<PathURL>;
    };
    readonly Assets: {
        open(url: AssetURL): Promise<{ name?: string; mimeType: string; length: number | null;
            body: globalThis.AsyncIterable<Uint8Array>; close(): Promise<void> }>;
        write(url: AssetURL, source: Blob | Uint8Array | ArrayBuffer | globalThis.AsyncIterable<Uint8Array>): Promise<void>;
    };
    readonly Text: Pick<MiniRPApi["Text"], "encode" | "decode">;
    readonly Hooks: Pick<MiniRPApi["Hooks"], "stateFlow" | "sharedFlow"> & {
        watch(source: WatchSource): Promise<{watching: boolean}>;
        unwatch(source: WatchSource): Promise<{watching: boolean}>;
    };
    readonly Harness: MiniRPApi["Harness"];
    readonly Library: MiniRPApi["Library"];
    readonly Ripgrep: MiniRPApi["Ripgrep"];
}

/** Shared Code Mode entry points. Activated native Skills add their own methods to this surface. */
export interface CodeModeApi extends CodeModeFiles {
    readonly Actions: Pick<MiniRPApi["Actions"], "stub">;
    readonly Skills: {
        /** All visible Skills. Pass name unchanged to activateSkill. Inactive entries contain summaries only. */
        list(): Promise<(CodeModeSkillInfo & { active: boolean })[]>;
        /** Skills available to the current execution, including required Skills. */
        listActive(): Promise<(CodeModeSkillInfo & { active: true })[]>;
        inspect(id: string): Promise<CodeModeSkillInfo>;
        open<T = Record<string, (input?: JsonObject) => Promise<Json>>>(id: string): Promise<ActionStub<T>>;
    };
    readonly OpenUI: {
        show(input: { skill: string; id: string }): Promise<{ shown: boolean; id: string }>;
        /** A successful screenshot may also grant a readable PNG AssetURL for this session. */
        preview(input: Parameters<ProtectedHostSkills["Development"]["openUiPreview"]>[0]):
            Promise<JsonObject & { assetUrl?: AssetURL }>;
    };
}

export interface MiniRPApi {
    readonly Harness: {
        /** Stable identifier of the current principal. */
        readonly selfUUID: string;
        /** Stable identifier of the immediate caller. */
        readonly callerUUID: string;
        /** Unique identifier for this execution. */
        readonly execution: string;
        /** Unique identifier for the direct upstream execution. */
        readonly callerExecution: string;
        /** Describe the direct caller without inheriting its permissions. */
        getCaller(): Promise<ExecutionInfo>;
        /** Describe the current or direct upstream execution. */
        getExecution(id?: string): Promise<ExecutionInfo>;
    };
    readonly Ripgrep: Ripgrep;
    readonly Skills: PluginSkills;
    readonly Storage: {
        /** Locate this signed plugin’s private files or the state Library in the selected scope. */
        getContainer(kind: "plugin", scope?: Scope): Promise<ContainerURL>;
        /** Locate the current Agent’s Linux workspace. Requires workspace.execute and an active workspace. */
        getContainer(kind: "workspace"): Promise<ContainerURL>;
        /** Open the declared state Library for this scope. Close the handle through ContainerFS. */
        getLibrary(kind: "state", scope: Scope): Promise<AssetURL>;
        /** Open a bounded, permission-filtered sessions page in the records store. */
        getLibrary(kind: "sessions", scope: Page & ReadTarget & {view: "presets" | "rooms" | "chats" | "room" | "chat" | "worldDate" | "session"; agent?: SessionAgent; id?: string; participant?: string; writeOnly?: boolean}): Promise<AssetURL>;
    };
    readonly Workspace: {
        /** Requires workspace.execute and an active Linux workspace selected by the host. */
        shell(input: ShellInput): Promise<ShellResult>;
    };
    readonly ContainerFS: ContainerFS;
    readonly Library: {
        /** Requires model permission. Send text to the user-selected embedding provider and return its vector.
         * @permission model
         */
        embed(text: string): Promise<number[]>;
        /** Open one SQLite file. Increase version to change stores and indexes in an atomic upgrade. */
        openDB(url: AssetURL, version?: number, options?: {upgrade?: (tx: LibraryUpgrade, oldVersion: number, version: number) => Promise<void>}): Promise<Library>;
    };
    readonly environment: Environment;
    readonly Assets: {
        /** Resolve an Asset declared in this package by its manifest id. */
        url(id: string): AssetURL;
        /** Replace the content of a writable Asset from bytes or a byte stream. */
        write(url: AssetURL, source: Blob | Uint8Array | ArrayBuffer | ReadableStream<Uint8Array>): Promise<void>;
        /** Grant a subset of held rights to the recipient. Requires ownership. */
        grant(url: AssetURL, recipient: string, access: readonly AssetRight[]): Promise<AssetURL>;
        /** Withdraw a previously issued grant using the owner handle. */
        revoke(url: AssetURL, grant: AssetURL): Promise<void>;
        /** Open authorized Assets, including URLs supplied as Agent RPC arguments for this invocation. */
        open(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
        /** Read an Asset into memory. Use open for large resources. */
        read(url: AssetURL, options?: JsonObject): Promise<AssetBytes>;
        /** Inspect content type, size and available change notifications. */
        describe(url: AssetURL): Promise<AssetMetadata>;
        /** Notifies subscribers of a change to a listenable dynamic Asset owned by this plugin. */
        notifyChanged(url: AssetURL): Promise<Accepted & { subscribers: number }>;
    };
    readonly Text: {
        /** Encode text as bytes using the specified encoding. */
        encode(text: string, options?: { encoding?: TextEncoding }): Promise<Uint8Array>;
        /** Decode bytes to text using the specified encoding. */
        decode(bytes: Uint8Array, options?: { encoding?: TextEncoding }): Promise<string>;
        /** Read text regardless of MIME. Detect the encoding unless explicitly supplied. */
        read(url: AssetURL, options?: { encoding?: TextEncoding; offset?: number; length?: number }): Promise<TextPage>;
    };
    readonly FFmpeg: {
        /** Run host FFmpeg. List authorized inputs in readAssets and destinations in writeAssets. */
        run(command: NativeCommand): Promise<CommandResult>;
    };
    readonly FFprobe: {
        /** Inspect media with host ffprobe. Include the input URL in readAssets. */
        run(command: NativeCommand): Promise<CommandResult>;
    };
    readonly Curl: {
        /** Requires http and one declared origin. Use Secrets for authenticated requests. */
        run(command: NativeCommand): Promise<CommandResult>;
    };
    readonly Pdf: {
        /** Read PDF document metadata from an authorized Asset. */
        metadata(url: AssetURL): Promise<JsonObject>;
        /** Render one page at the requested viewport. */
        renderPage(url: AssetURL, options?: { page?: number; viewport?: ImageViewport }): Promise<RenderedImage>;
        /** Create a single-page PDF from an image Asset. */
        createPage(url: AssetURL): Promise<AssetBody>;
    };
    readonly Hooks: {
        /** Open the write-only fields of a Skill service owned by this plugin. */
        source<T>(service: ActionURL): StateSources<T>;
        /** Replay the latest value, conflate equal updates and skip superseded states. */
        stateFlow<T>(field: AsyncIterable<T>): StateFlow<T>;
        /** Collect only new emissions with an independent bounded buffer. */
        sharedFlow<T>(field: AsyncIterable<T>): SharedFlow<T>;
    };
    readonly Actions: {
        /** Bind a Skill service URL to Promise methods and readonly event sources. Each invocation checks the caller and contract. */
        stub<T = Record<string, (input?: JsonObject) => Promise<Json>>>(url: ActionURL): ActionStub<T>;
        /** Return short text inline or store large output as an Asset for the Agent. */
        publishOutput(args: { text: string; name?: string; mime?: string }): Promise<
            { output: string } | { assetUrl: AssetURL; size: number; instruction: string }
        >;
    };
    readonly Attachments: {
        /** Open the attachment supplied to the current invocation by id. */
        open(args: { id: string }): Promise<AssetBody>;
    };
    readonly Picker: {
        /** Ask the user to select images or videos with the system picker. */
        media(args?: { type?: "image" | "video" | "both" }): Promise<{ files: SelectedFile[] }>;
        /** Ask the user to choose files matching the requested MIME types. */
        file(args?: { mimeTypes?: string[] }): Promise<{ files: SelectedFile[] }>;
    };
    readonly Secrets: {
        /** Check whether the credential has been configured and authorized without retrieving it. */
        status(args: { id: string }): Promise<{ configured: boolean; authorized: boolean }>;
        /** Start OAuth device authorization. Show the returned verification URI and user code to the user. */
        authorize(args: { id: string }): Promise<{ verificationUri: string; userCode: string; interval: number; expiresIn: number }>;
        /** Check device authorization after the indicated polling interval. */
        poll(args: { id: string }): Promise<{ authorized: boolean; interval?: number }>;
        /** Renew authorization using the host-held refresh token. */
        refresh(args: { id: string }): Promise<{ authorized: true }>;
        /** Send a request to the configured endpoint with credentials attached by the host. */
        request(args: { id: string; body?: string }): Promise<{ status: number; body: string }>;
        /** Revoke authorization and clear stored credentials. */
        revoke(args: { id: string }): Promise<void>;
    };
    readonly Sessions: {
        /** Read the model context budget for this invocation.
         * @permission harness.read
         */
        getSessionInfo(): Promise<{
            model: string;
            provider: string;
            contextWindow: number;
            usedTokens: number;
            remainingTokens: number;
        } | null>;
        /** Queue creation of a chat in the selected preset.
         * @permission harness.write
         */
        createChat(args?: { preset?: UUID }): Promise<Queued>;
        /** Queue creation of a room in the selected preset.
         * @permission harness.write
         */
        createRoom(args?: { preset?: UUID }): Promise<Queued>;
        /** Queue creation of a named preset.
         * @permission harness.write
         */
        createPreset(args?: { name?: string }): Promise<Queued>;
        /** Submit a message to the selected chat and Agent.
         * @permission harness.write
         */
        send(args: ChatTarget & {
            text?: string;
            stage?: boolean;
            role?: "user" | "system";
            attachments?: Array<SelectedFile & { type?: string }>;
        }): Promise<Queued>;
        /** Steer an active room through its durable inbox. Preset sessions must already be generating.
         * @permission harness.write
         */
        steer(args: ChatTarget & { text: string; system?: boolean }): Promise<Accepted>;
        /** Insert a system message into a conversation.
         * @permission harness.write
         */
        insertSystemMessage(args: ChatTarget & { text: string; participant?: string }): Promise<Accepted | Queued>;
        /** Ask the title model to name a chat.
         * @permission harness.write
         */
        generateTitle(args?: ReadTarget): Promise<Queued>;
        /** Branch from the selected conversation block.
         * @permission harness.write
         */
        branchChat(args: ReadTarget & { block: string }): Promise<Queued>;
        /** Create a temporary model session. Close it when finished.
         * @permission harness.write
         */
        createTemporarySession(args?: Record<string, never>): Promise<{ id: string }>;
        /** Run a turn in a temporary model session.
         * @permission harness.write
         */
        runTemporary(args: { id: string; text: string; system?: string }): Promise<{ text: string }>;
        /** Release the selected temporary session.
         * @permission harness.write
         */
        closeTemporary(args: { id: string }): Promise<{ closed: true }>;
        /** Generate a one-off response with the configured model.
         * @permission model
         */
        generate(args: { text: string; system?: string }): Promise<{ text: string }>;
    };
}

export interface PluginEvent {
    readonly name: string;
    readonly [key: string]: unknown;
}
export interface StateChangedEvent extends PluginEvent, StructuredState {
    readonly name: "state.changed";
    readonly previous: JsonObject;
}
export interface ActionEvent extends PluginEvent {
    readonly name: "actions.invoke" | "actions.publish";
    readonly url: HookUrl | EventUrl;
    /** The publishing plugin package name. */
    readonly sender: string | null;
    readonly agent?: string;
    readonly assets: Readonly<Record<string, AssetURL>>;
}
export interface AssetRequest extends PluginEvent {
    readonly name: "asset.requested";
    readonly url: AssetURL;
    readonly request: JsonObject;
    readonly sender: string | null;
    readonly attachment?: SelectedFile;
}
export interface AssetChangedEvent extends PluginEvent {
    readonly name: "asset.changed";
    readonly url: AssetURL;
    readonly source: EventUrl;
    readonly sender: string;
    readonly reason: "write" | "invalidate";
    readonly size?: number;
    readonly assets: Readonly<{ asset: AssetURL }>;
}
export interface AttachmentEvent extends PluginEvent {
    readonly name: "attachment.process";
    readonly attachment: SelectedFile & { plugin: string; type: string };
}
export type Handler<E extends PluginEvent = PluginEvent, R = Json | void> = (event: E, api: MiniRPApi) => R | Promise<R>;

/** @deprecated Use MiniRPApi. */
export type MinichatApi = MiniRPApi;
export type AssetHandler = Handler<AssetRequest, Uint8Array | ReadableStream<Uint8Array>>;
export type ActionHandler = Handler<ActionEvent>;
export type AttachmentHandler = Handler<AttachmentEvent, { text: string }>;

export function defineHandlers<const T extends Record<string, (event: never, api: MiniRPApi) => unknown>>(handlers: T): T;
/** Resolve a runtime message and substitute one-based placeholders such as {1}. */
export function defineI18n(options: RuntimeI18n): Translate;
export function getLocale(api: Pick<MiniRPApi, "environment">, fallback?: string): string;
export function localePointer(...segments: [string | number, ...(string | number)[]]): ManifestTextPointer;
export function hookUrl(packageName: string, id: string): HookUrl;
export function eventUrl(packageName: string, id: string): EventUrl;
export function assetUrl(packageName: string, id: string): AssetURL;
export function workspaceId(value: unknown): UUID;

declare global {
    var services: Record<string, Record<string, (args: never, api: MiniRPApi) => Promise<unknown>>>;
    var handlers: Record<string, (event: never, api: MiniRPApi) => unknown>;
}
