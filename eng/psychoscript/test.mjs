import { strict as assert } from "node:assert"
import { readFileSync } from "node:fs"
import { createContext, runInContext } from "node:vm"
import { brotliDecompressSync } from "node:zlib"
import { test } from "node:test"
import { parseURL } from "../../sdk/javascript/index.js"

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

test("Code Mode and the plugin SDK parse the same structured URLs", () => {
    const id = "a1234567-8910-4abc-8def-112233445566"
    const cases = [
        ["asset", "minirp://assets/minirp.attachments/A18_f5"],
        ["asset", "minirp://assets/minirp.knowledge/facts.entry-a"],
        ["container", "minirp://containers/" + id],
        ["path", "minirp://files/" + id],
        ["path", "minirp://files/" + id + "/templates%2Fchat.library"],
        ["path", "minirp://files/" + id + "/"],
        ["skill", "minirp://skills/minirp.api/Skills"],
        ["hook", "minirp://hooks/minirp.app/workspace-shell-jobs"],
        ["action", "minirp://actions/minirp.base/search-full"],
        ["web", "HTTPS://Fixture.Invalid:443/v1?workspace=qa"],
    ]
    const invalid = [
        ["skill", "minirp://skills/minirp.api/assets"],
        ["asset", "minirp://hooks/minirp.app/on-chat"],
        ["asset", "minirp://assets/minirp.app/%2e%2e"],
        ["asset", "minirp://assets/minirp.app/guide#part"],
        ["container", "minirp://containers/00000000-0000-0000-0000-000000000000"],
        ["path", "minirp://files/" + id + "/templates%2F..%2Fother"],
        ["path", "minirp://files/" + id + "/templates%2fchat.library"],
        ["web", "https://@fixture.invalid/v1"],
        ["web", "https:///fixture.invalid/v1"],
        ["web", "https://fixture.invalid/%x0"],
    ]
    const expected = cases.map(([type, text]) => {
        const parsed = parseURL(text, type)
        assert.ok(Object.isFrozen(parsed))
        return parsed
    })
    for (const [type, text] of invalid) assert.throws(() => parseURL(text, type))
    const result = run(`
        let rejected = 0;
        for (const [type, text] of ${JSON.stringify(invalid)}) {
            try { parseURL(text, type); } catch { rejected++; }
        }
        return { rejected, values: ${JSON.stringify(cases)}.map(([type, text]) => {
            const value = parseURL(text, type);
            if (!Object.isFrozen(value)) throw new Error("Expected an immutable URL.");
            return value;
        }) };
    `).poll()
    assert.equal(result.error, undefined)
    assert.deepEqual(result.result, { rejected: invalid.length, values: expected })
})

test("Code Mode disposes resources at block and cell exit without losing lexical bindings", () => {
    const source = interpreter + "\n" + codeBootstrap
    const execute = (code, previous) => isolate(source, { code, skills: {}, previous, persist: true }).poll()
    const state = execute(`
        const closed = [];
        await using outer = { async [Symbol.asyncDispose]() { closed.push("outer"); } };
        {
            using inner = { [Symbol.dispose]() { closed.push("inner"); } };
            if (!inner) throw new Error("missing binding");
        }
        closed;
    `)
    assert.equal(state.error, undefined)
    assert.deepEqual(state.result, ["inner", "outer"])
    assert.ok(state.snapshot)
    const restored = execute(`
        const repeated = closed.slice();
        try { closed = []; } catch (error) { return [error.name, repeated]; }
        throw new Error("The restored const accepted a write.");
    `, state.snapshot)
    assert.equal(restored.error, undefined)
    assert.deepEqual(restored.result, ["TypeError", ["inner", "outer"]])
})

test("resource scopes match native disposal across seeded control-flow transitions", async () => {
    const AsyncFunction = (async function () {}).constructor
    const cases = new Set()
    for (let seed = 0; seed < 48; seed++) {
        const flags = Array.from({ length: 3 }, (_, index) => (seed * (index + 5) + index) % 9)
        const exit = ["continue", "break", "return log", 'throw "body"'][seed % 4]
        cases.add(exit)
        const code = `
            const log = [];
            function resource(id, flags) {
                if (flags === 0) return null;
                return {
                    [Symbol.dispose]() { log.push(id); if (flags % 3 === 0) throw id; },
                    async [Symbol.asyncDispose]() { await 0; log.push(id); if (flags % 3 === 0) throw id; }
                };
            }
            async function visit() {
                for (await using row of [resource("first", ${flags[0]}), resource("second", ${flags[1]})]) {
                    await using asyncItem = resource("async", ${flags[1]});
                    using syncItem = resource("sync", ${flags[2]});
                    log.push("body");
                    ${exit};
                }
            }
            try { await visit(); } catch (issue) {
                while (issue instanceof SuppressedError) { log.push(issue.error); issue = issue.suppressed; }
                log.push(issue);
            }
            return log;
        `
        const expected = await new AsyncFunction(code)()
        const actual = run(code).poll()
        assert.equal(actual.error, undefined, `seed ${seed}`)
        assert.deepEqual(actual.result, expected, `seed ${seed}`)
    }
    assert.equal(cases.size, 4)
})

