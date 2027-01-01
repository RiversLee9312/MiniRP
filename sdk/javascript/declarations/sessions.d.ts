import type { ConversationAgent, JsonObject, SessionAgent, UUID } from "./common.js";
import type { TaskController } from "./flows.js";

export type WorkspaceCommandUpdate = { request: UUID; status: "queued" | "running" | "completed" | "failed" | "cancelled" | "interrupted" };
export interface SubagentController extends TaskController {}
export interface SubagentOutput {
    id: string;
    run: string;
    name: string;
    status: string;
    result: string;
}
/** @deprecated Use SubagentOutput. */
export type SubagentRunUpdate = SubagentOutput;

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
    readonly agent?: SessionAgent | null;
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

export interface Queued { queued: true; request: UUID }
export interface Accepted { accepted: true }

export interface StructuredState { key: string; scope: Scope; value: JsonObject; revision: number }

export interface ExecutionInfo {
    readonly uuid: string;
    readonly execution: string;
    readonly kind: "host" | "plugin" | "agent";
    readonly name: string;
}
