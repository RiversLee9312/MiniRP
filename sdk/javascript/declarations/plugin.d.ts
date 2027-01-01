import type { MiniRPApi } from "./api.js";
import type { AssetURL, EventUrl, HookUrl, Json, JsonObject, UUID } from "./common.js";
import type { ManifestTextPointer, RuntimeI18n, Translate } from "./manifest.js";
import type { SelectedFile, StructuredState } from "./sessions.js";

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

/** Type-check a map of local plugin handlers and return the original map. */
export function defineHandlers<const T extends Record<string, (event: never, api: MiniRPApi) => unknown>>(handlers: T): T;
/** Resolve a runtime message and substitute one-based placeholders such as {1}. */
export function defineI18n(options: RuntimeI18n): Translate;
/** Return the current invocation locale or a fallback. */
export function getLocale(api: Pick<MiniRPApi, "environment">, fallback?: string): string;
/** Escape a path into a localization JSON Pointer. */
export function localePointer(...segments: [string | number, ...(string | number)[]]): ManifestTextPointer;
/** Construct a package Hook URL. */
export function hookUrl(packageName: string, id: string): HookUrl;
/** Construct the URL for an event Hook. */
export function eventUrl(packageName: string, id: string): EventUrl;
/** Construct a package Asset URL. */
export function assetUrl(packageName: string, id: string): AssetURL;
/** Validate and return a canonical workspace UUID. */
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
    /** Implement the Actions declared by each local Skill, keyed by its PascalCase name. */
    var skills: Record<Capitalize<string>, Record<string, (args: never, api: MiniRPApi) => Promise<unknown> | AsyncIterable<unknown>>>;
    /** Implement the package-local callbacks declared in actions.handlers. */
    var handlers: Record<string, (event: never, api: MiniRPApi) => unknown>;
}
