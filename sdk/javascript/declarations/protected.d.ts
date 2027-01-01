import type { AssetBody } from "./assets.js";
import type { AssetURL, HookURL, Json, JsonObject, WebURL } from "./common.js";
import type { ValueTask } from "./flows.js";
import type { SubagentController, SubagentOutput } from "./sessions.js";

type PluginCheck = { projectId?: string; handler?: HookURL; event?: JsonObject; expectedResultJson?: string; expectedResult?: Json };
/** Host group only. The runtime checks group membership on every request. */
export interface ProtectedHostSkills {
    /**
     * @agentSkill PluginDev
     * @harnessActions
     */
    readonly Development: {
        /** List the current preset's plugin projects, including migrated drafts and installation status. */
        projectList(): Promise<Json>;
        /** Create and open a plugin project in the current preset. */
        projectCreate(input: { name: string }): Promise<Json>;
        /** Open an existing project by the ID returned by projectList. */
        projectOpen(input: { id: string }): Promise<Json>;
        /** Run checks on the current project without publishing. Supply a handler and event
         * to test a specific invocation, or expectedResult to compare its output.
         */
        pluginDebug(input: PluginCheck): Promise<Json>;
        /** Sign and publish the verified project. Inspect the returned diagnostics before retrying. */
        pluginPublish(input: PluginCheck): Promise<Json>;
        /** Verify the installed deployment using the supplied test event. Returns the check result. */
        pluginVerify(input: PluginCheck): Promise<Json>;
        /** Remove the current deployment. The project draft remains available for repair. */
        pluginUninstall(input?: { projectId?: string }): Promise<Json>;
        /** Render a project card using the active preview context. Supply its ID and optional
         * viewport, theme and interaction steps. A requested screenshot may return an AssetURL.
         */
        openUiPreview(input: {
            id: string; projectId?: string; handler?: HookURL; event?: JsonObject; ensemble?: boolean; width?: number;
            dark?: boolean; screenshot?: boolean;
            viewport?: { x: number; y: number; width: number; height: number };
            steps?: { control: string; value?: string }[];
        }): Promise<Json>;
    };
    /**
     * @agentSkill Subagents
     * @harnessActions
     */
    readonly Subagents: {
        /** Start a worker from an authorized template. Returns a ValueTask whose State is SubagentOutput. */
        subagentSpawn(input: { template: AssetURL; name: string; message: string }): Promise<
            ValueTask<SubagentController, SubagentOutput>
        >;
        /** List the current preset's workers and their latest statuses. */
        subagentList(): Promise<Json>;
        /** Archive a worker by ID. An active run is cancelled before the result is returned. */
        subagentArchive(input: { id: string }): Promise<Json>;
        /** Restore an archived worker by ID so it can be used again. */
        subagentResume(input: { id: string }): Promise<Json>;
    };
    /** @agentSkill Search */
    readonly Search: {
        /** Search the configured provider APIs and host search cache. Returns complete records
         * with managed Asset URLs. Requires the preset search switch to be enabled.
         */
        search(input: { query: string; limit?: number }): Promise<JsonObject>;
        /** Read a page as full Markdown from the fetch API, with model-free local browser
         * fallback on API failure, empty content or explicit truncation. Requires search enabled.
         */
        fetch(input: { url: WebURL; backend?: "auto" | "api" | "local" | "api_then_local" }): Promise<JsonObject>;
    };
    /** @agentSkill Assets */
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
