import type { LibraryKey } from "./library.js";

/** A read-only expression tree a custom collection can translate or evaluate. */
export type ExpressionNode =
    | { readonly op: "key" | "value" }
    | { readonly op: "field"; readonly name: string }
    | { readonly op: "member"; readonly source: ExpressionNode; readonly name: string }
    | { readonly op: "literal"; readonly value: unknown }
    | { readonly op: "not"; readonly left: ExpressionNode }
    | {
        readonly op: "eq" | "ne" | "lt" | "lte" | "gt" | "gte" | "and" | "or" |
            "add" | "sub" | "mul" | "div" | "contains" | "startsWith" | "endsWith" |
            "matchesText" | "cosineSimilarity";
        readonly left: ExpressionNode;
        readonly right: ExpressionNode;
    };
/** All predicates must match. Apply ordering before offset and limit. */
export interface SelectorStage {
    readonly where: readonly ExpressionNode[];
    readonly order: readonly { readonly field: ExpressionNode; readonly direction: "asc" | "desc" }[];
    readonly offset: number;
    readonly limit?: number;
}
/** Evaluate stages in order, retaining their selected keys and order. */
export interface SelectorPlan {
    readonly stages: readonly SelectorStage[];
}
/** One step in an ordered update, or a standalone insert or delete. */
export type TransformStep =
    | { readonly op: "set"; readonly field: { readonly op: "field"; readonly name: string } | { readonly op: "value" }; readonly value: ExpressionNode }
    | { readonly op: "insert"; readonly value: unknown; readonly key?: LibraryKey }
    | { readonly op: "delete" };
/** A field reference or a computed expression evaluated against each candidate item. */
export interface Expression<T> {
    /** Supply nested field references using the item sample that created this expression. */
    itemTemplate(): Template<NonNullable<T>>;
    /** Describe nested fields explicitly when this expression has no object sample. */
    itemTemplate<Shape extends object>(shape: Shape): Template<Shape>;
    eq(value: T | Expression<T>): Expression<boolean>;
    ne(value: T | Expression<T>): Expression<boolean>;
    lt(value: T | Expression<T>): Expression<boolean>;
    lte(value: T | Expression<T>): Expression<boolean>;
    gt(value: T | Expression<T>): Expression<boolean>;
    gte(value: T | Expression<T>): Expression<boolean>;
    and(value: Expression<boolean>): Expression<boolean>;
    or(value: Expression<boolean>): Expression<boolean>;
    not(): Expression<boolean>;
    add(value: number | Expression<number>): Expression<number>;
    sub(value: number | Expression<number>): Expression<number>;
    mul(value: number | Expression<number>): Expression<number>;
    div(value: number | Expression<number>): Expression<number>;
    /** Match a substring in text or an element in an array. */
    contains(value: T extends readonly (infer Item)[] ? Item | Expression<Item> : string | Expression<string>): Expression<boolean>;
    startsWith(value: string | Expression<string>): Expression<boolean>;
    endsWith(value: string | Expression<string>): Expression<boolean>;
    /** Match a normalized phrase in a string field or the text values of the whole item. */
    matchesText(phrase: string): Expression<boolean>;
    /** Compare nonzero vectors of the same dimension. Missing operands yield null. */
    cosineSimilarity(value: ArrayLike<number> | Expression<ArrayLike<number>>): Expression<number | null>;
}
/** The output of evaluating named expressions for one selected item. */
export type ProjectedItem<P> = { [K in keyof P]: P[K] extends Expression<infer T> ? T | null : never };
/** A set of expressions for a collection's item fields. */
export type Template<T> = { readonly [K in keyof T]-?: Expression<T[K]> };
/** A custom item can supply its own field references and values. */
export interface IItem<T> {
    itemTemplate(): Template<T>;
    readField<K extends keyof T>(key: K): T[K];
}
/** An item that also accepts writes to its fields. */
export interface IMutableItem<T> extends IItem<T> {
    writeField<K extends keyof T>(key: K, value: T[K]): void;
}
/** A collection that can supply expressions and evaluate a Selection using its own backend.
 * Process the plan in stage order, applying filters, stable sorting and pagination to each stage's input.
 */
export interface ISelectable<T, R = T[]> {
    itemTemplate(): Template<T>;
    select(selector: Selector): Selection<T, R>;
}
/** A writable collection can execute a Transform restricted to an optional Selector. */
export interface IMutableSelectable<T> extends ISelectable<T> {
    apply(transform: Transform, selector?: Selector, options?: { all?: boolean }): Promise<number>;
}
/** A lazy view of a collection. Call result to read it or apply a Transform to its matching items. */
export interface Selection<T, R = T[]> extends ISelectable<T, R> {
    /** Evaluate the selection. Tables and arrays return arrays. Objects retain the selected keys. */
    result(): Promise<R>;
    /** Evaluate named expressions for each selected item while retaining collection keys. */
    result<P extends Record<string, Expression<unknown>>>(projection: P): Promise<
        R extends readonly unknown[] ? ProjectedItem<P>[] : Record<string, ProjectedItem<P>>>;
}

declare global {
    /** Build a reusable query. select is lazy and result evaluates the selected items. */
    class Selector {
        private constructor();
        /** The expressions, ordering and range for a collection's select implementation. */
        readonly plan: SelectorPlan;
        /** Get expressions for the fields of a collection's items. */
        static itemTemplate<T>(collection: Pick<IItem<T>, "itemTemplate"> | readonly T[] | Record<string, T>): Template<T>;
        /** Name an undeclared field on a dynamic table. */
        static field<T = unknown>(name: string): Expression<T>;
        /** Reference the primary key of a record, array index or object property. */
        static key(): Expression<LibraryKey>;
        static key<T>(): Expression<T>;
        /** Reference the entire item, including scalar values. */
        static value<T = unknown>(): Expression<T>;
        /** Select every item. */
        static all(): Selector;
        /** Start a query with a predicate. */
        static where(condition: Expression<boolean>): Selector;
        /** Require an additional predicate. */
        where(condition: Expression<boolean>): Selector;
        orderBy(expression: Expression<unknown>, direction?: "asc" | "desc"): Selector;
        offset(count: number): Selector;
        limit(count: number): Selector;
        /** Evaluate the filter for a single candidate. */
        eligible(item: unknown): Promise<boolean>;
        /** Build a lazy view without reading the collection. */
        select<T, R = T[]>(collection: ISelectable<T, R>): Selection<T, R>;
        /** Select array elements in the requested order. */
        select<T>(collection: readonly T[]): Selection<T>;
        /** Select the values in a dictionary and keep their keys. */
        select<T>(collection: Record<string, T>): Selection<T, Record<string, T>>;
    }
    /** Build a write operation. Await apply to receive the number of affected items. */
    class Transform {
        private constructor();
        /** The ordered operations for a collection's apply implementation. */
        readonly steps: readonly TransformStep[];
        /** Start an update of a field or of Selector.value(). */
        static set<T>(expression: Expression<T>, value: T | Expression<T>): Transform;
        /** Update another field in the same operation. */
        set<T>(expression: Expression<T>, value: T | Expression<T>): Transform;
        /** Add an item with an optional explicit key. */
        static insert<T>(item: T, key?: LibraryKey): Transform;
        /** Remove matching items. */
        static delete(): Transform;
        /** Execute the write on a mutable collection or a selection backed by one. */
        apply<T>(target: IMutableSelectable<T> | Selection<T, unknown> | IMutableItem<T> | T[] | Record<string, T>, options?: { all?: boolean }): Promise<number>;
    }
}
