import { strict as assert } from "node:assert"
import { test } from "node:test"
import { createContext, runInContext } from "node:vm"
import { interpreter, codeBootstrap, poll, isolate, run } from "../test-fixture.mjs"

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
        return poll(evaluate, run)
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
    const result = poll(next, "next")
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
