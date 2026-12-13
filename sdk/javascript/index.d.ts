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
export type ActionStub<T> = { readonly [M in keyof T]: T[M] extends AsyncIterable<infer S>
    ? AsyncIterable<S> : T[M] extends (...args: infer P) => Promise<infer R>
    ? (...args: P) => Promise<R> : never };
export type HookUrl = `${PluginUrlScheme}://hooks/${string}/${string}`;
export type EventUrl = HookUrl;
export type AssetUrl = `${PluginUrlScheme}://assets/${string}/${string}`;
/** Created by the host when a file is shared with an Agent. Use the URL supplied by the host. */
export type WorkspaceAssetUrl = `minirp://assets/minirp.attachments/${string}`;
export type AssetToolResult = AssetUrl | readonly AssetUrl[];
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
    agentTemplates?: readonly AssetUrl[];
    id: string;
    packageName: string;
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
    assetUrl?: AssetUrl;
    title?: string;
    description?: string;
    titles?: Readonly<Record<string, string>>;
    /** PNG, JPEG or WebP Asset declared by this plugin. */
    icon?: AssetUrl;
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
export interface SkillAccess {
    agents?: readonly LibraryAgent[];
    plugins?: readonly ("*" | "same-signer" | {packageName: string; signer: string})[];
}
export interface SkillInfo {
    name: string;
    title?: string;
    description: string;
    important?: string;
    documentation: AssetUrl;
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
export interface PluginSkills {
    /** List Skills visible in this preset, with their documentation Asset URLs. */
    list(): Promise<AvailableSkill[]>;
    /** Resolve a visible Skill to its bound API. The host checks access again on each call. */
    open<K extends keyof Omit<MiniRPApi,"environment">>(url: `minirp://skills/minirp.api/${K}`): Promise<MiniRPApi[K]>;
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
    readonly url: AssetUrl;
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
export type TextPage = { text: string; offset: number; next_offset: number | null };
export interface NativeCommand {
    args: string[];
    read_assets?: AssetURL[];
    write_assets?: AssetURL[];
    stdin_asset?: AssetURL;
    asset_url?: AssetURL;
    seconds?: number;
}
export interface CommandResult {
    exit_code: number;
    stderr: string;
    asset_url: AssetURL | null;
    written_assets: AssetURL[];
    bytes: number;
    /** Small ffprobe responses only. */
    output?: string;
}
/** Top-left source coordinates. Use pixels for images and video frames and points for PDF pages. */
export type ImageViewport = { x: number; y: number; width: number; height: number };
export interface RenderedImage extends AssetBody {
    readonly width: number;
    readonly height: number;
    readonly source_width: number;
    readonly source_height: number;
}
export interface StructuredState { key: string; scope: Scope; value: JsonObject; revision: number }

export type ContainerURL = `minirp://containers/${string}`;
export type FileURL = `minirp://files/${string}`;
export type AssetURL = AssetUrl;
export type AssetRight = "read" | "write" | "ownership";
export interface ContainerFS {
    /** Resolve a file relative to the container root. Set create to create a missing file. */
    getFile(root: ContainerURL, path: string, options?: { create?: boolean }): Promise<FileURL>;
    /** Resolve or create a directory relative to the container root. */
    getDirectory(root: ContainerURL, path: string, options?: { create?: boolean }): Promise<FileURL>;
    /** List immediate children of the selected directory. */
    entries(root: ContainerURL, path?: string): Promise<{url: FileURL; name: string; kind: "file" | "directory"}[]>;
    /** Inspect a file or directory without opening its contents. */
    stat(file: FileURL): Promise<{path: string; size: number; kind: "file" | "directory"}>;
    /** Move an entry to another relative path in this container. */
    move(file: FileURL, path: string): Promise<void>;
    /** Remove an entry from its container. */
    remove(file: FileURL): Promise<void>;
    /** Open a file as a scoped Asset handle. Use Assets for bytes or Library for transactions. */
    open(file: FileURL, access?: readonly AssetRight[]): Promise<AssetURL>;
    /** Release the handle after closing readers and Library connections. */
    close(url: AssetURL): Promise<void>;
}

export type LibraryKey = string | number | readonly LibraryKey[];
export type LibraryRange = LibraryKey | {lower?: LibraryKey; upper?: LibraryKey; lowerOpen?: boolean; upperOpen?: boolean};
export interface LibraryRow<T> { key: LibraryKey; primaryKey: LibraryKey; value: T }
export interface LibraryIndex<T> {
    get(key: LibraryKey): Promise<T | undefined>;
    getKey(key: LibraryKey): Promise<LibraryKey | undefined>;
    count(query?: LibraryRange): Promise<number>;
    getAll(query?: LibraryRange, count?: number): Promise<T[]>;
    openCursor(query?: LibraryRange, direction?: "next" | "prev"): globalThis.AsyncIterable<LibraryRow<T>>;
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
    objectStore<T = unknown>(name: string): LibraryStore<T>;
}
export interface LibraryUpgrade extends LibraryTransaction {
    createObjectStore<T = unknown>(name: string, options?: {keyPath?: string; autoIncrement?: boolean}): Promise<LibraryStore<T>>;
    deleteObjectStore(name: string): Promise<void>;
}
export interface Library {
    readonly version: number;
    readonly objectStoreNames: string[];
    transaction<T>(stores: string | string[], mode: "readonly" | "readwrite", run: (tx: LibraryTransaction) => Promise<T>): Promise<T>;
    close(): Promise<void>;
}

export interface MiniRPApi {
    readonly skills: PluginSkills;
    readonly storage: {
        /** Locate this signed plugin’s private files or the state Library in the selected scope. */
        plugin(scope?: Scope): Promise<ContainerURL>;
        /** Locate the current Agent’s Linux workspace. Requires workspace.execute and an active workspace. */
        workspace(): Promise<ContainerURL>;
    };
    readonly workspace: {
        /** Run a command in the active Linux container. Private plugin storage is not an executable workspace. */
        shell(container: ContainerURL, command: string, options?: {seconds?: number; memoryMiB?: number}): Promise<JsonObject>;
    };
    readonly containerFS: ContainerFS;
    readonly library: {
        /** Requires model permission. Send text to the user-selected embedding provider and return its vector. */
        embed(text: string): Promise<number[]>;
        /** Open one SQLite file. Increase version to change stores and indexes in an atomic upgrade. */
        open(url: AssetURL, options?: {version?: number; upgrade?: (tx: LibraryUpgrade, oldVersion: number, version: number) => Promise<void>}): Promise<Library>;
    };
    readonly environment: Environment;
    readonly assets: {
        /** Resolve an Asset declared in this package by its manifest id. */
        url(id: string): AssetUrl;
        /** Replace the content of a writable Asset from bytes or a byte stream. */
        write(url: AssetURL, source: Blob | Uint8Array | ArrayBuffer | ReadableStream<Uint8Array>): Promise<void>;
        /** Grant a subset of held rights to the recipient. Requires ownership. */
        grant(url: AssetURL, recipient: string, access: readonly AssetRight[]): Promise<AssetURL>;
        /** Withdraw a previously issued grant using the owner handle. */
        revoke(url: AssetURL, grant: AssetURL): Promise<void>;
        /** Open authorized Assets, including URLs supplied as Agent RPC arguments for this invocation. */
        open(url: AssetUrl, options?: JsonObject): Promise<AssetBody>;
        /** Read an Asset into memory. Use open for large resources. */
        read(url: AssetUrl, options?: JsonObject): Promise<AssetBytes>;
        /** Inspect content type, size and available change notifications. */
        describe(url: AssetUrl): Promise<AssetMetadata>;
        /** Notifies subscribers of a change to a listenable dynamic Asset owned by this plugin. */
        notifyChanged(url: AssetUrl): Promise<Accepted & { subscribers: number }>;
    };
    readonly text: {
        /** Encode text as bytes using the specified encoding. */
        encode(text: string, options?: { encoding?: TextEncoding }): Promise<Uint8Array>;
        /** Decode bytes to text using the specified encoding. */
        decode(bytes: Uint8Array, options?: { encoding?: TextEncoding }): Promise<string>;
        /** Read text regardless of MIME. Detect the encoding unless explicitly supplied. */
        read(url: AssetUrl, options?: { encoding?: TextEncoding; offset?: number; length?: number }): Promise<TextPage>;
    };
    readonly media: {
        /** Run host FFmpeg without Linux. List input and output Asset URLs in read_assets and write_assets. */
        ffmpeg(command: NativeCommand): Promise<CommandResult>;
        /** Inspect a media Asset using host ffprobe. Include its URL in read_assets. */
        ffprobe(command: NativeCommand): Promise<CommandResult>;
    };
    readonly network: {
        /** Run host cURL for a declared HTTP origin. Use Secrets for authenticated requests. */
        curl(command: NativeCommand): Promise<CommandResult>;
    };
    readonly pdf: {
        /** Read PDF document metadata from an authorized Asset. */
        metadata(url: AssetUrl): Promise<JsonObject>;
        /** Render one page at the requested viewport. */
        renderPage(url: AssetUrl, options?: { page?: number; viewport?: ImageViewport }): Promise<RenderedImage>;
        /** Create a single-page PDF from an image Asset. */
        createPage(url: AssetUrl): Promise<AssetBody>;
    };
    readonly hooks: {
        /** Open the write-only fields of a Skill service owned by this plugin. */
        source<T>(service: ActionURL): StateSources<T>;
        /** Replay the latest value, conflate equal updates and skip superseded states. */
        stateFlow<T>(field: AsyncIterable<T>): StateFlow<T>;
        /** Collect only new emissions with an independent bounded buffer. */
        sharedFlow<T>(field: AsyncIterable<T>): SharedFlow<T>;
    };
    readonly actions: {
        /** Bind a Skill service URL to Promise methods and readonly event sources. Each invocation checks the caller and contract. */
        stub<T = Record<string, (input?: JsonObject) => Promise<Json>>>(url: ActionURL): ActionStub<T>;
        /** Return short text inline or store large output as an Asset for the Agent. */
        publishOutput(args: { text: string; name?: string; mime?: string }): Promise<
            { output: string } | { asset_url: AssetUrl; size: number; instruction: string }
        >;
    };
    readonly attachments: {
        /** Open the attachment supplied to the current invocation by id. */
        open(args: { id: string }): Promise<AssetBody>;
    };
    readonly picker: {
        /** Ask the user to select images or videos with the system picker. */
        media(args?: { type?: "image" | "video" | "both" }): Promise<{ files: SelectedFile[] }>;
        /** Ask the user to choose files matching the requested MIME types. */
        file(args?: { mimeTypes?: string[] }): Promise<{ files: SelectedFile[] }>;
    };
    readonly secrets: {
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
    readonly harness: {
        /** Read the model context budget for this invocation. */
        getSessionInfo(): Promise<{
            model: string;
            provider: string;
            contextWindow: number;
            usedTokens: number;
            remainingTokens: number;
        } | null>;
        /** List accessible presets within the configured plugin scope. */
        listPresets(args?: Page): Promise<Array<{ id: UUID; name: string }>>;
        /** List chats in a room, with optional paging. */
        listChats(args?: Page & RoomTarget): Promise<Array<{ id: UUID; name: string; members?: string[] }>>;
        /** Read a page of messages and metadata for a chat. */
        readChat(args?: Page & ReadTarget): Promise<{ id: UUID; room: UUID; preset: UUID; name: string; messages: Message[] }>;
        /** List rooms for the selected preset. */
        listRooms(args?: Page & { preset?: UUID }): Promise<Array<{ id: UUID; name: string }>>;
        /** Inspect a room and the membership of its chats. */
        readRoom(args?: Page & RoomTarget): Promise<{ id: UUID; preset: UUID; name: string; chats: Array<{ id: UUID; name: string; members: string[] }> }>;
        /** Read the current world clock and its source. */
        getWorldDate(args?: RoomTarget): Promise<{ mode: "real" | "plugin"; date: string }>;
        /** Queue a world clock update for the selected room. */
        setWorldDate(args: RoomTarget & { date: string }): Promise<Queued>;
        /** Read messages from the selected Agent session. */
        readSession(args?: Page & ReadTarget & { agent?: SessionAgent; id?: string; participant?: string }): Promise<Message[]>;
        /** Queue creation of a chat in the selected preset. */
        createChat(args?: { preset?: UUID }): Promise<Queued>;
        /** Queue creation of a room in the selected preset. */
        createRoom(args?: { preset?: UUID }): Promise<Queued>;
        /** Queue creation of a named preset. */
        createPreset(args?: { name?: string }): Promise<Queued>;
        /** Submit a message to the selected chat and Agent. */
        send(args: ChatTarget & {
            text?: string;
            stage?: boolean;
            role?: "user" | "system";
            attachments?: Array<SelectedFile & { type?: string }>;
        }): Promise<Queued>;
        /** Steer an active room through its durable inbox. Preset sessions must already be generating. */
        steer(args: ChatTarget & { text: string; system?: boolean }): Promise<Accepted>;
        /** Insert a system message into a conversation. */
        insertSystemMessage(args: ChatTarget & { text: string; participant?: string }): Promise<Accepted | Queued>;
        /** Queue a title change for a chat. */
        renameChat(args: ReadTarget & { name: string }): Promise<Queued>;
        /** Queue a title change for a room. */
        renameRoom(args: RoomTarget & { name: string }): Promise<Queued>;
        /** Ask the title model to name a chat. */
        generateTitle(args?: ReadTarget): Promise<Queued>;
        /** Branch from the selected conversation block. */
        branchChat(args: ReadTarget & { block: string }): Promise<Queued>;
        /** Create a temporary model session. Close it when finished. */
        createTemporarySession(args?: Record<string, never>): Promise<{ id: string }>;
        /** Run a turn in a temporary model session. */
        runTemporary(args: { id: string; text: string; system?: string }): Promise<{ text: string }>;
        /** Release the selected temporary session. */
        closeTemporary(args: { id: string }): Promise<{ closed: true }>;
        /** Generate a one-off response with the configured model. */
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
    readonly assets: Readonly<Record<string, AssetUrl>>;
}
export interface AssetRequest extends PluginEvent {
    readonly name: "asset.requested";
    readonly url: AssetUrl;
    readonly request: JsonObject;
    readonly sender: string | null;
    readonly attachment?: SelectedFile;
}
export interface AssetChangedEvent extends PluginEvent {
    readonly name: "asset.changed";
    readonly url: AssetUrl;
    readonly source: EventUrl;
    readonly sender: string;
    readonly reason: "write" | "invalidate";
    readonly size?: number;
    readonly assets: Readonly<{ asset: AssetUrl }>;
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
export function assetUrl(packageName: string, id: string): AssetUrl;
export function workspaceId(value: unknown): UUID;

declare global {
    var services: Record<string, Record<string, (args: never, api: MiniRPApi, caller: {sender: string | null; agent: string | null}) => Promise<unknown>>>;
    var handlers: Record<string, (event: never, api: MiniRPApi) => unknown>;
}
