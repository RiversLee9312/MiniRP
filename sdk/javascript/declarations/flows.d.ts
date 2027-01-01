import type { UUID } from "./common.js";

/** A read-only Hook field on a Skill client. current() reads the latest value and returns undefined before the first emission.
 * next() waits for a future emission. Both operations can reject if access is revoked or the invocation ends.
 */
export interface HookField<T> {
    /** Read the last emitted value, if any. */
    current(): Promise<T | undefined>;
    /** Wait for the next emission after this call. */
    next(): Promise<T>;
}
export interface StateSource<T> {
    /** Publish a value to this plugin's Hook field. The host checks ownership and delivery permissions. */
    emit(value: T): Promise<void>
}
export type StateSources<T> = {
    readonly [K in keyof T as T[K] extends HookField<unknown> ? K : never]:
        T[K] extends HookField<infer S> ? StateSource<S> : never
};
/** Collect future Hook emissions, including duplicates. Break the loop to stop collecting. */
export interface SharedFlow<T> { [Symbol.asyncIterator](): AsyncIterableIterator<T> }
/** Replay the current value when available, then collect conflated changes. */
export interface StateFlow<T> extends SharedFlow<T> {
    /** Read the latest value without starting a collector. */
    current(): Promise<T | undefined>
}
/** Operations defined by a registered task controller. cancel is always available. */
export interface TaskController {
    cancel(): Promise<{ requested: boolean }>;
}
/** A host-owned task reference. The controller methods call the host under current permissions. */
export interface Task<Controller extends TaskController = TaskController> {
    readonly id: UUID;
    readonly kind: string;
    readonly status: string;
    readonly controller: Controller;
}
export interface TaskHistory<State> {
    readonly items: State[];
    readonly cursor?: string;
    readonly nextCursor?: string;
}
/** A task that also exposes state history and state change notifications. */
export interface ValueTask<Controller extends TaskController = TaskController, State = unknown> extends Task<Controller> {
    watch(): Promise<SharedFlow<State>>;
    readHistory(options?: { cursor?: string; limit?: number }): Promise<TaskHistory<State>>;
}
