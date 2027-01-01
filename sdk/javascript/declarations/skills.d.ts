import type { MiniRPApi } from "./api.js";
import type { AssetURL, HookURL, HookUrl, Json, JsonObject, TypedURL } from "./common.js";
import type { SharedFlow, StateFlow, Task } from "./flows.js";
import type { CardDeclaration, LibraryAgent } from "./manifest.js";
import type { ProtectedHostSkills } from "./protected.js";

type VariantKeys<T> = T extends unknown ? keyof T : never;
/** Object variants are closed. A single call cannot supply selectors from another branch. */
export type ActionVariant<T, All = T> = [Json] extends [T] ? T : T extends Blob | Uint8Array | ArrayBuffer | Task ? T :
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
/** An authorized Skill client with closed input and output variants. */
export type SkillClient<T> = { readonly [M in keyof T]: StubMember<T[M]> };

/** References read-only card IDs in the same Skill Library. */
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
}
/** The metadata/root record of one signed Skill Library. */
export interface SkillMetadata {
    name: string;
    /** Positive version of the exported type contract declared by this Skill. */
    version: number;
    title: string;
    summary: string;
    important?: string;
    access: SkillAccess;
    guide?: { library: AssetURL; table: string };
    stateEntries?: readonly string[];
}
/** A chapter stored in the knowledge table selected by metadata.guide. */
export interface SkillGuideEntry {
    id: string;
    title: string;
    content: string;
    summary: string;
    order?: number;
}
/** Short examples for each environment where the member is available. */
export type SkillExample = { codemode?: string; plugin?: string };
/** A Skill can expose different members in Code Mode and plugin code. */
export type SkillEnvironment = "codemode" | "plugin";
/** A canonical package.Skill.Type identifier. Both trailing components are PascalCase. */
export type SkillTypeId = `${string}.${string}.${string}`;
/** A named generic parameter with optional TypeScript constraint and default. */
export interface SkillTypeParameter {
    name: string;
    desc: string;
    constraint?: string;
    default?: string;
}
/** An argument in declaration order, described with a TypeScript type expression. */
export interface SkillArgument {
    name: string;
    type: string;
    desc: string;
    optional: boolean;
    rest?: boolean;
    default?: unknown;
}
/** One overload on a documented interface or class. */
export interface SkillMethod {
    static: boolean;
    typeParameters?: readonly SkillTypeParameter[];
    arguments: readonly SkillArgument[];
    result: { type: string; desc: string };
    summary?: string;
    desc: string;
    example: SkillExample;
    availableIn?: readonly SkillEnvironment[];
}
/** A data property on an exported interface or class. */
export interface SkillField {
    static: boolean;
    type: string;
    optional: boolean;
    readonly: boolean;
    desc: string;
    example?: SkillExample;
    availableIn?: readonly SkillEnvironment[];
}
/** A type declaration owned by the Skill. Aliases carry the target type expression. */
export type SkillExportedType = {
    id: SkillTypeId;
    typeParameters?: readonly SkillTypeParameter[];
    summary?: string;
    desc: string;
    availableIn?: readonly SkillEnvironment[];
} & (
    { kind: "alias"; type: string } |
    {
        kind: "interface" | "class";
        extends?: readonly string[];
        implements?: readonly string[];
        methods: Readonly<Record<string, readonly SkillMethod[]>>;
        fields: Readonly<Record<string, SkillField>>;
    }
);
/** A local or SDK type reference, or a reference pinned to a signed external export. */
export type SkillImportedType =
    { id: SkillTypeId; signer?: never; version?: never; digest?: never } |
    { id: SkillTypeId; signer: string; version: number; digest: string };
/** A callable operation. The result describes the resolved value or one stream item. */
export interface SkillAction extends Omit<SkillMethod, "static" | "typeParameters"> {
    name: string;
    title: string;
    kind?: "stream" | "action";
    assetResult?: boolean;
    presentation?: SkillToolPresentationDeclaration;
}
/** A read-only event source. The type expression describes one emitted value. */
export interface SkillHook {
    name: string;
    type: string;
    summary: string;
    desc: string;
    example?: SkillExample;
    availableIn?: readonly SkillEnvironment[];
}
/** Row types by store name. metadata uses key "root", types and cards use id, and Actions and Hooks use name. */
export interface SkillLibraryRows {
    metadata: SkillMetadata;
    exportedTypes: SkillExportedType;
    importedTypes: SkillImportedType;
    actions: SkillAction;
    hooks: SkillHook;
    cards: CardDeclaration;
}
/** A package-level binding from a Hook to a local asynchronous Action. */
export interface SkillSubscription {
    source: HookURL;
    target: { skill: SkillURL; method: string };
}
export interface AvailableSkill extends SkillSummary { url: SkillURL }
export interface ActionInfo {
    readonly name: string;
    readonly description: string;
    readonly kind: "sync" | "promise" | "stream";
    readonly flow?: "state" | "shared";
    readonly resultFlow?: "state" | "shared";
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
}
type HostSkillMap = Required<Omit<MiniRPApi, "environment">> & ProtectedHostSkills;
export interface PluginSkills {
    /** Publish the complete text result of the current Agent Skill Action. */
    publishOutput(args: { text: string }): Promise<{ output: string }>;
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
    open<T = Record<string, (input?: JsonObject) => Promise<Json>>>(url: SkillURL | Capitalize<string>): Promise<SkillClient<T>>;
}
