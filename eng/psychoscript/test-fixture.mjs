import { readFileSync } from "node:fs"
import { createContext, runInContext } from "node:vm"
import { brotliDecompressSync } from "node:zlib"

const core = new URL("../../src/MiniRP.Core/", import.meta.url)
const read = path => readFileSync(new URL(path, core))
const bundle = name => brotliDecompressSync(read("Vendor/" + name + ".js.br")).toString("utf8")
const interpreter = bundle("psychoscript")
const compiler = bundle("plugin-compiler")
const guestSource = ["Vendor/guest-streams.js", "Vendor/stream-helpers.js", "Storage/Binary.js", "Patch.js", "SkillClient.js"].map(path => read(path).toString("utf8")).join("\n")
const librarySource = ["Storage/Expressions.js", "Storage/Library.js"].map(path => read(path).toString("utf8")).join("\n")
const codeBootstrap = "const __minirpPatchSource = " + JSON.stringify(guestSource) +
    ";\nconst __minirpLibrarySource = " + JSON.stringify(librarySource) +
    ";\nconst __minirpTaskSource = " + JSON.stringify(read("TaskClient.js").toString("utf8")) +
    ";\n" + read("CodeModeBootstrap.js")

function poll(evaluate, run) {
    const id = JSON.stringify(run)
    const result = JSON.parse(evaluate(`__minirp.poll(${id})`))
    if (!result.__minirpStream) return result
    let output = ""
    for (;;) {
        const chunk = evaluate(`__minirp.takeOutputChunk(${id}, 16384)`)
        output += chunk.slice(1)
        if (chunk[0] === "1") return JSON.parse(output)
    }
}

function isolate(source, input, sink) {
    const context = createContext({ payload: JSON.stringify(input), ...(sink ? { __minirpConsoleSink: sink } : {}) }, {
        codeGeneration: { strings: false, wasm: false }, microtaskMode: "afterEvaluate"
    })
    const evaluate = script => runInContext(script, context, { timeout: 2000 })
    evaluate(source)
    evaluate('__minirp.start("fixture",payload)')
    return {
        poll: () => poll(evaluate, "fixture"),
        abort: () => evaluate('__minirp.finish("fixture",true)'),
        flow(id, present, value, closed) {
            context.reply = JSON.stringify({flow:id, present, value, closed})
            evaluate('__minirp.reply("fixture",reply)')
        },
        reply(id, result) {
            context.reply = JSON.stringify({ id, result })
            evaluate('__minirp.reply("fixture",reply)')
        }
    }
}

function run(code) {
    return isolate(interpreter + "\n" + codeBootstrap, {
        code, skills: { probe: { methods: [{ name: "invoke" }] } }
    })
}

export { read, interpreter, compiler, librarySource, codeBootstrap, poll, isolate, run }
