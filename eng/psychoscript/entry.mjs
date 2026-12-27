import "./runtime.mjs"
import flows from "../../src/MiniRP.Core/Flows.js"
import { Runtime, Host } from "psychoscript"
import { parseURL } from "../../sdk/javascript/index.js"

globalThis.__minirpParseURL = parseURL
globalThis.__minirpDecodeSession = data => Uint8Array.fromBase64(data)
globalThis.__minirpRuntime = (globals) => Runtime.make({
    engine: "v8",
    typescript: true,
    limits: { maxValueDepth: 64 },
    globals: () => globals,
    consoleSink: (stderr, text) => {
        const sink = globalThis.__minirpConsoleSink;
        if (typeof sink === "function") sink(stderr === true, String(text));
    }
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
        result: f.result,
        subscribe(input) {
            const {source, mode} = f.describe(input?.flow);
            return subscribe(proof, source, mode);
        },
        bindService(client, url, contracts) {
            for (const contract of contracts) if (contract.source === "registered") {
                client[contract.name] = f.registeredAction(url.href, contract.name)
            }
        },
        field: f.field,
        actions: { stub: url => __resolveService(url) },
        hooks: { stateFlow: f.stateFlow, sharedFlow: f.sharedFlow }
    }
})()
` + source