test("async disposal captures the fallback method and unwinds after failed acquisition", async () => {
    const code = `
        const trace = [];
        const resource = {
            [Symbol.dispose]() {
                trace.push("fallback");
                return { get then() { trace.push("then inspected"); } };
            }
        };
        try {
            await using first = resource;
            resource[Symbol.dispose] = () => trace.push("replacement");
            await using second = { get [Symbol.asyncDispose]() { throw "acquisition"; } };
            trace.push("unreachable");
        } catch (error) { trace.push(error); }
        return trace;
    `
    const AsyncFunction = (async function () {}).constructor
    const expected = await new AsyncFunction(code)()
    const state = run(code).poll()
    assert.equal(state.error, undefined)
    assert.deepEqual(state.result, expected)
})

test("Library terminal operations release once and cannot commit a disposed scope", async () => {
    const context = createContext()
    const instantiate = runInContext(`${read("Storage/Binary.js")}\n${read("Storage/Library.js")}\ncreateStorageApi`, context)
    const asyncDispose = runInContext("Symbol.asyncDispose", context)
    let random = 20261217
    for (let sample = 0; sample < 96; sample++) {
        let phase = "closed"
        let terminal
        let writes = 0
        let closes = 0
        const schema = { scopeId: "fixture", version: 1, stores: { records: {} } }
        const { library } = instantiate(async (operation, args) => {
            await Promise.resolve()
            const method = operation.slice("library.".length)
            if (method !== "open") assert.equal(args.scopeId, schema.scopeId)
            if (method === "open") { assert.equal(phase, "closed"); phase = "open"; return schema }
            if (method === "begin") { assert.equal(phase, "open"); phase = "active"; return null }
            if (method === "put") { assert.equal(phase, "active"); writes++; return args.key }
            if (method === "commit" || method === "abort") {
                assert.equal(phase, "active"); phase = "ended"; terminal = method; return schema
            }
            if (method === "close") { assert.equal(phase, "ended"); phase = "closed"; closes++; return null }
            throw new Error(`Unexpected Library request: ${operation}`)
        }, { add: () => assert.fail("An explicit scope installed an idle timer."), delete() {} })
        const edit = await library.transform("fixture")
        random = (Math.imul(random, 1664525) + 1013904223) >>> 0
        const count = random % 8
        const put = Array.from({ length: count }, (_, index) => edit.put("records", index, index))
        const finish = random % 7 < 3
        const first = finish ? edit.finish() : edit[asyncDispose]()
        const later = [edit.finish(), edit[asyncDispose](), edit.finish()]
        const results = await Promise.allSettled([first, ...later, ...put])
        assert.equal(terminal, finish ? "commit" : "abort", `seed ${sample}`)
        assert.equal(writes, count)
        assert.equal(closes, 1)
        assert.equal(phase, "closed")
        assert.deepEqual(results.map(item => item.status), ["fulfilled", finish ? "fulfilled" : "rejected",
            "fulfilled", finish ? "fulfilled" : "rejected", ...put.map(() => "fulfilled")])
    }
})

test("Library URL keys are exact keys and cursor continuation captures a detached key", async () => {
    const context = createContext()
    const instantiate = runInContext(`${read("Storage/Binary.js")}\n${read("Storage/Library.js")}\ncreateStorageApi`, context)
    const schema = { scopeId: "fixture", version: 1, stores: { pages: {} } }
    const address = { type: "web", href: "https://fixture.invalid/page" }
    const scans = []
    const { library } = instantiate(async (operation, args) => {
        switch (operation) {
            case "library.open": return schema
            case "library.begin": return null
            case "library.count":
                assert.deepEqual(JSON.parse(JSON.stringify(args.options.only)), address)
                return 1
            case "library.scan":
                scans.push(JSON.parse(JSON.stringify(args.options)))
                if (scans.length > 1) return []
                return Array.from({ length: 128 }, () => ({ key: { ...address }, primaryKey: { ...address }, value: 1 }))
            case "library.commit": return schema
            case "library.close": return null
            default: assert.fail(operation)
        }
    }, { add: () => assert.fail("Unexpected idle timer."), delete() {} })
    const db = await library.read("fixture")
    assert.equal(await db.count("pages", address), 1)
    for await (const row of db.store("pages").openCursor(address)) {
        row.key.href = "https://fixture.invalid/changed"
        row.primaryKey.href = "https://fixture.invalid/changed"
    }
    assert.equal(scans.length, 2)
    assert.deepEqual(scans[0].only, address)
    assert.deepEqual(scans[1].afterKey, address)
    assert.deepEqual(scans[1].afterPrimaryKey, address)
    await db.finish()
})

