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
const guestSource = ["Vendor/guest-streams.js", "Vendor/stream-helpers.js", "Storage/Binary.js", "Patch.js", "SkillClient.js"].map(path => read(path).toString("utf8")).join("\n")
const codeBootstrap = "const __minirpPatchSource = " + JSON.stringify(guestSource) + ";\nconst __minirpLibrarySource = " + JSON.stringify(read("Storage/Library.js").toString("utf8")) + ";\n" + read("CodeModeBootstrap.js")

function isolate(source, input, sink) {
    const context = createContext({ payload: JSON.stringify(input), ...(sink ? { __minirpConsoleSink: sink } : {}) }, {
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

test("a prepared session restores only state and receives the actual execution identity", () => {
    const context = createContext({}, {
        codeGeneration: { strings: false, wasm: false }, microtaskMode: "afterEvaluate"
    })
    const evaluate = script => runInContext(script, context, { timeout: 3000 })
    evaluate(interpreter + "\n" + codeBootstrap)
    const catalog = { probe: { methods: [{ name: "invoke" }] } }
    const execute = (run, input) => {
        context.payload = JSON.stringify(input)
        evaluate(`__minirp.start(${JSON.stringify(run)},payload)`)
        return JSON.parse(evaluate(`__minirp.poll(${JSON.stringify(run)})`))
    }

    context.payload = JSON.stringify({skills: catalog, persist: true})
    assert.equal(evaluate('__minirp.prepare("reserved",payload)'), true)
    assert.throws(() => evaluate('__minirp.prepare("reserved",payload)'))
    assert.throws(() => evaluate('__minirp.poll("reserved")'))
    const state = execute("reserved", {
        skills: catalog, persist: true, runVm: true, prepared: true,
        executionInfo: {execution: "first"}, code: "const state = 42; api.Harness.execution"
    })
    assert.equal(state.error, undefined)
    assert.equal(state.result, "first")
    assert.equal(state.hot_eligible, true)

    const restored = createContext({}, {
        codeGeneration: { strings: false, wasm: false }, microtaskMode: "afterEvaluate"
    })
    const next = script => runInContext(script, restored, { timeout: 3000 })
    next(interpreter + "\n" + codeBootstrap)
    restored.payload = JSON.stringify({skills: catalog, previous: state.snapshot, persist: true})
    assert.equal(next('__minirp.prepare("next",payload)'), true)
    restored.payload = JSON.stringify({
        skills: catalog, previous: {bindings: state.snapshot.bindings}, persist: true,
        runVm: true, prepared: true,
        executionInfo: {execution: "second"}, code: "[state, api.Harness.execution]"
    })
    next('__minirp.start("next",payload)')
    const result = JSON.parse(next('__minirp.poll("next")'))
    assert.equal(result.error, undefined)
    assert.deepEqual(result.result, [42, "second"])
    assert.equal(result.hot_eligible, true)
})

test("single-encoding save preserves the actual UTF-8 byte limit and snapshot", () => {
    const context = createContext({}, {microtaskMode: "afterEvaluate"})
    const evaluate = script => runInContext(script, context, {timeout: 3000})
    evaluate(interpreter)
    evaluate(`
        globalThis.fixture = __minirpRuntime({}).experimental.session({runId:"encoding-fixture"});
        globalThis.outcome = undefined;
        fixture.eval('const value = "你😀".repeat(1000); value.length').then(x => outcome = x);
    `)
    assert.equal(evaluate("outcome.ok"), true)
    evaluate(`
        globalThis.encodes = 0;
        const BaseEncoder = TextEncoder;
        globalThis.TextEncoder = class extends BaseEncoder {
            encode(value) { encodes++; return super.encode(value); }
        };
        globalThis.saved = fixture.minirpSave({maxBytes:4 * 1024 * 1024});
    `)
    assert.equal(evaluate("encodes"), 1)
    assert.equal(evaluate("JSON.stringify(saved.snapshot)"), evaluate("new TextDecoder().decode(saved.bytes)"))
    const bytes = evaluate("saved.bytes.byteLength")
    assert.ok(bytes > 1000)
    assert.equal(evaluate(`fixture.minirpSave({maxBytes:${bytes}}).bytes.byteLength`), bytes)
    assert.throws(() => evaluate(`fixture.minirpSave({maxBytes:${bytes - 1}})`),
        new RegExp(`state takes ${bytes} bytes, more than the ${bytes - 1}-byte limit`))
    evaluate(`fixture.eval('const large = "你".repeat(1400000); null').then(x => outcome = x)`)
    assert.equal(evaluate("outcome.ok"), true)
    assert.throws(() => evaluate("fixture.minirpSave({maxBytes:4 * 1024 * 1024})"),
        /state takes \d+ bytes, more than the 4194304-byte limit/)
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

test("Library finish and automatic disposal share one terminal commit", async () => {
    const context = createContext()
    const instantiate = runInContext(`${read("Storage/Binary.js")}\n${read("Storage/Library.js")}\ncreateStorageApi`, context)
    const asyncDispose = runInContext("Symbol.asyncDispose", context)
    let random = 20261217
    for (let sample = 0; sample < 96; sample++) {
        let phase = "closed"
        let terminal
        let writes = 0
        let closes = 0
        const schema = { scopeId: "fixture", version: 1, stores: { records: {} }, begun: true }
        const { library } = instantiate(async (operation, args) => {
            await Promise.resolve()
            const method = operation.slice("library.".length)
            if (method !== "open") assert.equal(args.scopeId, schema.scopeId)
            if (method === "open") { assert.equal(phase, "closed"); assert.equal(args.begin, true); phase = "active"; return schema }
            if (method === "put") { assert.equal(phase, "active"); writes++; return args.key }
            if (method === "commit" || method === "abort") {
                assert.equal(phase, "active"); assert.equal(args.close, true); phase = "closed"; terminal = method; closes++; return { ...schema, closed: true }
            }
            throw new Error(`Unexpected Library request: ${operation}`)
        })
        const edit = await library.transform("fixture")
        random = (Math.imul(random, 1664525) + 1013904223) >>> 0
        const count = random % 8
        const put = Array.from({ length: count }, (_, index) => edit.put("records", index, index))
        const finish = random % 7 < 3
        const first = finish ? edit.finish() : edit[asyncDispose]()
        const later = [edit.finish(), edit[asyncDispose](), edit.finish()]
        assert.equal(edit.finish, edit[asyncDispose])
        assert.ok(later.every(value => value === first))
        const results = await Promise.allSettled([first, ...later, ...put])
        assert.equal(terminal, "commit", `seed ${sample}`)
        assert.equal(writes, count)
        assert.equal(closes, 1)
        assert.equal(phase, "closed")
        assert.ok(results.every(item => item.status === "fulfilled"))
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
            case "library.open": assert.equal(args.begin, true); return { ...schema, begun: true }
            case "library.count":
                assert.deepEqual(JSON.parse(JSON.stringify(args.options.only)), address)
                return 1
            case "library.scan":
                scans.push(JSON.parse(JSON.stringify(args.options)))
                if (scans.length > 1) return []
                return Array.from({ length: 128 }, () => ({ key: { ...address }, primaryKey: { ...address }, value: 1 }))
            case "library.commit": assert.equal(args.close, true); return { ...schema, closed: true }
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

test("Library terminal receipts fall back to the legacy protocol and preserve failure cleanup", async () => {
    const context = createContext()
    const instantiate = runInContext(`${read("Storage/Binary.js")}\n${read("Storage/Library.js")}\ncreateStorageApi`, context)
    const asyncDispose = runInContext("Symbol.asyncDispose", context)
    for (const terminal of ["commit", "dispose", "failed"]) {
        let phase = "closed"
        const actions = []
        const schema = { scopeId: "fixture", version: 1, stores: { records: {} } }
        const { library, assertIdle } = instantiate(async (operation, args) => {
            const method = operation.slice("library.".length)
            actions.push(method)
            if (method === "open") { assert.equal(args.begin, true); phase = "open"; return schema }
            if (method === "begin") { assert.equal(phase, "open"); phase = "active"; return null }
            if (method === "put") { assert.equal(phase, "active"); throw new Error("write failed") }
            if (method === "commit" || method === "abort") {
                assert.equal(args.close, true); phase = "ended"; return method === "commit" ? schema : null
            }
            if (method === "close") { assert.equal(phase, "ended"); phase = "closed"; return null }
            assert.fail(operation)
        })
        const edit = await library.transform("fixture")
        assert.equal(edit.finish, edit[asyncDispose])
        if (terminal === "commit") await edit.finish()
        else if (terminal === "dispose") await edit[asyncDispose]()
        else {
            await assert.rejects(edit.put("records", {}, "key"), /write failed/)
            await assert.rejects(edit.finish(), /write failed/)
        }
        assert.equal(edit.finish(), edit[asyncDispose]())
        assert.deepEqual(actions, terminal === "failed" ? ["open", "begin", "put", "abort", "close"] :
            ["open", "begin", "commit", "close"])
        assert.equal(phase, "closed")
        assertIdle()
    }
})

test("a disposed Library scope leaves no pending work in the next execution", () => {
    const schema = { version: 1, scopeId: "fixture", stores: { notes: {} } }
    const reply = { open: schema, begin: null, scan: [], commit: schema, close: null }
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

test("The real guest supports standard Web Streams, BYOB and split UTF-8", () => {
    const result = run(`
        const first = Symbol("fixture"), second = Symbol("fixture");
        const keys = {[first]: 1, [second]: 2};
        const text = ReadableStream.from([new Uint8Array([228]), new Uint8Array([184, 173])])
            .pipeThrough(new TextDecoderStream());
        const received = [];
        await text.pipeTo(new WritableStream({write(chunk) { received.push(chunk); }}));
        const byob = new ReadableStreamBYOBReader(new ReadableStream({type:"bytes", start(c) { c.enqueue(new Uint8Array([1,2,3])); c.close(); }}));
        const read = await byob.read(new Uint8Array(8));
        const end = await byob.read(new Uint8Array(8));
        byob.releaseLock();
        return [keys[first], keys[second], Symbol.for("fixture") === Symbol.for("fixture"), received.join(""), Array.from(read.value), end.done];
    `).poll()
    assert.equal(result.error, undefined)
    assert.deepEqual(result.result, [1, 2, true, "中", [1, 2, 3], true])
})

test("Deno stream helpers work within the guest", () => {
    const result = run(`
        const text = await toText(ReadableStream.from([new Uint8Array([228]), new Uint8Array([184,173])]));
        const emoji = await toText(ReadableStream.from(["\\ud83d", "\\ude00"]).pipeThrough(new TextEncoderStream()));
        const json = await toJson(ReadableStream.from(['{"value":', '2}']));
        const bytes = await toArrayBuffer(ReadableStream.from([new Uint8Array([1]), new Uint8Array([2,3])]));
        const lines = [];
        for await (const line of ReadableStream.from(["one\\r", "\\ntwo\\nthree"]).pipeThrough(new TextLineStream())) lines.push(line);
        return {text,emoji,json,bytes:Array.from(new Uint8Array(bytes)),lines};
    `).poll()
    assert.equal(result.error, undefined)
    assert.deepEqual(result.result, {text:"中",emoji:"😀",json:{value:2},bytes:[1,2,3],lines:["one","two","three"]})
})

test("Symbol keys restore across guest cells while active streams cannot be checkpointed", () => {
    const first = isolate(interpreter + "\n" + codeBootstrap, {persist:true,skills:{},code:`
        const symbol = Symbol("fixture"), registered = Symbol.for("registered-fixture");
        const values = {[symbol]: 7, [registered]: 9};
        return true;
    `}).poll();
    assert.equal(first.error, undefined);
    const resumed = isolate(interpreter + "\n" + codeBootstrap, {persist:true,skills:{},previous:first.snapshot,code:`
        return [values[symbol], values[Symbol.for("registered-fixture")], registered === Symbol.for("registered-fixture"), symbol !== Symbol("fixture")];
    `}).poll();
    assert.equal(resumed.error, undefined);
    assert.deepEqual(resumed.result, [7,9,true,true]);
    const active = isolate(interpreter + "\n" + codeBootstrap, {persist:true,skills:{},code:`
        const stream = new ReadableStream({pull(controller) { controller.enqueue("pending"); }});
        return true;
    `}).poll();
    assert.match(active.error, /Execution-bound resources cannot be saved/);
})

test("Transferred buffers and their detached views preserve their state across cells", () => {
    const first = isolate(interpreter + "\n" + codeBootstrap, {persist:true,skills:{},code:`
        const bytes = new Uint8Array([1,2,3]);
        const view = new DataView(bytes.buffer);
        const original = bytes.buffer;
        const transferred = original.transfer();
        return [original.detached, Array.from(new Uint8Array(transferred))];
    `}).poll();
    assert.equal(first.error, undefined);
    assert.deepEqual(first.result,[true,[1,2,3]]);
    const resumed = isolate(interpreter + "\n" + codeBootstrap, {persist:true,skills:{},previous:first.snapshot,code:`
        return [bytes.buffer === original, original.detached, bytes.length, view.buffer === original, Array.from(new Uint8Array(transferred))];
    `}).poll();
    assert.equal(resumed.error, undefined);
    assert.deepEqual(resumed.result,[true,true,0,true,[1,2,3]]);
})

test("Assets use the same stream API for reads, copies, manual close and automatic disposal", () => {
    const vm = isolate(interpreter + "\n" + codeBootstrap, {persist:true,skills:{},code:`
        await using source = await api.Assets.openRead("fixture-source");
        await using destination = await api.Assets.openWrite("fixture-destination");
        if (source.close !== source[Symbol.asyncDispose] || destination.close !== destination[Symbol.asyncDispose]) throw new Error("Disposal differs from close");
        await source.body.pipeTo(destination);
        return true;
    `})
    const calls = [];
    let pulled = false;
    for (;;) {
        const state = vm.poll();
        if (state.done) {
            assert.equal(state.error, undefined);
            assert.equal(state.result, true);
            break;
        }
        assert.ok(state.requests.length);
        for (const request of state.requests) {
            calls.push(request.name);
            let reply = null;
            if (request.name === "assets.openRead") reply = {handle:"fixture", name:"file", mimeType:"text/plain", length:3};
            if (request.name === "assets.pull" && !pulled) { pulled = true; reply = "YWJj"; }
            if (request.name === "assets.writeChunk") assert.equal(request.args.base64, "YWJj");
            vm.reply(request.id, reply);
        }
    }
    assert.equal(calls.filter(name => name === "assets.writeCommit").length, 1);
    assert.equal(calls.filter(name => name === "assets.close").length, 1);
})

test("Asset writer abort discards the staged bytes without committing", () => {
    const vm = isolate(interpreter + "\n" + codeBootstrap, {persist:true,skills:{},code:`
        const stream = await api.Assets.openWrite("fixture");
        const writer = stream.getWriter();
        await writer.write(new Uint8Array([1,2,3]));
        await writer.abort();
        writer.releaseLock();
        let rejected = false;
        try { await stream.close(); } catch (error) { rejected = true; }
        return rejected;
    `})
    const calls = [];
    for (;;) {
        const state = vm.poll();
        if (state.done) {
            assert.equal(state.error, undefined);
            assert.equal(state.result, true);
            break;
        }
        assert.ok(state.requests.length);
        for (const request of state.requests) {
            calls.push(request.name);
            vm.reply(request.id, null);
        }
    }
    assert.deepEqual(calls, ["assets.writeStart", "assets.writeChunk", "assets.writeAbort"]);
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
    const assetObserver = compile("interface Echo { readonly changed: HookField<AssetChangedEvent> }")
    const assetEvent = assetObserver.contracts.echo.hooks.changed.data
    assert.deepEqual(assetEvent.properties.reason.enum, ["write", "invalidate"])
    assert.equal(assetEvent.properties.source.kind, "hook")
    assert.deepEqual(compile('interface Echo { readonly status: HookField<"ready" | "waiting"> }').contracts.echo.hooks.status.data,
        {type:"string", enum:["ready","waiting"]})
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

test("Code Mode console output reports explicit channels and complete multiline text immediately", () => {
    const events = []
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: {}, code: `
            console.log("line1\\nline2");
            console.info("[warn] literal");
            console.debug("debug text");
            console.warn("warn text");
            console.error("error text");
            console.assert(false, "assert", "failed");
            console.assert(true, "hidden");
            console.trace("trace text");
            console.group("group text");
            console.groupEnd();
            console.count("hits");
            console.log("tail\\nnext");
            return 3;
        `
    }, (stderr, text) => events.push([stderr, text]))
    const state = vm.poll()
    assert.equal(state.result, 3)
    assert.equal(state.resultUndefined, undefined)
    assert.deepEqual(events, [
        [false, "line1\nline2"],
        [false, "[warn] literal"],
        [false, "[debug] debug text"],
        [true, "[warn] warn text"],
        [true, "[error] error text"],
        [true, "[error] Assertion failed: assert failed"],
        [true, "[error] Trace: trace text"],
        [false, "group text"],
        [false, "hits: 1"],
        [false, "tail\nnext"],
    ])
})

test("Code Mode console output arrives while synchronous guest code is still running", () => {
    const events = []
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: {}, code: `
            console.log("before");
            return 1;
        `
    }, (stderr, text) => events.push(text))
    assert.deepEqual(events, ["before"])
    assert.equal(vm.poll().done, true)
})

test("Code Mode completion distinguishes undefined from null, false, zero and empty text", () => {
    const cases = [
        ["return null;", "value", null],
        ["return false;", "value", false],
        ["return 0;", "value", 0],
        ["return '';", "value", ""],
        ["const x = 2; x * 3", "value", 6],
        ["return;", "undefined", true],
        ["return undefined;", "undefined", true],
        ["const only = 1;", "undefined", true],
    ]
    for (const [code, kind, expected] of cases) {
        const state = isolate(interpreter + "\n" + codeBootstrap, {skills: {}, code}).poll()
        assert.equal(state.error, undefined, code)
        assert.equal(state.resultUndefined === true, kind === "undefined", code)
        if (kind === "undefined") assert.equal(state.result, undefined, code)
        else assert.equal(state.result, expected, code)
    }
})

test("Code Mode keeps complete values beyond the old 8 MiB output limit", () => {
    const length = 8 * 1024 * 1024 + 17
    const state = isolate(interpreter + "\n" + codeBootstrap, {
        skills: {}, persist: true,
        code: `return "x".repeat(${length});`
    }).poll()
    assert.equal(state.error, undefined)
    assert.equal(state.result.length, length)
    assert.ok(state.snapshot)
})

test("Code Mode reports an explicit resource failure instead of truncating an oversized snapshot", () => {
    const state = isolate(interpreter + "\n" + codeBootstrap, {
        skills: {}, persist: true,
        code: `const retained = "x".repeat(${5 * 1024 * 1024}); return 1;`
    }).poll()
    assert.equal(state.done, true)
    assert.match(state.error, /more than the 4194304-byte limit/)
    assert.equal(state.errorCode, "resource_exhausted")
    assert.equal(state.snapshot, undefined)
    assert.equal(state.result, undefined)
})

test("Code Mode reports cleanup failures as errors without a completion snapshot", () => {
    const state = isolate(interpreter + "\n" + codeBootstrap, {
        skills: {}, persist: true,
        code: `
            using resource = { [Symbol.dispose]() { throw new Error("cleanup boom"); } };
            return 1;
        `
    }).poll()
    assert.equal(state.done, true)
    assert.match(state.error, /cleanup boom/)
    assert.equal(state.result, undefined)
    assert.equal(state.snapshot, undefined)
})
