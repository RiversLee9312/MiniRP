import type { PathURL } from "./assets.js";
import type { AssetURL } from "./common.js";
import type { LibraryKey } from "./library.js";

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
