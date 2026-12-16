import { strict as assert } from "node:assert"
import { readFileSync } from "node:fs"
import { createContext, runInContext } from "node:vm"
import { brotliDecompressSync } from "node:zlib"
import { test } from "node:test"

const core = new URL("../../src/MiniRP.Core/", import.meta.url)
const read = path => readFileSync(new URL(path, core))
const bundle = name => brotliDecompressSync(read("Vendor/" + name + ".js.br")).toString("utf8")
const interpreter = bundle("psychoscript")
const compiler = bundle("plugin-compiler")
const guestSource = ["Storage/Binary.js", "Patch.js", "SkillClient.js"].map(path => read(path).toString("utf8")).join("\n")
const codeBootstrap = "const __minirpPatchSource = " + JSON.stringify(guestSource) + ";\nconst __minirpLibrarySource = " + JSON.stringify(read("Storage/Library.js").toString("utf8")) + ";\n" + read("CodeModeBootstrap.js")

function isolate(source, input) {
    const context = createContext({ payload: JSON.stringify(input) }, {
        codeGeneration: { strings: false, wasm: false }, microtaskMode: "afterEvaluate"
    })
    const evaluate = script => runInContext(script, context, { timeout: 2000 })
    evaluate(source)
    evaluate('__minirp.start("fixture",payload)')
    return {
        poll: () => JSON.parse(evaluate('__minirp.poll("fixture")')),
        flow(id, present, value) {
            context.reply = JSON.stringify({flow:id, present, value})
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

test("the V8 bundles work without ICU property escapes", () => {
    for (const script of [interpreter, compiler]) assert.doesNotMatch(script, /\\[pP]\{/)
})

test("PsychoScript awaits host functions without exposing host globals", () => {
    const vm = run(`
        interface Result { text: string }
        const answer: Result = await (await api.Skills.open('probe')).invoke({ key: "你好" })
        return [answer.text, typeof require, typeof fetch, typeof globalThis, typeof __minirp]
    `)
    const request = vm.poll().requests[0]
    assert.deepEqual(request.args, { key: "你好" })
    vm.reply(request.id, { text: "ok" })
    assert.deepEqual(vm.poll().result, ["ok", "undefined", "undefined", "undefined", "undefined"])
})

test("Code Mode applies patches without host IO", () => {
    const output = run(`
        const text = (await api.Ripgrep.replace({string:"A😀B A😀B", edits:[{find:"😀", replace:"x", all:true}]})).value;
        const bytes = (await api.Ripgrep.replace({blob:new Uint8Array([1,2,3]), edits:[{start:1,end:2,expect:new Uint8Array([2]),replace:new Uint8Array([9])}]})).value;
        return [text, Array.from(bytes)];
    `).poll()
    assert.deepEqual(output.result, ["AxB AxB", [1,9,3]])
    assert.equal(run('const api = {value: 4}; return api.value;').poll().result, 4)
})

test("large non-ASCII results and partial UTF-8 writes fit the host watchdog", () => {
    const result = run(`
        const target = new Uint8Array(4)
        const part = new TextEncoder().encodeInto("😀x", target)
        return [part.read, part.written, new TextDecoder().decode(target), "界".repeat(1048576)]
    `).poll()
    assert.deepEqual(result.result, [2, 4, "😀", "界".repeat(1048576)])
})

test("compiling a plugin never executes its code", () => {
    const source = 'throw new Error("plugin ran"); const n: number = 1'
    const response = isolate(compiler, { files: { "index.ts": source }, module: false }).poll()
    assert.doesNotMatch(response.result["index.ts"], /: number/)
    assert.match(response.result["index.ts"], /plugin ran/)
})

test("service contracts require finite types and asynchronous methods", () => {
    const compile = source => isolate(compiler, {
        files: { "index.ts": source }, module: true,
        services: { echo: { source: "index.ts", interface: "Echo" } }
    }).poll()
    const api = "export interface Echo { echo(input: Message): Promise<Message> }"
    const valid = compile("interface Message { text: string } " + api)
    const method = valid.contracts.echo.methods.echo
    assert.deepEqual(method.parameters.required, ["text"])
    assert.deepEqual(method.returns, method.parameters)
    assert.ok(compile("interface Message { child: Message } " + api).error)
    assert.ok(compile("interface Echo { echo(): string }").error)
    const hooks = "interface Echo { readonly myHook: AsyncIterable<{text: string}> }"
    const observer = compile(hooks)
    assert.deepEqual(observer.contracts.echo.hooks.myHook.data.required, ["text"])
    assert.ok(compile(hooks.replace("readonly myHook", "myHook")).error)
    for (const member of ["not_camel", "Upper", "$invalid", '"dash-case"', "constructor", "then"]) {
        assert.ok(compile(hooks.replace("myHook", member)).error)
        assert.ok(compile("interface Echo { " + member + "(): Promise<void> }").error)
        assert.ok(compile("interface Echo { run(input: {" + member + ": string}): Promise<void> }").error)
    }
    assert.ok(compile(hooks.replace("text: string", "cb: () => void")).error)
})

test("RPC aliases preserve closed tagged and exclusive variants for inputs and results", () => {
    const compile = type => isolate(compiler, {
        files: { "index.ts": "type Payload = " + type + "; interface Echo { echo(input: Payload): Promise<Payload> }" },
        module: true, services: { echo: { source: "index.ts", interface: "Echo" } }
    }).poll()
    const method = compile('{ kind:"file"; value:AssetURL } | { kind:"data"; value:Blob }').contracts.echo.methods.echo
    assert.deepEqual(method.returns, method.parameters)
    assert.equal(method.parameters.oneOf[0].properties.kind.const, "file")
    assert.equal(method.parameters.oneOf[0].properties.value.format, "asset-url")
    assert.equal(method.parameters.oneOf[1].properties.value.format, "blob")
    assert.equal(compile("{string:string}|{asset:AssetURL}|{path:PathURL}|{blob:Blob}").contracts.echo.methods.echo.returns.oneOf.length, 4)
    for (const bad of ["{a?:string}|{b?:string}", "{id:string}|{id:number}", "{a:string}|{b:number,a?:string}",
        '{kind:"x"}|{kind:"x"}', "string|number", "Payload|{ok:true}", "Blob|{text:string}"])
        assert.ok(compile(bad).error, bad)
})

for (const client of ['api.Actions.stub("fixture")', 'await api.Skills.open("source")'])
test("Code Mode binary round trip via " + client, () => {
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: { source: { service: "fixture", methods: [{ name: "echo" }] } },
        code: `const client = ${client}
            const output = await client.echo({blob:new Blob([new Uint8Array([0,128,255])],{type:"application/octet-stream"})})
            return [output.blob.type, (await output.blob.bytes()).toBase64()]`
    })
    const first = vm.poll()
    assert.equal(first.error, undefined)
    const request = first.requests[0]
    assert.deepEqual(request.args.blob, { $minirpBinary: "blob", type:"application/octet-stream", base64:"AID/" })
    vm.reply(request.id, request.args)
    const last = vm.poll()
    assert.equal(last.error, undefined)
    assert.deepEqual(last.result, ["application/octet-stream", "AID/"])
})

test("PsychoScript consumes stream fields and closes iterators on break", () => {
    const url = "minirp://hooks/test.source/my-hook"
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: { source: { service: "fixture", methods: [{name:"ping"}], hooks: {myHook:url} } },
        code: `const stub = api.Actions.stub("fixture")
            if (Object.hasOwn(api.Hooks, "open")) throw new Error("Unexpected URL reader")
            if (await stub.myHook.current() !== undefined) throw new Error("Unexpected state")
            const next = stub.myHook.next()
            await stub.ping()
            const result = [await next]
            for await (const value of api.Hooks.stateFlow(stub.myHook)) {
                result.push(value)
                break
            }
            return result`
    })
    function readFlow(mode) {
        const batch = vm.poll()
        assert.equal(batch.flows?.[0]?.mode, mode, JSON.stringify(batch))
        assert.equal(batch.flows[0].url, url)
        return batch
    }
    vm.flow(readFlow("current").flows[0].id, false)
    const batch = readFlow("next")
    vm.reply(batch.requests[0].id, null)
    vm.flow(batch.flows[0].id, true, 1)
    vm.flow(readFlow("state").flows[0].id, true, 2)
    vm.flow(readFlow("close").flows[0].id, false)
    assert.deepEqual(vm.poll(), {done:true, result:[1,2]})
})

