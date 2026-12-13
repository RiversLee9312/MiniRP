import "./runtime.mjs"
import flows from "../../src/MiniRP.Core/Flows.js"
import { Runtime, Host } from "psychoscript"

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

const {actions, hooks} = (() => {
    const f = createFlows(__read)
    const address = field => typeof field === "string" ? field : f.address(field)
    return {
        actions: { stub(url) {
            const client = { ...__stub(url) }
            for (const [name, source] of Object.entries(__fields(url))) client[name] = f.field(source)
            return Object.freeze(client)
        } },
        hooks: { stateFlow: f.stateFlow, sharedFlow: f.sharedFlow,
            watch: field => __watch(address(field)), unwatch: field => __unwatch(address(field)) }
    }
})()
` + source
