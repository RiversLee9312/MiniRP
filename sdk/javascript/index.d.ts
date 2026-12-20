/// <reference lib="esnext.disposable" />
export type Json = null | boolean | number | string | Json[] | { [name: string]: Json };
export type JsonObject = { [name: string]: Json };
export type URLType = "asset" | "container" | "path" | "skill" | "action" | "hook" | "web";
export type TypedURL<T extends URLType> = Readonly<{ type: T; href: string }>;
export type WebURL = TypedURL<"web">;
export type EmbedMedia = "text" | "image" | "video" | "audio";
export interface AssetChange {
    readonly url: TypedURL<"asset">;
    readonly source: TypedURL<"hook">;
    readonly revision: string;
    readonly reason: string;
    readonly size?: number;
}
export function parseURL<T extends URLType, H extends string>(text: H, expectedType: T):
    T extends "web" ? TypedURL<T> : TypedURL<T> & { readonly href: H };
export type PluginUrlScheme = "minirp" | "minichat";
export type ActionURL = TypedURL<"action">;
/** A read-only Hook field on a service Stub. current() reads the latest value and returns undefined before the first emission.
 * next() waits for a future emission. Both operations can reject if access is revoked or the invocation ends.
 */
export interface HookField<T> {
    /** Read the last emitted value, if any. */
    current(): Promise<T | undefined>;
    /** Wait for the next emission after this call. */
    next(): Promise<T>;
}
export interface StateSource<T> {
    /** Publish a value to this plugin's Hook field. The host checks ownership and delivery permissions. */
    emit(value: T): Promise<void>
}
export type StateSources<T> = {
    readonly [K in keyof T as T[K] extends HookField<unknown> ? K : never]:
        T[K] extends HookField<infer S> ? StateSource<S> : never
};
/** Collect future Hook emissions, including duplicates. Break the loop to stop collecting. */
export interface SharedFlow<T> { [Symbol.asyncIterator](): AsyncIterableIterator<T> }
/** Replay the current value when available, then collect conflated changes. */
export interface StateFlow<T> extends SharedFlow<T> {
    /** Read the latest value without starting a collector. */
    current(): Promise<T | undefined>
}
type VariantKeys<T> = T extends unknown ? keyof T : never;
/** Object variants are closed. A single call cannot supply selectors from another branch. */
export type ActionVariant<T, All = T> = [Json] extends [T] ? T : T extends Blob | Uint8Array | ArrayBuffer ? T :
    T extends readonly unknown[] ? { [I in keyof T]: ActionVariant<T[I]> } :
    T extends object ? string extends keyof T ? T : { [K in keyof T]: ActionVariant<T[K]> } &
        { [K in Exclude<VariantKeys<All>, keyof T>]?: never } : T;
type StubResult<T> = T extends Promise<infer R> ? Promise<ActionVariant<R>> :
    T extends StateFlow<infer R> ? StateFlow<ActionVariant<R>> :
    T extends SharedFlow<infer R> ? T extends AsyncIterableIterator<R> ? T : SharedFlow<ActionVariant<R>> : T;
type StubMember<T> = T extends (...args: infer P) => infer R
    ? ((...args: P) => R) extends T
        ? (...args: { [I in keyof P]: ActionVariant<P[I]> }) => StubResult<R>
        : T // Preserve overloads and generic call signatures.
    : T;
