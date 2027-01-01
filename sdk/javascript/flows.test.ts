import type { HookField, MiniRPApi, PluginManifestIdentity, SkillAccess, TaskController, ValueTask } from "./index.js"
import { parseURL } from "./index.js"

const identity = {id: "probe", packageName: "example.probe", groupId: "example.media"} satisfies PluginManifestIdentity
const grants = [
    {agents: ["chat"], visibility: "protected"},
    {plugins: ["private"]},
    {agents: ["env"], plugins: [{packageName: identity.packageName, signer: "a".repeat(64)}]},
    // @ts-expect-error visibility cannot replace an explicit caller policy
    {visibility: "public"},
    // @ts-expect-error each declared list must be nonempty
    {agents: ["chat"], plugins: []},
    // @ts-expect-error empty agent policy
    {agents: []},
] satisfies SkillAccess[]

export async function openNativeSkills(api: MiniRPApi) {
    const ffmpeg = await api.Skills.open(parseURL("minirp://skills/minirp.api/FFmpeg", "skill"))
    const ffprobe = await api.Skills.open(parseURL("minirp://skills/minirp.api/FFprobe", "skill"))
    await ffmpeg.run({args: ["-version"]})
    await ffprobe.run({args: ["-version"]})
    // @ts-expect-error qualified URLs must be structured
    await api.Skills.open("minirp://skills/minirp.api/FFmpeg")
}
interface Player {
    play(): Promise<void>
    readonly progress: HookField<number>
    readonly state: HookField<{playing: boolean}>
}

interface Preview {
    render(input: { text: string } | { image: Blob }): Promise<{ kind: "text"; value: string } | { kind: "image"; value: Blob }>
}

interface QueueController extends TaskController {
    acknowledge(input: { note: string }): Promise<{ accepted: boolean }>
}

interface Queue {
    start(): Promise<{ task: ValueTask<QueueController, { progress: number }> }>
}

export async function taskStub(api: MiniRPApi) {
    const queue = await api.Skills.open<Queue>(parseURL("minirp://skills/test.example/Queue", "skill"))
    const {task} = await queue.start()
    const first = await task.readHistory({limit: 1})
    first.items[0]?.progress.toFixed()
    const {accepted} = await task.controller.acknowledge({note: "fixture"})
    return accepted && (await task.controller.cancel()).requested
}

export async function nativeCommands(api: MiniRPApi, url: import("./index.js").AssetURL) {
    const input = { args: ["-version"], readAssets: [url], seconds: 10 }
    for (const command of [await api.Skills.open("Curl"), api.FFmpeg, api.FFprobe]) {
        const result = await command.run(input)
        result.exitCode.toFixed()
        result.writtenAssets.map(item => api.Assets.describe(item))
        if (result.assetUrl) await api.Assets.describe(result.assetUrl)
        // @ts-expect-error only camelCase arguments belong to this contract
        await command.run({ args: [], read_assets: [] })
    }
    // @ts-expect-error removed media namespace
    api.Media.ffprobe(input)
    // @ts-expect-error removed network namespace
    api.Network.curl(input)
}
export async function workspace(api: MiniRPApi) {
    const workspace = await api.Skills.open("Workspace")
    const result = await workspace.shell({ command: "pwd", seconds: 10, memoryMiB: 512 })
    result.exitCode?.toFixed()
    result.output?.trim()
    if (!workspace.startShell) return
    const task = await workspace.startShell({command: "pwd"})
    const history = await task.readHistory({cursor: "0", limit: 1})
    history.items[0]?.exitCode?.toFixed()
    for await (const update of await task.watch()) {
        update.output?.trim()
        update.assetUrl?.href.trim()
        if (update.status !== "running") break
    }
    await task.controller.cancel()
    // @ts-expect-error old job management is not part of the ValueTask contract
    await workspace.waitShell({id:"task"})
    // @ts-expect-error old job management is not part of the ValueTask contract
    workspace.watchShell({id:"task"})
    // @ts-expect-error background execution has a dedicated action
    await workspace.shell({ command: "pwd", async: true })
    const sessions = await api.Skills.open("Sessions")
    if (!sessions.createPreset || !sessions.watchCommand || !sessions.waitCommand || !sessions.cancelCommand) return
    const queued = await sessions.createPreset({name: "Fixture"})
    const latest = await sessions.watchCommand({request: queued.request}).current()
    latest?.status.toUpperCase()
    await sessions.waitCommand({request: queued.request})
    await sessions.cancelCommand({request: queued.request})
    // @ts-expect-error only the host can select a workspace
    await workspace.shell({ command: "pwd", container: await api.Storage.getContainerAssetURL("workspace", {}) })
    // @ts-expect-error no positional overload
    await workspace.shell(await api.Storage.getContainerAssetURL("workspace", {}), "pwd")
    // @ts-expect-error the result uses camelCase fields
    result.exit_code
}
export async function variants(api: MiniRPApi) {
    const preview = await api.Skills.open<Preview>(parseURL("minirp://skills/test.example/Preview", "skill"))
    const result = await preview.render({ image: new Blob(["ok"]) })
    if (result.kind === "text") result.value.toUpperCase()
    else await result.value.arrayBuffer()
    // @ts-expect-error selectors are mutually exclusive even through a variable
    await preview.render({ text: "x", image: new Blob() })
    // @ts-expect-error one selector is mandatory
    await preview.render({})
}
export async function test(api: MiniRPApi) {
    const skill = parseURL("minirp://skills/test.example/Player", "skill")
    const writer = api.Hooks.source<Player>(skill)
    const client = await api.Skills.open<Player>(skill)
    await writer.progress.emit(42)
    const position: number | undefined = await client.progress.current()
    const state = api.Hooks.stateFlow(client.state)
    const events = api.Hooks.sharedFlow(client.progress)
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