test("a disposed Library scope leaves no pending work in the next execution", () => {
    const schema = { version: 1, scopeId: "fixture", stores: { notes: {} } }
    const reply = { open: schema, begin: null, scan: [], abort: null, close: null }
    function execute(code, previous) {
        const vm = isolate(interpreter + "\n" + codeBootstrap, { code, skills: {}, previous, persist: true })
        for (let call = 0; call < 32; call++) {
            const state = vm.poll()
            if (state.done) return state
            assert.ok(state.requests?.length)
            for (const request of state.requests) {
                assert.ok(Object.hasOwn(reply, request.name), request.name)
                vm.reply(request.id, reply[request.name])
            }
        }
        assert.fail("The Library requests did not settle")
    }
    const previous = execute(`
        await using db = await api.Library.read("fixture");
        return (await db.getAll("notes")).length;
    `)
    assert.equal(previous.result, 0)
    assert.ok(previous.snapshot)
    const next = execute(`
        await using second = await api.Library.read("different-library");
        return (await second.getAll("notes")).length;
    `, previous.snapshot)
    assert.equal(next.error, undefined)
    assert.equal(next.result, 0)
})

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
    const typed = compile('interface Echo { echo(input: {url: TypedURL<"asset">}): Promise<TypedURL<"web">> }')
        .contracts.echo.methods.echo
    assert.deepEqual(typed.parameters.properties.url, {type:"object", format:"typed-url", kind:"asset"})
    assert.deepEqual(typed.returns, {type:"object", format:"typed-url", kind:"web"})
    assert.ok(compile('interface Echo { echo(): Promise<TypedURL<"unknown">> }').error)
    assert.ok(compile("interface Message { child: Message } " + api).error)
    assert.ok(compile("interface Echo { echo(): string }").error)
    const stream = compile(`interface Echo { echo(input: {count: number}): globalThis.AsyncIterable<{item: number}> }
      class Service {
        async *echo(input: {count: number}): AsyncGenerator<{item: number}, void, void> {
          for (let item = 0; item < input.count; item++) yield {item}
        }
      }`)
    assert.equal(stream.error, undefined)
    assert.equal(stream.contracts.echo.methods.echo.kind, "stream")
    assert.deepEqual(stream.contracts.echo.methods.echo.returns.required, ["item"])
    assert.ok(compile("interface Echo { echo(): Promise<Promise<number>> }").error)
    assert.ok(compile("interface Echo { echo(): Promise<AsyncIterable<number>> }").error)
    const hooks = "interface Echo { readonly myHook: HookField<{text: string}> }"
    const observer = compile(hooks)
    assert.deepEqual(observer.contracts.echo.hooks.myHook.data.required, ["text"])
    assert.ok(compile(hooks.replace("readonly myHook", "myHook")).error)
    for (const member of ["not_camel", "Upper", "$invalid", '"dash-case"', "constructor", "then"]) {
        assert.ok(compile(hooks.replace("myHook", member)).error)
        assert.ok(compile("interface Echo { " + member + "(): Promise<void> }").error)
        assert.ok(compile("interface Echo { run(input: {" + member + ": string}): Promise<void> }").error)
    }
    for (const member of ["activate", "activateSkill"]) {
        assert.ok(compile(hooks.replace("myHook", member)).error)
        assert.ok(compile("interface Echo { " + member + "(): Promise<void> }").error)
    }
    for (const parameter of ["Input", "input_value", "$input", "constructor"]) {
        assert.match(compile(`interface Echo { echo(${parameter}: {text: string}): Promise<void> }`).error,
            /camelCase RPC parameter name/)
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
    assert.equal(method.parameters.oneOf[0].properties.value.format, "typed-url")
    assert.equal(method.parameters.oneOf[0].properties.value.kind, "asset")
    assert.equal(method.parameters.oneOf[1].properties.value.format, "blob")
    assert.equal(compile("{string:string}|{asset:AssetURL}|{path:PathURL}|{blob:Blob}").contracts.echo.methods.echo.returns.oneOf.length, 4)
    for (const bad of ["{a?:string}|{b?:string}", "{id:string}|{id:number}", "{a:string}|{b:number,a?:string}",
        '{kind:"x"}|{kind:"x"}', "string|number", "Payload|{ok:true}", "Blob|{text:string}"])
        assert.ok(compile(bad).error, bad)
})

