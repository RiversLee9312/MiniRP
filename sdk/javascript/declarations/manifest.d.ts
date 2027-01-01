import type { AssetURL, EventUrl, HookUrl, SessionAgent, UUID } from "./common.js";
import type { SkillExample } from "./skills.js";

export type LocalHandlerBinding = Readonly<{ handler: string }>;

export type LibraryAgent = SessionAgent | "copilot" | "plugin" | "model-help" | "media-description" | "plugin-generation";
/** IDs reference public Assets declared in the same signed manifest. */
export interface PluginLibraryDeclaration {
    asset: string;
    title: string;
    /** Agent access within the plugin's scope. Omitted read allows all roles. Omitted write allows none. */
    access?: { read?: readonly (LibraryAgent | "*")[]; write?: readonly (LibraryAgent | "*")[] };
    entries: readonly { asset: string; title: string; description?: string }[];
}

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
    /** One public, read-only Skill Library per local Skill. */
    skills?: readonly AssetURL[];
    /** Other plugin packages needed at run time. */
    dependencies?: readonly string[];
}
/** Role and instructions stored at template/root in a Library used to create an Agent. */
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
    summary?: string;
    desc: string;
    usage?: string;
    showable: boolean;
    example?: SkillExample;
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
