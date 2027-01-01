import type { AssetURL, EventUrl, TypedURL } from "./common.js";

export type EmbedMedia = "text" | "image" | "video" | "audio";
export interface AssetChange {
    readonly url: TypedURL<"asset">;
    readonly source: TypedURL<"hook">;
    readonly revision: string;
    readonly reason: string;
    readonly size?: number;
}

/** Created by the host when a file is shared with an Agent. Use the URL supplied by the host. */
export type WorkspaceAssetURL = AssetURL & { readonly href: `minirp://assets/minirp.attachments/${string}` };
export type AssetToolResult = AssetURL | readonly AssetURL[];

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

/** Top-left source coordinates. Use pixels for images and video frames and points for PDF pages. */
export type ImageViewport = { x: number; y: number; width: number; height: number };
export interface RenderedImage extends AssetBody {
    readonly width: number;
    readonly height: number;
    readonly sourceWidth: number;
    readonly sourceHeight: number;
}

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
