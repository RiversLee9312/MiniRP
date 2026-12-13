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
    return isolate(interpreter + "\n" + read("CodeModeBootstrap.js"), {
        code, skills: { probe: { methods: [{ name: "invoke" }] } }
    })
}

test("the V8 bundles work without ICU property escapes", () => {
    for (const script of [interpreter, compiler]) assert.doesNotMatch(script, /\\[pP]\{/)
})

test("PsychoScript awaits host functions without exposing host globals", () => {
    const vm = run(`
        interface Result { text: string }
        const answer: Result = await skills.probe.invoke({ key: "你好" })
        return [answer.text, typeof require, typeof fetch, typeof globalThis, typeof __minirp]
    `)
    const request = vm.poll().requests[0]
    assert.deepEqual(request.args, { key: "你好" })
    vm.reply(request.id, { text: "ok" })
    assert.deepEqual(vm.poll().result, ["ok", "undefined", "undefined", "undefined", "undefined"])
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
    assert.ok(compile(hooks.replace("text: string", "cb: () => void")).error)
})

test("PsychoScript consumes stream fields and closes iterators on break", () => {
    const url = "minirp://hooks/test.source/my-hook"
    const vm = isolate(interpreter + "\n" + read("CodeModeBootstrap.js"), {
        skills: { source: { service: "fixture", methods: [{name:"ping"}], hooks: {myHook:url} } },
        code: `const stub = actions.stub("fixture")
            if (await stub.myHook.current() !== undefined) throw new Error("Unexpected state")
            const next = stub.myHook.next()
            await stub.ping()
            const result = [await next]
            for await (const value of hooks.stateFlow(stub.myHook)) {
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
