import type { TypedURL, URLType, UUID } from "./common.js";
import type { IMutableSelectable, ISelectable } from "./expressions.js";

export type LibraryKey = string | number | TypedURL<URLType> | readonly LibraryKey[];
export interface LibraryChange {
    readonly url: TypedURL<"asset">;
    readonly revision: string;
    readonly kind: "records" | "schema" | "invalidate";
    readonly stores?: readonly string[];
}
/** Facts about the authenticated principal. The host supplies them when it evaluates an Access rule. */
export type LibraryAccessActor =
    { readonly actorKind: "agent"; readonly actorId: UUID; readonly actorRole: LibraryAgentRole } |
    { readonly actorKind: "plugin"; readonly actorId: UUID; readonly packageName: string } |
    { readonly actorKind: "host"; readonly actorId: UUID };
export type LibraryAgentRole = "chat" | "env" | "preset" | "copilot" | "temporary" |
    "model-help" | "media-description" | "plugin-generation";
/** An authorized Library binding. An unscoped resource carries only its scope kind. */
export type LibraryAccessScope = { readonly scopeKind: "unscoped" } |
    { readonly scopeKind: "session" | "chat" | "room" | "preset"; readonly scopeId: string };
export type LibraryAccessContext = LibraryAccessActor & LibraryAccessScope & {
    readonly targetKind: "library";
    readonly operation: "read" | "modify" | "upgrade" | "watch";
};
export type LibraryRow = Readonly<Record<string, unknown>>;
export type TableAccessContext = LibraryAccessActor & LibraryAccessScope & {
    readonly targetKind: "table";
    readonly tableName: string;
} & (
    { readonly operation: "removeAll" } |
    ({ readonly key: LibraryKey } & (
        { readonly operation: "read" | "remove"; readonly beforeRow: LibraryRow } |
        { readonly operation: "insert"; readonly afterRow: LibraryRow } |
        { readonly operation: "update"; readonly beforeRow: LibraryRow; readonly afterRow: LibraryRow }
    ))
);
/** Distinguished from a present value of null. */
export type LibraryFieldValue = { readonly present: false } |
    { readonly present: true; readonly value: unknown };
export type FieldAccessContext = LibraryAccessActor & LibraryAccessScope & {
    readonly targetKind: "field";
    readonly tableName: string;
    readonly fieldName: string;
    readonly key: LibraryKey;
} & (
    { readonly operation: "read"; readonly beforeRow: LibraryRow; readonly beforeValue: LibraryFieldValue } |
    { readonly operation: "insert"; readonly afterRow: LibraryRow; readonly afterValue: LibraryFieldValue } |
    { readonly operation: "update"; readonly beforeRow: LibraryRow; readonly beforeValue: LibraryFieldValue;
        readonly afterRow: LibraryRow; readonly afterValue: LibraryFieldValue }
);
/** The condition is a predicate over the authenticated context of the target operation. */
export type Access = { readonly status: "allowed" } |
    { readonly status: "denied"; readonly reason?: string } |
    { readonly status: "conditional"; readonly condition: Selector };
export interface LibraryAccess {
    readonly read: Access;
    readonly modify: Access;
    readonly upgrade: Access;
    readonly watch: Access;
}
export interface TableAccess {
    readonly read: Access;
    readonly insert: Access;
    readonly update: Access;
    readonly remove: Access;
    readonly removeAll: Access;
    /** Test the record itself. Use Selector.all() to admit any row. */
    readonly rows: Selector;
}
export interface FieldAccess {
    readonly read: Access;
    readonly insert: Access;
    readonly update: Access;
}
export type LibraryFieldType = "string" | "number" | "integer" | "boolean" | "object" | "array" | "json";
export interface LibraryFieldSchema {
    readonly type: LibraryFieldType;
    readonly optional: boolean;
    /** Fields allow duplicates with false. A primary key is always unique. */
    readonly unique: boolean;
    readonly access: FieldAccess;
    /** Test the field value using Selector.value(), or use null for no further constraint. */
    readonly constraints: Selector | null;
}
export type LibraryIndexSchema = {
    readonly kind: "key";
    readonly keyPath: string;
    readonly unique: boolean;
    readonly multiEntry: boolean;
} | {
    readonly kind: "vector";
    readonly keyPath: string;
    readonly dimensions: number;
};
export interface LibraryTableSchema {
    /** Name a required, unique field. Omit for out-of-line keys. */
    readonly primaryKey?: string;
    readonly access: TableAccess;
    readonly fields: Readonly<Record<string, LibraryFieldSchema>>;
    readonly indexes: Readonly<Record<string, LibraryIndexSchema>>;
}
/** The complete Library schema. A primaryKey field is required and unique.
 * Other fields allow duplicates unless declared with unique: true.
 */
export interface LibrarySchema {
    readonly version: number;
    readonly access: LibraryAccess;
    readonly tables: Readonly<Record<string, LibraryTableSchema>>;
}
export type MutableAccess = { status: "allowed" } | { status: "denied"; reason?: string } |
    { status: "conditional"; condition: Selector };
export type MutableLibraryAccess = { -readonly [K in keyof LibraryAccess]: MutableAccess };
export type MutableTableAccess = { -readonly [K in keyof TableAccess]: K extends "rows" ? Selector : MutableAccess };
export type MutableFieldAccess = { -readonly [K in keyof FieldAccess]: MutableAccess };
export type MutableLibraryIndexSchema = { kind: "key"; keyPath: string; unique: boolean; multiEntry: boolean } |
    { kind: "vector"; keyPath: string; dimensions: number };
export interface MutableLibraryFieldSchema {
    type: LibraryFieldType;
    optional: boolean;
    unique: boolean;
    access: MutableFieldAccess;
    constraints: Selector | null;
}
export interface MutableLibraryTableSchema {
    primaryKey?: string;
    access: MutableTableAccess;
    fields: Record<string, MutableLibraryFieldSchema>;
    indexes: Record<string, MutableLibraryIndexSchema>;
}
export interface MutableLibrarySchema {
    readonly version: number;
    access: MutableLibraryAccess;
    readonly tables: Record<string, MutableLibraryTableSchema>;
}
/** Read a Library through its tables. Close the connection with finish or await using. */
export interface LibraryRead extends AsyncDisposable {
    readonly tables: Readonly<Record<string, ISelectable<Record<string, unknown>>>>;
    /** Inspect the current table and index definitions and the access visible to this caller. */
    schema(): LibrarySchema;
    readonly diagnostic?: string;
    finish(): Promise<void>;
}
/** Transform the rows of a writable Library in the current transaction. */
export interface LibraryEdit extends LibraryRead {
    readonly tables: Readonly<Record<string, IMutableSelectable<Record<string, unknown>>>>;
    /** Roll back all pending changes and close the scope. Repeated cancellation shares the same result. */
    cancel(): Promise<void>;
}
export interface LibraryUpgrade extends LibraryEdit {
    /** Edit the locked schema in program order. Edits are observed by the next awaited Library operation. */
    mutableSchema(): MutableLibrarySchema;
}
