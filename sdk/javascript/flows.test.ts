import type { AsyncIterable, MiniRPApi } from "./index.js"
interface Player {
    play(): Promise<void>
    readonly progress: AsyncIterable<number>
    readonly state: AsyncIterable<{playing: boolean}>
}
export async function test(api: MiniRPApi) {
    const service = "minirp://actions/test.example/player"
    const writer = api.hooks.source<Player>(service)
    const client = api.actions.stub<Player>(service)
    await writer.progress.emit(42)
    const position: number | undefined = await client.progress.current()
    const state = api.hooks.stateFlow(client.state)
    const events = api.hooks.sharedFlow(client.progress)
    const pending = client.progress.next()
    await client.play()
    for await (const { playing } of state) if (playing) break
    for await (const n of events) if (n > (position ?? 0)) break
    // @ts-expect-error A consumer cannot produce state.
    client.progress.emit(1)
    // @ts-expect-error A producer cannot consume state.
    writer.state.next()
    // @ts-expect-error SharedFlow has no current value.
    events.current()
    // @ts-expect-error A raw field is not a JavaScript async iterator.
    for await (const value of client.progress) return value
    return await pending
}
