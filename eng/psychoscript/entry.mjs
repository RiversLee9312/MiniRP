import "./runtime.mjs"
import flows from "../../src/MiniRP.Core/Flows.js"
import { Runtime, Host, toBytes } from "psychoscript"
import { parseURL } from "../../sdk/javascript/index.js"

globalThis.__minirpParseURL = parseURL
globalThis.__minirpEncodeSession = snapshot => toBytes(snapshot).toBase64()
globalThis.__minirpDecodeSession = data => Uint8Array.fromBase64(data)
globalThis.__minirpRuntime = (globals) => Runtime.make({
    engine: "v8",
    typescript: true,
    limits: { maxOutputBytes: 8 * 1024 * 1024, maxValueDepth: 64 },
    globals: () => globals
})
globalThis.__minirpSync = f => Host.fn(f)
globalThis.__minirpAsync = f => Host.fn(f, { type: "async" })

// The field and iterator objects are guest values. Only serializable read
// requests cross the boundary. No guest callback executes in the host.
globalThis.__minirpProgram = source => flows + `

const __flows = (() => {
    const f = createFlows(__read, value => __wire.decode(value))
    const subscribe = __subscribeFlow;
    let proof;
    return {
        bindSubscriptionProof(value) { proof = value; f.renew(); },
        watchAsset: f.watchAsset,
        watchLibrary: f.watchLibrary,
        watchShell: f.watchShell,
        subscribe(input) {
            const {source, mode} = f.describe(input?.flow);
            return subscribe(proof, source, mode);
        },
        actions: { stub(url) {
            const client = {}
            const streams = __serviceStreams(url)
            for (const [name, call] of Object.entries(__stub(url))) client[name] = streams.methods.includes(name)
                ? input => __actionStreams.open({skill:streams.skill, method:name}, input) : __wire.wrap(call)
            if (url.href === "minirp://actions/minirp.app/workspace" && client.watchShell) client.watchShell = f.watchShell
            if (url.href === "minirp://actions/minirp.base/subagents" && client.watchRun) client.watchRun = f.watchRun
            if (url.href === "minirp://actions/minirp.app/ensemble-management" && client.watchLifecycle) client.watchLifecycle = f.watchLifecycle
            for (const [name, source] of Object.entries(__fields(url))) client[name] = f.field(source)
            return Object.freeze(client)
        } },
        hooks: { stateFlow: f.stateFlow, sharedFlow: f.sharedFlow }
    }
})()
` + source
