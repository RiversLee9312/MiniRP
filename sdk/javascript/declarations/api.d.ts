import type { AssetBody, AssetBytes, AssetChange, AssetMetadata, AssetRight, AssetWriter, ContainerFS, ContainerURL, EmbedMedia, ImageViewport, RenderedImage, TextEncoding, TextPage } from "./assets.js";
import type { ContainerDirectoryEntry, EmptyStorageScope, LibraryDirectory, PluginOnlyLibraryKind } from "./codemode.js";
import type { CommandResult, NativeCommand, ShellController, ShellInput, ShellOutput } from "./commands.js";
import type { AssetURL, JsonObject, SessionAgent, TypedURL, UUID, WebURL } from "./common.js";
import type { HookField, SharedFlow, StateFlow, StateSources, ValueTask } from "./flows.js";
import type { LibraryChange, LibraryEdit, LibraryRead, LibrarySchema, LibraryUpgrade } from "./library.js";
import type { Ripgrep } from "./ripgrep.js";
import type { Accepted, ChatTarget, Environment, ExecutionInfo, Page, Queued, ReadTarget, Scope, SelectedFile, WorkspaceCommandUpdate } from "./sessions.js";
import type { PluginSkills, SkillURL } from "./skills.js";

export interface MiniRPApi {
    /** Read the documentation of the shared types available in both environments. */
    readonly CodeMode: {};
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
        listLibraries(): Promise<LibraryDirectory<PluginOnlyLibraryKind>>;
        /** List the available containers and their scopes. */
        listContainers(): Promise<ContainerDirectoryEntry<"plugin" | "workspace">[]>;
        /** Locate the signed plugin's private container. Pass an empty scope object for the plugin root
         * or select session, chat, room or preset storage in the scope object. */
        getContainerAssetURL(kind: "plugin", scope: EmptyStorageScope | { scope: Scope }): Promise<ContainerURL>;
        /** Locate the current Agent’s Linux workspace. Requires workspace.execute and an active workspace. */
        getContainerAssetURL(kind: "workspace", scope: EmptyStorageScope): Promise<ContainerURL>;
        /** Obtain an AssetURL for the declared state Library at the given scope. */
        getLibraryAssetURL(kind: "state", scope: { scope: Scope }): Promise<AssetURL>;
        /** Open a bounded, permission-filtered sessions page in the records store.
         * Select the view and target; writeOnly permits authorized single-record edits without reading.
         */
        getLibraryAssetURL(kind: "sessions", scope: Page & ReadTarget & {view: "presets" | "rooms" | "chats" | "room" | "chat" | "worldDate" | "session"; agent?: SessionAgent; id?: string; participant?: string; writeOnly?: boolean}): Promise<AssetURL>;
    };
    /** @nativeContract */
    readonly Workspace?: {
        /** Run a Bash command in the current Agent's Linux workspace. Requires workspace.execute.
         * seconds and memoryMiB limit the command; stdout and stderr are merged and delivered completely up to the guest limit.
         */
        shell(input: ShellInput): Promise<ShellOutput>;
        /** Start a Bash command owned by this session's Outbox and return a ValueTask with ShellOutput State.
         * Watch, read history, and cancel through the task controller; the command survives the creating exec.
         */
        startShell?(input: ShellInput): Promise<ValueTask<ShellController, ShellOutput>>;
    };
    readonly ContainerFS: ContainerFS;
    readonly Library: {
        /** Read authorized records in this Execution. Prefer await using to release the scope. */
        read(url: AssetURL): Promise<LibraryRead>;
        /** Edit an authorized Library. Prefer await using to finish automatically. Successful operations commit when the scope finishes. */
        modify(url: AssetURL): Promise<LibraryEdit>;
        /** Initialize an empty Library. A primaryKey field is required and unique.
         * Other fields allow duplicates by default. Set unique: true to reject duplicates.
         */
        init(url: AssetURL, schema: LibrarySchema): Promise<LibraryEdit>;
        /** Open a schema-editing transaction. Edit mutableSchema() and migrate rows in the same scope. */
        upgrade(url: AssetURL): Promise<LibraryUpgrade>;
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
         * Returns the exit code and complete non-empty probe output.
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
        /** Open the write-only Hook fields of a Skill owned by this plugin.
         * Emit typed values through the returned fields. Other plugins cannot emit to them.
         */
        source<T>(skill: SkillURL): StateSources<T>;
        /** Replay the latest value, conflate equal updates and skip superseded states.
         * Iterate the returned flow with for await and break when enough data has arrived.
         */
        stateFlow<T>(field: HookField<T>): StateFlow<T>;
        /** Collect only new emissions with an independent bounded buffer.
         * Iterate with for await. Breaking the loop releases the collector.
         */
        sharedFlow<T>(field: HookField<T>): SharedFlow<T>;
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