test("idle sessions restore closures and bytes without carrying old host grants", () => {
    const cell = (code, previous, skills = {}) => isolate(interpreter + "\n" + codeBootstrap,
        { code, skills, previous, persist: true })
    const blob = cell("const data = new Blob([new Uint8Array([7,8])]); return data.size").poll()
    assert.equal(blob.error, undefined)
    const restored = cell("return (await data.bytes())[1]", blob.snapshot).poll()
    assert.equal(restored.error, undefined)
    assert.equal(restored.result, 8)
    const fresh = cell("return await (await api.Skills.open('newlyActivated')).echo({})", blob.snapshot,
        { newlyActivated: { methods: [{ name: "echo" }] } }).poll()
    assert.equal(fresh.error, undefined)
    assert.equal(fresh.requests[0].name, "echo")
    const first = cell("let n = 40; const f = () => ++n; const bytes = new Uint8Array([8,9]); const call = (await api.Skills.open('probe')).invoke; return f()",
        null, { probe: { methods: [{ name: "invoke" }] } }).poll()
    assert.equal(first.error, undefined)
    assert.ok(first.snapshot)
    assert.equal(first.result, 41)
    const next = cell("return [f(), bytes[1], (await api.Ripgrep.replace({string:'ok',edits:[]})).value]", first.snapshot).poll()
    assert.equal(next.error, undefined)
    assert.deepEqual(next.result, [42, 9, "ok"])
    const revoked = cell("return await call({})", next.snapshot).poll()
    assert.match(revoked.error, /no longer available/)
    assert.equal(cell("return f()", first.snapshot).poll().result, 42)
})