for (const client of ['api.Actions.stub(parseURL("minirp://actions/test.source/fixture", "action"))', 'await api.Skills.open("source")'])
test("Code Mode binary round trip via " + client, () => {
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: { source: { service: parseURL("minirp://actions/test.source/fixture", "action"), methods: [{ name: "echo" }] } },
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
        skills: { source: { service: parseURL("minirp://actions/test.source/fixture", "action"), methods: [{name:"ping"}], hooks: {myHook:url} } },
        code: `const stub = api.Actions.stub(parseURL("minirp://actions/test.source/fixture", "action"))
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
        if (mode !== "close") assert.deepEqual(batch.flows[0].source, {type: "hook", href: url})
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

test("Flow readers remain closed on repeated next and return after EOF", () => {
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: { source: { service: parseURL("minirp://actions/test.source/fixture", "action"), methods: [], hooks: {changed:"minirp://hooks/test.source/changed"} } },
        code: `const flow = api.Hooks.stateFlow(api.Actions.stub(parseURL("minirp://actions/test.source/fixture", "action")).changed);
            const reader = flow[Symbol.asyncIterator]();
            const first = await reader.next();
            return [first.done, (await reader.next()).done, (await reader.return()).done];`
    })
    const [first] = vm.poll().flows
    assert.equal(first.mode, "state")
    vm.flow(first.id, false, undefined, true)
    assert.deepEqual(vm.poll(), {done:true, result:[true, true, true]})
})

test("Library.watch projects its own typed Flow descriptor", () => {
    const href = "minirp://assets/test.source/records";
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: {},
        code: `const flow = api.Library.watch(parseURL(${JSON.stringify(href)}, "asset"));
            try { api.Library.watch(${JSON.stringify(href)}); throw new Error("Accepted text"); }
            catch (error) { if (!(error instanceof TypeError)) throw error; }
            for await (const item of flow) return item.kind;`
    })
    const [request] = vm.poll().flows
    assert.equal(request.mode, "shared")
    assert.deepEqual(request.source, { type:"library", url:{type:"asset", href} })
    vm.flow(request.id, true, {kind:"invalidate", url:{type:"asset", href}, revision:"1"})
    const [closing] = vm.poll().flows
    assert.equal(closing.mode, "close")
    vm.flow(closing.id, false)
    assert.deepEqual(vm.poll(), {done:true, result:"invalidate"})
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

test("Code Mode rejects an active Library scope before writing a snapshot", () => {
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: {}, persist: true,
        code: 'const leaked = await api.Library.read("fixture"); return true;'
    })
    const [opening] = vm.poll().requests
    assert.equal(opening.name, "open")
    vm.reply(opening.id, { scopeId: "fixture", stores: { notes: {} } })
    const [begin] = vm.poll().requests
    assert.equal(begin.name, "begin")
    vm.reply(begin.id, null)
    const result = vm.poll()
    assert.equal(result.done, true)
    assert.match(result.error, /Release every Library scope/)
    assert.equal(result.snapshot, undefined)
})

test("The host aborts a Code Mode cell while its Action is pending", () => {
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: { Probe: { methods: [{name: "invoke"}] } }, persist: true,
        executionInfo: {execution:"first"},
        code: `const signal = api.Harness.signal;
            if (signal.aborted || signal.reason || signal !== api.Harness.signal)
                throw new Error("Invalid execution signal.");
            signal.throwIfAborted();
            await (await api.Skills.open("Probe")).invoke({});
            return "unexpected result";`
    })
    const [action] = vm.poll().requests
    assert.equal(action.name, "invoke")
    vm.abort()
    const result = vm.poll()
    assert.equal(result.done, true)
    assert.match(result.error, /abort|cancel/i)
    assert.equal(result.snapshot, undefined)
    assert.throws(() => vm.reply(action.id, null), /Unknown tool call result/)
})

test("Code Mode checkpoints keep ordinary data and reject reachable Execution resources", () => {
    const cell = code => isolate(interpreter + "\n" + codeBootstrap, {
        skills: {}, persist: true, executionInfo: {execution:"fixture"}, code
    }).poll()
    const data = cell("const aborted = api.Harness.signal.aborted; return aborted;")
    assert.equal(data.error, undefined)
    assert.equal(data.result, false)
    assert.ok(data.snapshot)
    for (const value of ["api.Harness.signal", "new Promise(() => {})", "(async function* () { yield 1; })()"]) {
        const attempt = cell("const kept = " + value + "; return true;")
        assert.match(attempt.error, /Execution-bound resources cannot be saved/)
        assert.equal(attempt.snapshot, undefined)
    }
})