export type ActionStub<T> = { readonly [M in keyof T]: StubMember<T[M]> };
export type HookURL = TypedURL<"hook">;
export type HookUrl = HookURL;
export type LocalHandlerBinding = Readonly<{ handler: string }>;
export type WorkspaceCommandUpdate = { request: UUID; status: "queued" | "running" | "completed" | "failed" | "cancelled" | "interrupted" };
export type SubagentRunUpdate = {
    id: string; run: string; name: string;
    status: "running" | "finished" | "failed" | "interrupted" | "cancelled" | "archived";
    result: string;
};
export type EventUrl = HookUrl;
export type AssetURL = TypedURL<"asset">;
/** Created by the host when a file is shared with an Agent. Use the URL supplied by the host. */
export type WorkspaceAssetURL = AssetURL & { readonly href: `minirp://assets/minirp.attachments/${string}` };
export type AssetToolResult = AssetURL | readonly AssetURL[];
export type LibraryAgent = SessionAgent | "copilot" | "plugin" | "model-help" | "media-description" | "plugin-generation";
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
} & ({ type: "file"; path: string } | { type: "dynamic"; handler: LocalHandlerBinding })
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
export type SkillURL = TypedURL<"skill">;
type HostSkillURL<K extends string> = SkillURL & { readonly href: `minirp://skills/minirp.api/${K}` };
type Visibility = "private" | "protected" | "public";
type PluginCaller = Visibility | "*" | "same-signer" | {packageName: string; signer: string};
type Callers<T> = readonly [T, ...T[]];
/** Visibility further limits the explicit caller lists. At least one nonempty list is required. */
export type SkillAccess = { visibility?: Visibility } & (
    { agents: Callers<LibraryAgent>; plugins?: Callers<PluginCaller> } |
    { plugins: Callers<PluginCaller>; agents?: Callers<LibraryAgent> }
);
export interface SkillSummary {
    name: string;
    title?: string;
    description: string;
    important?: string;
    documentation: AssetURL;
    service?: ActionURL;
}
export type SkillDeclaration = SkillSummary & {
    access: SkillAccess;
    service: ActionURL;
    display?: Record<string, {title?: string; presentation?: SkillToolPresentationDeclaration}>;
    assetResults?: readonly string[];
    cards?: readonly string[];
    stateEntries?: readonly string[];
};
export interface AvailableSkill extends SkillSummary { url: SkillURL }
export interface ActionInfo {
    readonly name: string;
    readonly description: string;
    readonly kind: "sync" | "promise" | "stream";
    readonly flow?: "state" | "shared";
    readonly source?: "registered" | "execution";
    /** The RPC input record, including required fields and variant schemas. */
    readonly argTypes?: Readonly<JsonObject>;
    readonly resultType?: Readonly<JsonObject>;
    readonly signature?: string;
}
export interface HookInfo {
    readonly name: string;
    readonly description: string;
    readonly stateType?: Readonly<JsonObject>;
    readonly url?: HookUrl;
}
export interface SkillInfo extends AvailableSkill {
    readonly actions: Readonly<Record<string, ActionInfo>>;
    readonly hooks: Readonly<Record<string, HookInfo>>;
    readonly properties?: Readonly<Record<string, { name: string; description: string; signature: string }>>;
    readonly stateLibrary?: AssetURL;
    readonly catalog?: AssetURL;
    readonly cards?: readonly string[];
    /** SDK types referenced by signatures that use JavaScript handles or streams. */
    readonly types?: Readonly<Record<string, string>>;
}
type HostSkillMap = Required<Omit<MiniRPApi, "environment">> & ProtectedHostSkills;
export interface PluginSkills {
    /** List Skills visible in this preset, with their URLs and documentation references.
     * Visibility can change with the preset or permissions.
     */
    list(): Promise<readonly AvailableSkill[]>;
    /** List Skills currently available to this plugin invocation. */
    listActive(): Promise<readonly AvailableSkill[]>;
    /** Reflect the members currently available to this caller. Rejects for an unavailable Skill. */
    inspect(url: SkillURL | Capitalize<string>): Promise<SkillInfo>;
    /** Resolve a visible Skill URL to its bound API. The host checks access again on each call.
     * Await methods as Promises and consume Hook fields with stateFlow or sharedFlow.
     */
    open<K extends keyof HostSkillMap>(target: K | HostSkillURL<K>): Promise<HostSkillMap[K]>;
    open<T = Record<string, (input?: JsonObject) => Promise<Json>>>(url: SkillURL | Capitalize<string>): Promise<ActionStub<T>>;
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
    readonly agent?: SessionAgent | null;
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

export interface Queued { queued: true; request: UUID }
export interface Accepted { accepted: true }
export interface AssetBody extends AsyncDisposable {
    readonly name?: string | null;
    readonly mimeType: string;
    readonly length: number | null;
    readonly body: ReadableStream<Uint8Array>;
    close(): Promise<void>;
}
export interface AssetWriter extends WritableStream<Uint8Array>, AsyncDisposable {}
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
}
export interface ShellResult {
    exitCode?: number;
    output?: string;
    outputTruncated?: boolean;
    outputBytes?: number;
    status?: string;
    id?: UUID;
    assetUrl?: AssetURL;
    error?: string;
    timedOut?: boolean;
    size?: number;
    instruction?: string;
}
export interface ShellJob {
    id: UUID;
    output: AssetURL;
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

export type ContainerURL = TypedURL<"container">;
export type PathURL = TypedURL<"path">;
export type AssetRight = "read" | "write" | "ownership";
export interface ContainerFS {
    /** Resolve a file relative to the container root. Set create to create a missing file.
     * Returns a PathURL for stat, open or rename. Invalid paths and denied access reject.
     */
    getFile(root: ContainerURL, path: string, options?: { create?: boolean }): Promise<PathURL>;
    /** Resolve a directory relative to the container root. Set create to create it if missing.
     * Returns a PathURL that can be passed to stat or used in file operations.
     */
    getDirectory(root: ContainerURL, path: string, options?: { create?: boolean }): Promise<PathURL>;
    /** List immediate children of the selected directory. Omit path to list the container root.
     * Each entry includes its PathURL, name and file/directory kind.
     */
    entries(root: ContainerURL, path?: string): Promise<{url: PathURL; name: string; kind: "file" | "directory"}[]>;
    /** Inspect a file or directory without opening its contents. Returns its path, size and kind. */
    stat(file: PathURL): Promise<{path: string; size: number; kind: "file" | "directory"}>;
    /** Move an entry to a path relative to the same container root. Existing locks or conflicting paths can reject the move. */
    move(file: PathURL, path: string): Promise<void>;
    /** Rename an entry within its current parent directory. newName is a single name, without path separators. */
    rename(file: PathURL, newName: string): Promise<void>;
    /** Remove an entry from its container. Requires write access and can fail while the entry is open. */
    remove(file: PathURL): Promise<void>;
    /** Open a file as a scoped Asset handle. Access defaults to read.
     * Use Assets for bytes or Library for transactions. Requested rights must be authorized.
     */
    open(file: PathURL, access?: readonly AssetRight[]): Promise<AssetURL>;
    /** Release the handle after closing readers and Library connections. */
    close(url: AssetURL): Promise<void>;
}

export type LibraryKey = string | number | TypedURL<URLType> | readonly LibraryKey[];
export type LibraryRange = LibraryKey | {only?: LibraryKey; lower?: LibraryKey; upper?: LibraryKey; lowerOpen?: boolean; upperOpen?: boolean};
export interface LibraryRow<T> { key: LibraryKey; primaryKey: LibraryKey; value: T }
export interface LibraryChange {
    readonly url: TypedURL<"asset">;
    readonly revision: string;
    readonly kind: "records" | "schema" | "invalidate";
    readonly stores?: readonly string[];
}
export interface LibraryStoreRead<T> extends LibraryIndex<T> {
    readonly indexNames: readonly string[];
    index(name: string): LibraryIndex<T>;
}
export interface LibraryStoreWrite<T> extends LibraryStoreRead<T> {
    add(value: T, key?: LibraryKey): Promise<LibraryKey>;
    put(value: T, key?: LibraryKey): Promise<LibraryKey>;
    delete(key: LibraryKey): Promise<void>;
    clear(): Promise<void>;
}
export interface LibraryRead extends AsyncDisposable {
    readonly version: number;
    readonly objectStoreNames: readonly string[];
    readonly diagnostic?: string;
    store<T = unknown>(name: string): LibraryStoreRead<T>;
    get<T = unknown>(store: string, key: LibraryKey): Promise<T | undefined>;
    getKey(store: string, key: LibraryKey): Promise<LibraryKey | undefined>;
    getAll<T = unknown>(store: string, query?: LibraryRange, count?: number): Promise<T[]>;
    count(store: string, query?: LibraryRange): Promise<number>;
    finish(): Promise<void>;
}
export interface LibrarySchemaModification {
    createStore<T = unknown>(name: string, options?: {keyPath?: string; autoIncrement?: boolean}): Promise<LibraryStoreWrite<T>>;
    deleteStore(name: string): Promise<void>;
    createIndex(store: string, name: string, keyPath: string, options?: {unique?: boolean; multiEntry?: boolean; dimensions?: number}): Promise<void>;
    deleteIndex(store: string, name: string): Promise<void>;
}
export interface LibraryModification extends LibraryRead {
    store<T = unknown>(name: string): LibraryStoreWrite<T>;
    add<T>(store: string, value: T, key?: LibraryKey): Promise<LibraryKey>;
    put<T>(store: string, value: T, key?: LibraryKey): Promise<LibraryKey>;
    delete(store: string, key: LibraryKey): Promise<void>;
    clear(store: string): Promise<void>;
    upgrade(version: number): Promise<LibrarySchemaModification>;
}
export interface LibraryIndex<T> {
    /** Read the first matching record by primary or index key. Missing keys return undefined. */
    get(key: LibraryKey): Promise<T | undefined>;
    /** Resolve a matching primary key without reading the record. */
    getKey(key: LibraryKey): Promise<LibraryKey | undefined>;
    /** Count records in the optional key range. */
    count(query?: LibraryRange): Promise<number>;
    /** Read matching records. count limits the number returned. */
    getAll(query?: LibraryRange, count?: number): Promise<T[]>;
    /** Iterate matching rows in key order. Break to release the cursor. */
    openCursor(query?: LibraryRange, direction?: "next" | "prev"): globalThis.AsyncIterable<LibraryRow<T>>;
    /** Iterate matching rows in key order, retaining primary keys for indexed results. */
    iterate(query?: LibraryRange, direction?: "next" | "prev"): globalThis.AsyncIterable<LibraryRow<T>>;
    /** Search the store's full-text index. Use offset and limit to page results. */
    search(text: string, options?: {offset?: number; limit?: number}): Promise<LibraryRow<T>[]>;
    /** Find up to limit nearest vectors in a vector-indexed store. */
    nearest(vector: ArrayLike<number>, limit?: number): Promise<{key: LibraryKey; value: T; score: number}[]>;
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
    /** Search exactly one string, blob, AssetURL or PathURL. Set regex for a regular expression
     * and caseSensitive to control matching. before and after add context. Directory paths
     * are searched recursively, with include/exclude filters. Use limit and offset with
     * nextOffset to page results. mode selects matches, files or counts.
     * Libraries are searched as authorized records; restrict stores and JSON pointers as needed.
     * Match offsets are UTF-16 for text and byte offsets for binary input.
     */
    search(options: RipgrepSource & {pattern:string | RipgrepBytes; regex?:boolean; caseSensitive?:boolean;
        before?:number; after?:number; include?:string[]; exclude?:string[]; limit?:number; offset?:number;
        mode?:'matches' | 'files' | 'count'; stores?:string[]; pointers?:string[]; version?:string; encoding?:string}): Promise<{
            matches:RipgrepMatch[]; total:number; nextOffset?:number; files?:Array<{path?:PathURL;asset?:AssetURL;count:number}>; fileCount?:number}>;
    /** Apply edits to the original input. A find must match once unless all is true.
     * Range edits use start-inclusive, end-exclusive offsets and can check expect.
     * Overlaps, mismatches and stale versions reject the batch. Use dryRun to validate
     * without writing. Strings and blobs return a new value; authorized files and Library
     * records are updated in place. File commits are atomic per file.
     */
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
type PluginCheck = { handler?: HookURL; event?: JsonObject; expectedResultJson?: string; expectedResult?: Json };
/** Host group only. The runtime checks group membership on every request. */
export interface ProtectedHostSkills {
    /**
     * @agentSkill plugin-dev
     * @harnessActions
     */
    readonly Development: {
        /** Run checks on the current project without publishing. Supply a handler and event
         * to test a specific invocation, or expectedResult to compare its output.
         */
        pluginDebug(input: PluginCheck): Promise<Json>;
        /** Sign and publish the verified project. Inspect the returned diagnostics before retrying. */
        pluginPublish(input: PluginCheck): Promise<Json>;
        /** Verify the installed deployment using the supplied test event. Returns the check result. */
        pluginVerify(input: PluginCheck): Promise<Json>;
        /** Remove the current deployment. The project draft remains available for repair. */
        pluginUninstall(): Promise<Json>;
        /** Render a project card using the active preview context. Supply its ID and optional
         * viewport, theme and interaction steps. A requested screenshot may return an AssetURL.
         */
        openUiPreview(input: {
            id: string; handler?: HookURL; event?: JsonObject; ensemble?: boolean; width?: number;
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
        /** Start a worker from an authorized template. The receipt includes the ID of its run. */
        subagentSpawn(input: { template: AssetURL; name: string; message: string }): Promise<{
            id: string; run: string; name: string; status: string; task: string;
            template: AssetURL; role: string; templateName: string;
        }>;
        /** List the current preset's workers and their latest statuses. */
        subagentList(): Promise<Json>;
        /** Archive a worker by ID. An active run is cancelled before the result is returned. */
        subagentArchive(input: { id: string }): Promise<Json>;
        /** Restore an archived worker by ID so it can be used again. */
        subagentResume(input: { id: string }): Promise<Json>;
    };
    /** @agentSkill search-full */
    readonly Research: {
        /** Request a search with query, count and browserFallback, or fetch a page by URL.
         * The active research context controls access. Returns the resulting document data.
         */
        request(input:
            | { operation: "fetch"; input: { url: WebURL } }
            | { operation: "search"; input: { query: string; count: number; browserFallback: boolean } }
        ): Promise<JsonObject>;
        /** Fetch a URL with the local browser and return the page document. */
        local(input: { url: WebURL }): Promise<JsonObject>;
        /** Normalize a page document for the supplied URL. Returns the normalized document. */
        normalize(input: { url: WebURL; document: JsonObject }): Promise<JsonObject>;
        /** Read the selected research backend name. */
        backend(): Promise<string>;
        /** Register a document in the current research context. Set page for page content. */
        register(input: { document: JsonObject; page: boolean }): Promise<JsonObject>;
        /** Register the supplied search documents in order and return their references. */
        registerAll(input: { documents: JsonObject[] }): Promise<JsonObject[]>;
        /** Look up a cached page by URL or search by query. Returns null when unavailable. */
        cached(input: { url: WebURL } | { query: string }): Promise<JsonObject | null>;
        /** Keep the selected URLs under the supplied key. Set page for a page entry. */
        retain(input: { page: WebURL; asset: AssetURL } | { query: string; urls: AssetURL[] }): Promise<JsonObject>;
    };
    /** @agentSkill assets */
    readonly AssetView: {
        /** Present an authorized resource to the current Agent. Supply an AssetURL or a
         * codec-produced resource from this invocation. Returns presentation metadata.
         */
        present(input: { url: AssetURL; resource?: AssetBody }): Promise<JsonObject>;
    };
    readonly Image: {
        /** Inspect an authorized image URL and return its metadata. */
        metadata(url: AssetURL): Promise<Json>;
        /** Render an image preview from an authorized URL. Read or cancel the returned byte stream. */
        preview(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
    };
    readonly Viewer: {
        /** Inspect an authorized video URL and return its metadata. */
        videoMetadata(url: AssetURL): Promise<Json>;
        /** Extract a video frame from an authorized URL using the supplied options.
         * Read or cancel the returned image stream.
         */
        decodeFrame(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
        /** Decode an audio sample from an authorized video URL using the supplied options.
         * Read or cancel the returned audio stream.
         */
        decodeAudio(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
    };
}

export type CodeModeLibraryKind = "memory" | "history" | "research" | "catalog" | "manual" | "knowledge" | "world" | "facts" | "chats";
export interface LibraryAvailability {
    kind: CodeModeLibraryKind | "state" | "sessions";
    title: string;
    modes: readonly ("read" | "transform" | "watch")[];
}
export interface LibraryDirectory {
    libraries: (LibraryAvailability & {scope?: Scope | JsonObject})[];
    queries: (LibraryAvailability & {scopeSchema: JsonObject})[];
}
export type ChatLibraryScope = { view: "directory" } | { view: "manage" } |
    ({ view: "history"; query?: string; before?: number; limit?: number } &
        ({ chat: string; current?: never } | { chat?: never; current: true }));
export interface CodeModeSkillSummary {
    name: string;
    url: SkillURL;
    displayName: string;
    description: string;
    /** Present when this active Skill exposes a client through open(url). */
    callable?: boolean;
    documentation?: AssetURL;
    important?: string;
    service?: ActionURL;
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
    listLibraries(): Promise<LibraryDirectory>;
    /** Locate an authorized session, workspace, draft or preset container. Unavailable at a read-only checkpoint. */
    getContainer?(kind: "session" | "workspace" | "pluginDraft" | "preset"): Promise<ContainerURL>;
    /** Open an available Library by kind. Use listLibraries to discover permissions. */
    getLibrary(kind: CodeModeLibraryKind): Promise<AssetURL>;
    /** Open a scoped chats Library. */
    getLibrary(kind: "chats", scope: ChatLibraryScope): Promise<AssetURL>;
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
export interface AgentActions {
    /** Bind the active authorized Skill service. */
    stub<K extends keyof GeneratedAgentServices>(url: ActionURL & { readonly href: K }): NonNullable<GeneratedAgentServices[K]>;
    /** Bind a Skill service with an explicitly declared contract. Calls recheck authorization. */
    stub<T = Record<string, (input?: JsonObject) => Promise<Json>>>(url: ActionURL): ActionStub<T>;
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
    open<T = Record<string, (input?: JsonObject) => Promise<Json>>>(id: SkillURL | Capitalize<string>): Promise<ActionStub<T>>;
}
interface AgentClientContracts {
    Storage: AgentStorage;
    ContainerFS: AgentContainerOverrides;
    Assets: AgentAssetIO;
    Actions: AgentActions;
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
type BaseAgentSkill = "Assets" | "Library" | "Skills" | "CodeMode" | "Subagents" | "SearchFull" | "PluginDev" | "WorldState" | "PresetEditing";
export type AgentSkillURL<K extends string> = SkillURL & { readonly href: `minirp://skills/${K extends BaseAgentSkill ? "minirp.base" : "minirp.api"}/${K}` };
/** Capabilities are projected according to role, activation, and the current execution. */
export interface CodeModeSkillMap extends CodeModeFiles, Omit<GeneratedAgentSkills, "Assets"> {
    readonly Skills: AgentSkills;
    readonly Actions: AgentActions;
    readonly CodeMode?: object;
    readonly WorldState?: object;
    readonly PresetEditing?: object;
}
export interface CodeModeApi extends CodeModeSkillMap {}
/** A checkpoint exposes discovery and read-only session history and local text operations. */
export interface CheckpointCodeModeApi extends Pick<CodeModeFiles, "Text" | "Hooks" | "Harness"> {
    readonly Storage: Omit<AgentStorage, "getContainer">;
    readonly Library: Pick<MiniRPApi["Library"], "read">;
    readonly Ripgrep: CheckpointRipgrep;
    readonly Actions: AgentActions;
    readonly Skills: AgentSkills<Omit<CheckpointCodeModeApi, "Skills">>;
}
export type CodeModeCommunications = NonNullable<GeneratedAgentSkills["Communications"]>;
export type InboxFlowSubscription = Awaited<ReturnType<NonNullable<CodeModeCommunications["inboxStatus"]>>>["subscriptions"][number];
export type OutboxCall = Awaited<ReturnType<NonNullable<CodeModeCommunications["outboxStatus"]>>>[number];

export type ChatAgentLifecycleRequest = {
    request: UUID;
    participant: string;
    accepted: boolean;
    lifecycle: "starting" | "stopping" | "enabled" | "disabled";
    requested: "enabled" | "disabled";
    status: "pending" | "deferred" | "completed" | "failed" | "cancelled";
    error?: string;
};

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
        /** Host-owned cancellation signal for this execution. */
        readonly signal: AbortSignal;
        /** Describe the direct caller's UUID, execution, kind and name. Caller permissions are never inherited. */
        getCaller(): Promise<ExecutionInfo>;
        /** Describe the current or direct upstream execution. Omit id for the current execution.
         * Other execution IDs are rejected.
         */
        getExecution(id?: string): Promise<ExecutionInfo>;
    };
    readonly Ripgrep: Ripgrep;
    readonly Skills: PluginSkills;
    readonly Storage: {
        /** List available Library references and the parameters for authorized Library queries. */
        listLibraries(): Promise<LibraryDirectory>;
        /** Locate this signed plugin's private container or the workspace. A plugin scope
         * selects session, chat, room or preset storage. The workspace requires workspace.execute
         * and an active Linux workspace. Returns a ContainerURL.
         */
        getContainer(kind: "plugin", scope?: Scope): Promise<ContainerURL>;
        /** Locate the current Agent’s Linux workspace. Requires workspace.execute and an active workspace. */
        getContainer(kind: "workspace"): Promise<ContainerURL>;
        /** Open the declared state Library or a permission-filtered sessions view. For state,
         * supply a scope. For sessions, select a view and optional target and paging bounds.
         * Use the returned AssetURL with Library.read or Library.transform. Release any separately opened file handle with ContainerFS.
         */
        getLibrary(kind: "state", scope: Scope): Promise<AssetURL>;
        /** Open a bounded, permission-filtered sessions page in the records store.
         * Select the view and target; writeOnly permits authorized single-record edits without reading.
         */
        getLibrary(kind: "sessions", scope: Page & ReadTarget & {view: "presets" | "rooms" | "chats" | "room" | "chat" | "worldDate" | "session"; agent?: SessionAgent; id?: string; participant?: string; writeOnly?: boolean}): Promise<AssetURL>;
    };
    /** @nativeContract */
    readonly Workspace?: {
        /** Run a Bash command in the current Agent's Linux workspace. Requires workspace.execute.
         * seconds and memoryMiB limit the command; output may be truncated.
         */
        shell(input: ShellInput): Promise<ShellResult>;
        /** Start a background job that can outlive the current execution. */
        startShell?(input: ShellInput): Promise<ShellJob>;
        /** Wait for the saved result. Cancelling the wait leaves the job running. */
        waitShell?(input: {id: UUID}): Promise<ShellResult>;
        /** Observe the current state through completion. Each iterator ends after the terminal result. */
        watchShell?(input: {id: UUID}): AsyncIterable<ShellResult>;
        /** Request cancellation of a running job you own. */
        cancelShell?(input: {id: UUID}): Promise<{requested: boolean}>;
    };
    readonly ContainerFS: ContainerFS;
    readonly Library: {
        /** Read authorized records in this Execution. Prefer await using to release the scope. */
        read(url: AssetURL): Promise<LibraryRead>;
        /** Edit an authorized Library. Prefer await using to finish automatically. Successful operations commit when the scope finishes. */
        transform(url: AssetURL): Promise<LibraryModification>;
        /** Collect committed change notifications for a Library whose provider supports observation. */
        watch(url: TypedURL<"asset">): SharedFlow<LibraryChange>;
        /** Requires model permission. Send text to the user-selected embedding provider and return its vector.
         * @permission model
         */
        embed?(text: string): Promise<number[]>;
        /** Embed the bytes of an authorized Asset using the selected provider's declared modality support.
         * @permission model
         */
        embed?(asset: TypedURL<"asset">, modality: EmbedMedia): Promise<number[]>;
    };
    readonly environment: Environment;
    readonly Assets: {
        /** Collect new changes for this authorized Asset through its declared change Hook. */
        watch(url: TypedURL<"asset">): SharedFlow<AssetChange>;
        /** Resolve an Asset declared in this package by its manifest id. Returns an AssetURL;
         * opening it still requires the appropriate access.
         */
        url(id: string): AssetURL;
        /** Open a writable Asset byte stream. Closing commits the replacement. Aborting discards it. */
        openWrite(url: AssetURL): Promise<AssetWriter>;
        /** Replace the content of a writable Asset from a Blob, bytes or byte stream.
         * @deprecated Use openWrite and pipeTo or getWriter.
         */
        write(url: AssetURL, source: Blob | Uint8Array | ArrayBuffer | ReadableStream<Uint8Array>): Promise<void>;
        /** Grant a subset of held rights to the recipient. Requires ownership and each
         * requested right. Returns the granted AssetURL.
         */
        grant(url: AssetURL, recipient: string, access: readonly AssetRight[]): Promise<AssetURL>;
        /** Withdraw a previously issued grant using the owner URL and the granted URL. */
        revoke(url: AssetURL, grant: AssetURL): Promise<void>;
        /** Open an authorized Asset as a readable byte stream. Use await using or close when finished. */
        openRead(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
        /** Open an authorized Asset as a readable byte stream.
         * @deprecated Use openRead.
         */
        open(url: AssetURL, options?: JsonObject): Promise<AssetBody>;
        /** Read an Asset into memory as bytes and MIME type. The read is limited to 8 MiB;
         * use openRead for larger resources.
         */
        read(url: AssetURL, options?: JsonObject): Promise<AssetBytes>;
        /** Inspect content type, size, write access and available change notifications. */
        describe(url: AssetURL): Promise<AssetMetadata>;
        /** Notify subscribers of a change to a listenable dynamic Asset owned by this plugin.
         * Returns the number of subscribers reached.
         */
        notifyChanged(url: AssetURL): Promise<Accepted & { subscribers: number }>;
    };
    readonly Text: {
        /** Encode text as bytes. Defaults to UTF-8 and rejects output over 64 KiB. */
        encode(text: string, options?: { encoding?: TextEncoding }): Promise<Uint8Array>;
        /** Decode bytes to text using the specified encoding, or UTF-8 by default. */
        decode(bytes: Uint8Array, options?: { encoding?: TextEncoding }): Promise<string>;
        /** Read text regardless of MIME. Detect encoding unless explicitly supplied.
         * Use offset and nextOffset to page through text; nextOffset is null at the end.
         */
        read(url: AssetURL, options?: { encoding?: TextEncoding; offset?: number; length?: number }): Promise<TextPage>;
    };
    /** @nativeContract */
    readonly FFmpeg: {
        /** Run host FFmpeg with argument tokens. List authorized inputs in readAssets and
         * destinations in writeAssets. Await the exit code and written Asset URLs.
         */
        run(command: NativeCommand): Promise<CommandResult>;
    };
    /** @nativeContract */
    readonly FFprobe: {
        /** Inspect media with host ffprobe. Include the input URL in readAssets.
         * Returns the exit code and probe output when small enough.
         */
        run(command: NativeCommand): Promise<CommandResult>;
    };
    /** @nativeContract */
    readonly Curl?: {
        /** Run host cURL with argument tokens. Requires http and one declared origin.
         * Use Secrets for authenticated requests. Inspect the exit code and stderr on failure.
         */
        run(command: NativeCommand): Promise<CommandResult>;
    };
    readonly Pdf: {
        /** Read PDF document metadata from an authorized Asset. */
        metadata(url: AssetURL): Promise<JsonObject>;
        /** Render a page at the requested viewport in PDF points. Returns image dimensions
         * and a byte stream. Cancel the stream if you stop reading early.
         */
        renderPage(url: AssetURL, options?: { page?: number; viewport?: ImageViewport }): Promise<RenderedImage>;
        /** Create a single-page PDF from an image Asset. Read the returned byte stream. */
        createPage(url: AssetURL): Promise<AssetBody>;
    };
    readonly Hooks: {
        /** The host is ready. */
        readonly onAppReady: HookField<JsonObject>;
        /** This plugin became active. */
        readonly onPluginEnabled: HookField<JsonObject>;
        /** The user invoked this plugin's command. */
        readonly onPluginCommand: HookField<JsonObject>;
        /** A chat was loaded. */
        readonly onChatLoaded: HookField<JsonObject>;
        /** The active chat changed. */
        readonly onChatChanged: HookField<JsonObject>;
        /** The chat title changed. */
        readonly onChatTitle: HookField<JsonObject>;
        /** A room was loaded. */
        readonly onRoomLoaded: HookField<JsonObject>;
        /** The room title changed. */
        readonly onRoomTitle: HookField<JsonObject>;
        /** A preset was created. */
        readonly onPresetCreated: HookField<JsonObject>;
        /** The preset configuration changed. */
        readonly onPresetChanged: HookField<JsonObject>;
        /** A Library changed. */
        readonly onLibraryChanged: HookField<JsonObject>;
        /** A user message was added. */
        readonly onMessageUser: HookField<JsonObject>;
        /** A system message was added. */
        readonly onMessageSystem: HookField<JsonObject>;
        /** An assistant message completed. */
        readonly onMessageCompleted: HookField<JsonObject>;
        /** An Agent turn started. */
        readonly onTurnStarted: HookField<JsonObject>;
        /** An Agent produced a streaming update. */
        readonly onTurnDelta: HookField<JsonObject>;
        /** An Agent turn finished. */
        readonly onTurnFinished: HookField<JsonObject>;
        /** An Agent turn was cancelled. */
        readonly onTurnCancelled: HookField<JsonObject>;
        /** An Agent started a call. */
        readonly onToolStarted: HookField<JsonObject>;
        /** An Agent finished a call. */
        readonly onToolFinished: HookField<JsonObject>;
        /** The session compacted its context. */
        readonly onContextCompacted: HookField<JsonObject>;
        /** World state changed. */
        readonly onWorldChanged: HookField<JsonObject>;
        /** An Agent activated a Skill. */
        readonly onSkillActivated: HookField<JsonObject>;
        /** A plugin setting changed. */
        readonly onSettingsChanged: HookField<JsonObject>;
        /** Open the write-only Hook fields of a Skill service owned by this plugin.
         * Emit typed values through the returned fields. Other plugins cannot emit to them.
         */
        source<T>(service: ActionURL): StateSources<T>;
        /** Replay the latest value, conflate equal updates and skip superseded states.
         * Iterate the returned flow with for await and break when enough data has arrived.
         */
        stateFlow<T>(field: HookField<T>): StateFlow<T>;
        /** Collect only new emissions with an independent bounded buffer.
         * Iterate with for await. Breaking the loop releases the collector.
         */
        sharedFlow<T>(field: HookField<T>): SharedFlow<T>;
    };
    readonly Actions: {
        /** Bind a Skill service to its authorized Actions and read-only Hook fields. */
        stub<K extends keyof GeneratedHostServices>(url: ActionURL & { readonly href: K }): NonNullable<GeneratedHostServices[K]>;
        /** Bind a Skill service URL to Promise methods and readonly Hook sources.
         * Each invocation checks the caller and contract. Use the service's declared types
         * for arguments and results. The host rejects unavailable services and invalid calls.
         */
        stub<T = Record<string, (input?: JsonObject) => Promise<Json>>>(url: ActionURL): ActionStub<T>;
        /** Return short text inline or store large output as an Asset for the Agent.
         * Supply name and MIME type for the stored output. Requires an active Agent Skill Action.
         */
        publishOutput(args: { text: string; name?: string; mime?: string }): Promise<
            { output: string } | { assetUrl: AssetURL; size: number; instruction: string }
        >;
    };
    readonly Attachments: {
        /** Open the attachment supplied to the current invocation by id. Other IDs are rejected.
         * Read the returned body stream or cancel it when no longer needed.
         */
        open(args: { id: string }): Promise<AssetBody>;
    };
    readonly Picker?: {
        /** Ask the user to select images or videos with the system picker. Choose a type to
         * restrict the selection. Returns files granted to this invocation.
         */
        media(args?: { type?: "image" | "video" | "both" }): Promise<{ files: SelectedFile[] }>;
        /** Ask the user to choose files matching the requested MIME types. Returns selected file IDs. */
        file(args?: { mimeTypes?: string[] }): Promise<{ files: SelectedFile[] }>;
    };
    readonly Secrets?: {
        /** Check whether the named credential is configured and authorized. Returns flags only. */
        status(args: { id: string }): Promise<{ configured: boolean; authorized: boolean }>;
        /** Start OAuth device authorization. Show the verification URI and user code to the user,
         * then await waitForAuthorization or poll at the returned interval.
         */
        authorize(args: { id: string }): Promise<{ verificationUri: WebURL; userCode: string; interval: number; expiresIn: number }>;
        /** Check device authorization after the indicated polling interval. Returns whether it succeeded
         * and the next interval when authorization is still pending.
         */
        poll(args: { id: string }): Promise<{ authorized: boolean; interval?: number }>;
        /** Await device authorization. The host observes provider intervals and stops on cancellation, expiry or replacement. */
        waitForAuthorization(args: { id: string }): Promise<{ authorized: true }>;
        /** Renew authorization using the host-held refresh token. Rejects if renewal fails. */
        refresh(args: { id: string }): Promise<{ authorized: true }>;
        /** Send a request to the configured endpoint with credentials attached by the host.
         * Supply an optional body. Returns the response status and body without exposing credentials.
         */
        request(args: { id: string; body?: string }): Promise<{ status: number; body: string }>;
        /** Revoke authorization and clear stored credentials for the given ID. */
        revoke(args: { id: string }): Promise<void>;
    };
    readonly Sessions?: {
        /** Read the model context budget for this invocation. Returns null without a calculated
         * model context. The remaining token count excludes current usage.
         * @permission harness.read
         */
        getSessionInfo?(): Promise<{
            model: string;
            provider: string;
            contextWindow: number;
            usedTokens: number;
            remainingTokens: number;
        } | null>;
        /** Queue creation and selection of a chat in the selected regular preset.
         * Use the returned request ID to observe this command.
         * @permission harness.write
         */
        createChat?(args?: { preset?: UUID }): Promise<Queued>;
        /** Queue creation of a room in the selected ensemble preset.
         * Use the returned request ID to observe this command.
         * @permission harness.write
         */
        createRoom?(args?: { preset?: UUID }): Promise<Queued>;
        /** Queue creation of a named preset draft. Omit name for the default.
         * @permission harness.write
         */
        createPreset?(args?: { name?: string }): Promise<Queued>;
        /** Queue a message to the selected chat and Agent, requesting a model reply.
         * Supply text or authorized attachments. In ensembles, select the room and chat.
         * Wait for the command from an independent invocation.
         * @permission harness.write
         */
        send?(args: ChatTarget & {
            text?: string;
            stage?: boolean;
            role?: "user" | "system";
            attachments?: Array<SelectedFile & { type?: string }>;
        }): Promise<Queued>;
        /** Observe one authorized command by its request ID.
         * @permission harness.write
         */
        watchCommand?(input: { request: UUID }): StateFlow<WorkspaceCommandUpdate>;
        /** Wait for a terminal command receipt from outside its owning workspace queue.
         * @permission harness.write
         */
        waitCommand?(input: { request: UUID }): Promise<WorkspaceCommandUpdate>;
        /** Request cancellation of a queued or running command.
         * @permission harness.write
         */
        cancelCommand?(input: { request: UUID }): Promise<{ requested: boolean }>;
        /** Steer an active room through its durable inbox. Set system for a system message.
         * Returns accepted when queued. Preset sessions must already be generating.
         * @permission harness.write
         */
        steer?(args: ChatTarget & { text: string; system?: boolean }): Promise<Accepted>;
        /** Insert a system message into a conversation. In an ensemble, participant targets
         * one character. Returns accepted for immediate inbox delivery or a queued request.
         * @permission harness.write
         */
        insertSystemMessage?(args: ChatTarget & { text: string; participant?: string }): Promise<Accepted | Queued>;
        /** Queue a branch from a checkpointed user block and replay that input.
         * Returns a request ID. An unavailable checkpoint rejects the command.
         * @permission harness.write
         */
        branchChat?(args: ReadTarget & { block: string }): Promise<Queued>;
        /** Create a plugin-owned in-memory model session. Returns its ID.
         * Close it when finished. The host limits the number of open sessions.
         * @permission harness.write
         */
        createTemporarySession?(args?: Record<string, never>): Promise<{ id: string }>;
        /** Run a turn in this plugin's temporary session. Supply text and optional system
         * instructions. Returns the generated text and retains the session's prior context.
         * @permission harness.write
         */
        runTemporary?(args: { id: string; text: string; system?: string }): Promise<{ text: string }>;
        /** Release the selected temporary session. The ID cannot be used after closing.
         * @permission harness.write
         */
        closeTemporary?(args: { id: string }): Promise<{ closed: true }>;
        /** Generate a one-off response with the configured model. Supply text and optional
         * system instructions. Returns text without retaining a session. Requires model permission.
         * @permission model
         */
        generate?(args: { text: string; system?: string }): Promise<{ text: string }>;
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
    /** Consume a stream of text or UTF-8 byte chunks as a complete string. */
    function toText(stream: ReadableStream<string | Uint8Array>): Promise<string>;
    /** Consume a stream containing a complete JSON document. */
    function toJson(stream: ReadableStream<string | Uint8Array>): Promise<unknown>;
    /** Consume a byte stream as a complete ArrayBuffer. */
    function toArrayBuffer(stream: ReadableStream<Uint8Array>): Promise<ArrayBuffer>;
    /** Split a text stream into individual lines across chunk boundaries. */
    class TextLineStream extends TransformStream<string, string> {
        constructor(options?: { allowCR?: boolean });
    }
    var services: Record<string, Record<string, (args: never, api: MiniRPApi) => Promise<unknown>>>;
    var handlers: Record<string, (event: never, api: MiniRPApi) => unknown>;
}

// <generated-skill-contracts>
// Generated by the MiniRP plugin tool (skills generate).
export interface GeneratedAgentSkills {
    readonly Assets?: {
        viewAudio?(args: (JsonObject & { "url": TypedURL<"asset">, "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "mode": string, "width"?: number, "height"?: number, "sourceWidth"?: number, "sourceHeight"?: number })>;
        viewImage?(args: (JsonObject & { "url": TypedURL<"asset">, "viewport"?: (JsonObject & { "x": number, "y": number, "width": number, "height": number }), "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "mode": string, "width"?: number, "height"?: number, "sourceWidth"?: number, "sourceHeight"?: number })>;
        viewImageMetadata?(args: (JsonObject & { "url": TypedURL<"asset">, "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "metadata": JsonObject })>;
        viewPdfMetadata?(args: (JsonObject & { "url": TypedURL<"asset">, "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "metadata": JsonObject })>;
        viewPdfPage?(args: (JsonObject & { "url": TypedURL<"asset">, "page"?: number, "viewport"?: (JsonObject & { "x": number, "y": number, "width": number, "height": number }), "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "mode": string, "width"?: number, "height"?: number, "sourceWidth"?: number, "sourceHeight"?: number })>;
        viewUrlMetadata?(args: (JsonObject & { "url": TypedURL<"asset"> })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook"> })>;
        viewVideo?(args: (JsonObject & { "url": TypedURL<"asset">, "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "mode": string, "width"?: number, "height"?: number, "sourceWidth"?: number, "sourceHeight"?: number })>;
        viewVideoAudioClip?(args: (JsonObject & { "url": TypedURL<"asset">, "startMs"?: number, "durationMs"?: number, "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "mode": string, "width"?: number, "height"?: number, "sourceWidth"?: number, "sourceHeight"?: number })>;
        viewVideoFrame?(args: (JsonObject & { "url": TypedURL<"asset">, "startMs"?: number, "viewport"?: (JsonObject & { "x": number, "y": number, "width": number, "height": number }), "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "mode": string, "width"?: number, "height"?: number, "sourceWidth"?: number, "sourceHeight"?: number })>;
        viewVideoMetadata?(args: (JsonObject & { "url": TypedURL<"asset">, "mime"?: string })): Promise<(JsonObject & { "url": TypedURL<"asset">, "package": string, "id": string, "source": string, "length": number | null, "mime": string, "name": string | null, "writable": boolean, "listenable": boolean, "changeEvent"?: TypedURL<"hook">, "metadata": JsonObject })>;
    };
    readonly Browser?: {
        browserClick(args: { "ref": string }): Promise<{ "snapshot": string, "url"?: TypedURL<"web">, "title"?: string }>;
        browserNavigate(args: { "url": TypedURL<"web"> }): Promise<{ "snapshot": string, "url"?: TypedURL<"web">, "title"?: string }>;
        browserPressKey(args: { "key": string }): Promise<{ "snapshot": string, "url"?: TypedURL<"web">, "title"?: string }>;
        browserScroll(args: { "direction": string }): Promise<{ "snapshot": string, "url"?: TypedURL<"web">, "title"?: string }>;
        browserSnapshot(args?: Record<string, never>): Promise<{ "snapshot": string, "url"?: TypedURL<"web">, "title"?: string }>;
        browserType(args: { "ref": string, "text": string, "submit"?: boolean }): Promise<{ "snapshot": string, "url"?: TypedURL<"web">, "title"?: string }>;
        browserWait(args?: { "seconds"?: number }): Promise<{ "snapshot": string, "url"?: TypedURL<"web">, "title"?: string }>;
        capturePage(args?: Record<string, never>): Promise<{ "title": string, "url": TypedURL<"web">, "contentKey": string, "rawAsset": TypedURL<"asset">, "revision": number, "totalChars": number, "preview": string }>;
    };
    readonly BrowserFetchWorkflow?: {
        failRequest(args: { "message": string }): Promise<{ "failed": boolean }>;
        finishFetch(args?: { "contentKey"?: string, "summary"?: string, "complete"?: boolean }): Promise<{ "submitted": boolean }>;
    };
    readonly BrowserSearchWorkflow?: {
        failRequest(args: { "message": string }): Promise<{ "failed": boolean }>;
        finishSearch(args: { "results": Array<{ "url": TypedURL<"web">, "title": string, "snippet"?: string }> }): Promise<{ "submitted": boolean }>;
    };
    readonly ChatAgentLifecycle?: {
        confirmChatAgentEnabled?(args?: Record<string, never>): Promise<{ "confirmed": boolean }>;
        confirmChatAgentStopped?(args?: Record<string, never>): Promise<{ "confirmed": boolean }>;
    };
    readonly Communications?: {
        cancelCall(args: { "id": string }): Promise<{ "requested": boolean }>;
        chatSend?(args: { "chat": string, "text": string, "attachments"?: Array<TypedURL<"asset">> }): Promise<{ "sent": boolean, "chat"?: string, "id"?: string, "to"?: string, "resumed"?: boolean, "nextAction"?: string }>;
        inboxStatus(args?: Record<string, never>): Promise<{ "session": string, "run": string, "pending": Array<{ "id": string, "type": string }>, "subscriptions": Array<{ "id": string, "source": { "type": "hook", "href": string } | { "type": "asset", "href": string } | { "type": "library", "url": TypedURL<"asset"> } | { "type": "shellJob", "id": string } | { "type": "subagentRun", "id": string } | { "type": "roomLifecycle", "id": string }, "mode": string, "status": string }> }>;
        outboxStatus(args?: { "id"?: string }): Promise<Array<{ "id": string, "run": string, "batch": string, "toolCallId": string, "name": string, "status": string, "result"?: string, "plain"?: boolean, "deferred"?: boolean, "interaction"?: string, "parentToolCallId"?: string, "execution"?: string }>>;
        sendMessage?(args: { "to": string, "text": string, "attachments"?: Array<TypedURL<"asset">> }): Promise<{ "accepted": boolean, "id": string, "to": string }>;
        subscribeFlow(args: { "flow": AsyncIterable<unknown> }): Promise<{ "id": string }>;
        unsubscribeFlow(args: { "id": string }): Promise<void>;
    };
    readonly CopilotReadiness?: {
        readyForCopilot(args: { "barrierId": string }): Promise<{ "ready": boolean }>;
    };
    readonly Curl?: {
        run(args: { "args": Array<string>, "readAssets"?: Array<TypedURL<"asset">>, "writeAssets"?: Array<TypedURL<"asset">>, "stdinAsset"?: TypedURL<"asset">, "assetUrl"?: TypedURL<"asset">, "seconds"?: number }): Promise<{ "exitCode": number, "stderr"?: string, "output"?: string, "assetUrl"?: TypedURL<"asset">, "writtenAssets": Array<TypedURL<"asset">>, "bytes": number, "timedOut"?: boolean }>;
    };
    readonly EnsembleChats?: {
        chatJoin?(args: { "chat": string, "note"?: string }): Promise<{ "changed": boolean, "chat": string, "id"?: string }>;
        chatLeave?(args: { "chat": string, "note"?: string }): Promise<{ "changed": boolean, "chat": string, "id"?: string }>;
    };
    readonly EnsembleManagement?: {
        cancelLifecycle(args: { "request": string }): Promise<{ "requested": boolean }>;
        disableChatAgent(args: { "participant": string }): Promise<{ "request": string, "participant": string, "accepted": boolean, "lifecycle": string, "requested": string, "status": string, "error"?: string }>;
        enableChatAgent(args: { "participant": string, "message"?: string }): Promise<{ "request": string, "participant": string, "accepted": boolean, "lifecycle": string, "requested": string, "status": string, "error"?: string }>;
        waitLifecycle(args: { "request": string }): Promise<{ "request": string, "participant": string, "accepted": boolean, "lifecycle": string, "requested": string, "status": string, "error"?: string }>;
        watchLifecycle(args: { "request": string }): StateFlow<{ "request": string, "participant": string, "accepted": boolean, "lifecycle": string, "requested": string, "status": string, "error"?: string }>;
    };
    readonly FFmpeg?: {
        run(args: { "args": Array<string>, "readAssets"?: Array<TypedURL<"asset">>, "writeAssets"?: Array<TypedURL<"asset">>, "stdinAsset"?: TypedURL<"asset">, "assetUrl"?: TypedURL<"asset">, "seconds"?: number }): Promise<{ "exitCode": number, "stderr"?: string, "output"?: string, "assetUrl"?: TypedURL<"asset">, "writtenAssets": Array<TypedURL<"asset">>, "bytes": number, "timedOut"?: boolean }>;
    };
    readonly FFprobe?: {
        run(args: { "args": Array<string>, "readAssets"?: Array<TypedURL<"asset">>, "writeAssets"?: Array<TypedURL<"asset">>, "stdinAsset"?: TypedURL<"asset">, "assetUrl"?: TypedURL<"asset">, "seconds"?: number }): Promise<{ "exitCode": number, "stderr"?: string, "output"?: string, "assetUrl"?: TypedURL<"asset">, "writtenAssets": Array<TypedURL<"asset">>, "bytes": number, "timedOut"?: boolean }>;
    };
    readonly OpenUI?: {
        preview?(args: (JsonObject & { "id": string, "handler"?: TypedURL<"hook">, "event"?: JsonObject, "ensemble"?: boolean, "width"?: number, "dark"?: boolean, "screenshot"?: boolean, "viewport"?: (JsonObject & { "x": number, "y": number, "width": number, "height": number }), "steps"?: Array<(JsonObject & { "control": string, "value"?: string })> })): Promise<(JsonObject & { "assetUrl"?: TypedURL<"asset"> })>;
        show?(args: { "skill": TypedURL<"skill">, "id": string }): Promise<{ "shown": boolean, "id": string }>;
    };
    readonly PlayerChats?: {
        chatSend?(args: { "text": string, "audience": string, "chat"?: string, "to"?: string, "attachments"?: Array<TypedURL<"asset">> }): Promise<{ "sent": boolean, "chat"?: string, "id"?: string, "to"?: string, "resumed"?: boolean, "nextAction"?: string }>;
        resumeRoom?(args: { "responseId": string }): Promise<{ "resumed": boolean, "waitingForCharacters": boolean }>;
        showChat?(args: { "chat": string }): Promise<{ "shown": boolean, "chat": string }>;
        updateCopilotStatus?(args: { "text": string, "responseId"?: string, "style"?: string }): Promise<{ "updated": boolean }>;
    };
    readonly PluginDev?: {
        pluginDebug(args?: { "handler"?: TypedURL<"hook">, "event"?: JsonObject, "expectedResultJson"?: string, "expectedResult"?: Json }): Promise<Json>;
        pluginPublish(args?: { "handler"?: TypedURL<"hook">, "event"?: JsonObject, "expectedResultJson"?: string, "expectedResult"?: Json }): Promise<Json>;
        pluginUninstall(args?: Record<string, never>): Promise<Json>;
        pluginVerify(args?: { "handler"?: TypedURL<"hook">, "event"?: JsonObject, "expectedResultJson"?: string, "expectedResult"?: Json }): Promise<Json>;
    };
    readonly RoomDecisions?: {
        askQuestion(args: { "question": string, "options": Array<{ "label": string, "description"?: string }> }): Promise<{ "waiting": boolean, "id": string, "reminder"?: string }>;
    };
    readonly RoomLoading?: {
        roomProgress(args?: { "progress": number } | { "percent": number }): Promise<{ "progress": number } | { "percent": number }>;
    };
    readonly Search?: {
        openUrl(args: { "url": TypedURL<"web"> }): Promise<{ "title"?: string, "url": TypedURL<"web">, "content": string, "date"?: string, "assetUrl"?: TypedURL<"asset"> }>;
        search(args: { "query": string }): Promise<{ "results": Array<{ "title"?: string, "url"?: TypedURL<"web">, "snippet"?: string, "date"?: string, "assetUrl"?: TypedURL<"asset"> }> }>;
    };
    readonly SearchFull?: {
        openUrl(args: (JsonObject & { "url": TypedURL<"web">, "backend"?: "auto" | "api" | "local" | "api_then_local" })): Promise<{ "ref": string, "assetUrl": TypedURL<"asset">, "url"?: TypedURL<"web">, "resolvedUrl"?: TypedURL<"web">, "title"?: string, "snippet"?: string, "date"?: string, "source"?: string, "credibility"?: string, "completeness"?: string, "content"?: string, "totalChars"?: number }>;
        realFetch?(args: (JsonObject & { "url": TypedURL<"web">, "backend"?: "auto" | "api" | "local" | "api_then_local" })): Promise<{ "ref": string, "assetUrl": TypedURL<"asset">, "url"?: TypedURL<"web">, "resolvedUrl"?: TypedURL<"web">, "title"?: string, "snippet"?: string, "date"?: string, "source"?: string, "credibility"?: string, "completeness"?: string, "content"?: string, "totalChars"?: number }>;
        realSearch?(args: (JsonObject & { "query": string, "browserFallback"?: boolean, "limit"?: number })): Promise<{ "results": Array<{ "ref": string, "assetUrl": TypedURL<"asset">, "url"?: TypedURL<"web">, "resolvedUrl"?: TypedURL<"web">, "title"?: string, "snippet"?: string, "date"?: string, "source"?: string, "credibility"?: string, "completeness"?: string, "content"?: string, "totalChars"?: number }> }>;
        search(args: (JsonObject & { "query": string })): Promise<{ "results": Array<{ "ref": string, "assetUrl": TypedURL<"asset">, "url"?: TypedURL<"web">, "resolvedUrl"?: TypedURL<"web">, "title"?: string, "snippet"?: string, "date"?: string, "source"?: string, "credibility"?: string, "completeness"?: string, "content"?: string, "totalChars"?: number }> }>;
    };
    readonly SearchWorkflow?: {
        failRequest(args: { "message": string }): Promise<{ "error": string, "code": string }>;
        submitPage(args?: { "ref"?: string }): Promise<{ "submitted": boolean }>;
        submitSearchResults(args?: { "refs"?: Array<string> }): Promise<{ "submitted": boolean }>;
    };
    readonly Subagents?: {
        cancelRun?(args: { "run": string }): Promise<{ "requested": boolean }>;
        subagentArchive(args: { "id": string }): Promise<Json>;
        subagentList(args?: Record<string, never>): Promise<Json>;
        subagentResume(args: { "id": string }): Promise<Json>;
        subagentSpawn(args: { "template": TypedURL<"asset">, "name": string, "message": string }): Promise<{ "id": string, "run": string, "name": string, "status": string, "task": string, "template": TypedURL<"asset">, "role": string, "templateName": string }>;
        watchRun?(args: { "run": string }): StateFlow<{ "id": string, "run": string, "name": string, "status": string, "result": string }>;
    };
    readonly Workspace?: {
        cancelShell?(args: { "id": string }): Promise<{ "requested": boolean }>;
        shell(args: { "command": string, "seconds"?: number, "memoryMiB"?: number }): Promise<{ "exitCode"?: number, "output"?: string, "outputTruncated"?: boolean, "outputBytes"?: number, "status"?: string, "id"?: string, "assetUrl"?: TypedURL<"asset">, "error"?: string, "timedOut"?: boolean, "size"?: number, "instruction"?: string }>;
        startShell?(args: { "command": string, "seconds"?: number, "memoryMiB"?: number }): Promise<{ "id": string, "output": TypedURL<"asset"> }>;
        waitShell?(args: { "id": string }): Promise<{ "exitCode"?: number, "output"?: string, "outputTruncated"?: boolean, "outputBytes"?: number, "status"?: string, "id"?: string, "assetUrl"?: TypedURL<"asset">, "error"?: string, "timedOut"?: boolean, "size"?: number, "instruction"?: string }>;
        watchShell?(args: { "id": string }): AsyncIterable<{ "exitCode"?: number, "output"?: string, "outputTruncated"?: boolean, "outputBytes"?: number, "status"?: string, "id"?: string, "assetUrl"?: TypedURL<"asset">, "error"?: string, "timedOut"?: boolean, "size"?: number, "instruction"?: string }>;
    };
}

export interface GeneratedAgentServices {
    "minirp://actions/minirp.app/actions": NonNullable<CodeModeSkillMap["Actions"]>;
    "minirp://actions/minirp.app/browser": NonNullable<CodeModeSkillMap["Browser"]>;
    "minirp://actions/minirp.app/browser-fetch-workflow": NonNullable<CodeModeSkillMap["BrowserFetchWorkflow"]>;
    "minirp://actions/minirp.app/browser-search-workflow": NonNullable<CodeModeSkillMap["BrowserSearchWorkflow"]>;
    "minirp://actions/minirp.app/chat-agent-lifecycle": NonNullable<CodeModeSkillMap["ChatAgentLifecycle"]>;
    "minirp://actions/minirp.app/communications": NonNullable<CodeModeSkillMap["Communications"]>;
    "minirp://actions/minirp.app/container-f-s": NonNullable<CodeModeSkillMap["ContainerFS"]>;
    "minirp://actions/minirp.app/copilot-readiness": NonNullable<CodeModeSkillMap["CopilotReadiness"]>;
    "minirp://actions/minirp.app/curl": NonNullable<CodeModeSkillMap["Curl"]>;
    "minirp://actions/minirp.app/ensemble-chats": NonNullable<CodeModeSkillMap["EnsembleChats"]>;
    "minirp://actions/minirp.app/ensemble-management": NonNullable<CodeModeSkillMap["EnsembleManagement"]>;
    "minirp://actions/minirp.app/f-fmpeg": NonNullable<CodeModeSkillMap["FFmpeg"]>;
    "minirp://actions/minirp.app/f-fprobe": NonNullable<CodeModeSkillMap["FFprobe"]>;
    "minirp://actions/minirp.app/harness": NonNullable<CodeModeSkillMap["Harness"]>;
    "minirp://actions/minirp.app/hooks": NonNullable<CodeModeSkillMap["Hooks"]>;
    "minirp://actions/minirp.app/library": NonNullable<CodeModeSkillMap["Library"]>;
    "minirp://actions/minirp.app/open-u-i": NonNullable<CodeModeSkillMap["OpenUI"]>;
    "minirp://actions/minirp.app/player-chats": NonNullable<CodeModeSkillMap["PlayerChats"]>;
    "minirp://actions/minirp.app/ripgrep": NonNullable<CodeModeSkillMap["Ripgrep"]>;
    "minirp://actions/minirp.app/room-decisions": NonNullable<CodeModeSkillMap["RoomDecisions"]>;
    "minirp://actions/minirp.app/room-loading": NonNullable<CodeModeSkillMap["RoomLoading"]>;
    "minirp://actions/minirp.app/search": NonNullable<CodeModeSkillMap["Search"]>;
    "minirp://actions/minirp.app/search-workflow": NonNullable<CodeModeSkillMap["SearchWorkflow"]>;
    "minirp://actions/minirp.app/skills": NonNullable<CodeModeSkillMap["Skills"]>;
    "minirp://actions/minirp.app/storage": NonNullable<CodeModeSkillMap["Storage"]>;
    "minirp://actions/minirp.app/text": NonNullable<CodeModeSkillMap["Text"]>;
    "minirp://actions/minirp.app/workspace": NonNullable<CodeModeSkillMap["Workspace"]>;
    "minirp://actions/minirp.base/assets": NonNullable<CodeModeSkillMap["Assets"]>;
    "minirp://actions/minirp.base/plugin-dev": NonNullable<CodeModeSkillMap["PluginDev"]>;
    "minirp://actions/minirp.base/search-full": NonNullable<CodeModeSkillMap["SearchFull"]>;
    "minirp://actions/minirp.base/subagents": NonNullable<CodeModeSkillMap["Subagents"]>;
}

export interface GeneratedHostServices {
    "minirp://actions/minirp.app/actions": NonNullable<MiniRPApi["Actions"]>;
    "minirp://actions/minirp.app/asset-view": NonNullable<ProtectedHostSkills["AssetView"]>;
    "minirp://actions/minirp.app/assets": NonNullable<MiniRPApi["Assets"]>;
    "minirp://actions/minirp.app/attachments": NonNullable<MiniRPApi["Attachments"]>;
    "minirp://actions/minirp.app/container-f-s": NonNullable<MiniRPApi["ContainerFS"]>;
    "minirp://actions/minirp.app/curl": NonNullable<MiniRPApi["Curl"]>;
    "minirp://actions/minirp.app/development": NonNullable<ProtectedHostSkills["Development"]>;
    "minirp://actions/minirp.app/f-fmpeg": NonNullable<MiniRPApi["FFmpeg"]>;
    "minirp://actions/minirp.app/f-fprobe": NonNullable<MiniRPApi["FFprobe"]>;
    "minirp://actions/minirp.app/harness": NonNullable<MiniRPApi["Harness"]>;
    "minirp://actions/minirp.app/hooks": NonNullable<MiniRPApi["Hooks"]>;
    "minirp://actions/minirp.app/image": NonNullable<ProtectedHostSkills["Image"]>;
    "minirp://actions/minirp.app/library": NonNullable<MiniRPApi["Library"]>;
    "minirp://actions/minirp.app/pdf": NonNullable<MiniRPApi["Pdf"]>;
    "minirp://actions/minirp.app/picker": NonNullable<MiniRPApi["Picker"]>;
    "minirp://actions/minirp.app/research": NonNullable<ProtectedHostSkills["Research"]>;
    "minirp://actions/minirp.app/ripgrep": NonNullable<MiniRPApi["Ripgrep"]>;
    "minirp://actions/minirp.app/secrets": NonNullable<MiniRPApi["Secrets"]>;
    "minirp://actions/minirp.app/sessions": NonNullable<MiniRPApi["Sessions"]>;
    "minirp://actions/minirp.app/skills": NonNullable<MiniRPApi["Skills"]>;
    "minirp://actions/minirp.app/storage": NonNullable<MiniRPApi["Storage"]>;
    "minirp://actions/minirp.app/subagents": NonNullable<ProtectedHostSkills["Subagents"]>;
    "minirp://actions/minirp.app/text": NonNullable<MiniRPApi["Text"]>;
    "minirp://actions/minirp.app/viewer": NonNullable<ProtectedHostSkills["Viewer"]>;
    "minirp://actions/minirp.app/workspace": NonNullable<MiniRPApi["Workspace"]>;
}
// </generated-skill-contracts>
