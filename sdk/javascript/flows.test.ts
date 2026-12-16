import type { AsyncIterable, MiniRPApi, PluginManifestIdentity, SkillAccess } from "./index.js"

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
    const ffmpeg = await api.Skills.open("minirp://skills/minirp.api/ffmpeg")
    const ffprobe = await api.Skills.open("minirp://skills/minirp.api/ffprobe")
    await ffmpeg.run({args: ["-version"]})
    await ffprobe.run({args: ["-version"]})
    // @ts-expect-error a public symbol is not a transport URL segment
    ;(await api.Skills.open("minirp://skills/minirp.api/fFmpeg")).run({args: []})
}
interface Player {
    play(): Promise<void>
    readonly progress: AsyncIterable<number>
    readonly state: AsyncIterable<{playing: boolean}>
}

interface Preview {
    render(input: { text: string } | { image: Blob }): Promise<{ kind: "text"; value: string } | { kind: "image"; value: Blob }>
}

export async function nativeCommands(api: MiniRPApi, url: import("./index.js").AssetURL) {
    const input = { args: ["-version"], readAssets: [url], seconds: 10 }
    for (const command of [api.Curl, api.FFmpeg, api.FFprobe]) {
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
    const result = await api.Workspace.shell({ command: "pwd", seconds: 10, memoryMiB: 512, async: false })
    result.exitCode?.toFixed()
    result.output?.trim()
    result.dbKey?.trim()
    if (result.dbKey) {
        const {shellJobs} = api.Actions.stub("minirp://actions/minirp.app/workspace")
        for await (const jobs of api.Hooks.stateFlow(shellJobs)) {
            const update = jobs.find(job => job.dbKey === result.dbKey && job.status !== "running")
            if (!update) continue
            update.exitCode?.toFixed()
            update.assetUrl?.trim()
            break
        }
    }
    const queued = await api.Sessions.createPreset({name: "Fixture"})
    const latest = await api.Actions.stub("minirp://actions/minirp.app/sessions").commandStatus.current()
    latest?.find(item => item.request === queued.request)?.status.toUpperCase()
    // @ts-expect-error only the host can select a workspace
    await api.Workspace.shell({ command: "pwd", container: await api.Storage.getContainer("workspace") })
    // @ts-expect-error no positional overload
    await api.Workspace.shell(await api.Storage.getContainer("workspace"), "pwd")
    // @ts-expect-error the result uses camelCase fields
    result.exit_code
}
export async function variants(api: MiniRPApi) {
    const preview = api.Actions.stub<Preview>("minirp://actions/test.example/preview")
    const result = await preview.render({ image: new Blob(["ok"]) })
    if (result.kind === "text") result.value.toUpperCase()
    else await result.value.arrayBuffer()
    // @ts-expect-error selectors are mutually exclusive even through a variable
    await preview.render({ text: "x", image: new Blob() })
    // @ts-expect-error one selector is mandatory
    await preview.render({})
}
export async function test(api: MiniRPApi) {
    const service = "minirp://actions/test.example/player"
    const writer = api.Hooks.source<Player>(service)
    const client = api.Actions.stub<Player>(service)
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
