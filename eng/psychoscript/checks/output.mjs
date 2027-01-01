import { strict as assert } from "node:assert"
import { test } from "node:test"
import { interpreter, codeBootstrap, isolate, run } from "../test-fixture.mjs"

test("exec captures throws, rethrows and rejections without changing catch, finally or result semantics", () => {
    const outcome = run(`
        let done = 0;
        try { try { throw new RangeError("first"); } finally { done++; } } catch { done++; }
        try { try { throw "second"; } catch (problem) { throw problem; } } catch { done++; }
        try { null.value; } catch { done++; }
        await Promise.reject(new Error("rejected")).catch(() => done++);
        try { await (async () => { throw new Error("async"); })(); } catch { done++; }
        return done;
    `).poll()
    assert.equal(outcome.error, undefined)
    assert.equal(outcome.result, 6)
    assert.deepEqual(outcome.thrown.map(issue => issue.name), ["RangeError", "ThrownValue", "ThrownValue", "TypeError", "Error", "Error"])
    assert.deepEqual(outcome.thrown.filter(issue => issue.name !== "TypeError").map(issue => issue.message),
        ["first", "second", "second", "rejected", "async"])
    assert.equal(run("return 42;").poll().thrown, undefined)
})

test("exec never serializes a caught object or calls its accessors", () => {
    const outcome = run(`
        let reads = 0;
        try { throw { get message() { reads++; }, privateData: "private" }; } catch {}
        try { throw new Error("token=secret-value"); } catch {}
        try { throw new Error("safe\\n    at private"); } catch {}
        return reads;
    `).poll()
    assert.equal(outcome.result, 0)
    assert.deepEqual(outcome.thrown.map(issue => issue.message), ["Non-primitive value.", "[redacted]", "safe"])
    const failure = run('try { throw "handled"; } catch {} throw new Error("token=secret-value");').poll()
    assert.equal(failure.error, "[redacted]")
    assert.deepEqual(failure.thrown.map(issue => issue.message), ["handled", "[redacted]"])
    assert.equal(run('throw { privateData: "private" };').poll().error, "Uncaught non-primitive value.")
})

test("exec counts each failing disposer once and does not count internal unwinding", () => {
    const outcome = run(`
        try {
            await using asyncItem = { async [Symbol.asyncDispose]() { throw "async"; } };
            using item = { [Symbol.dispose]() { throw new Error("sync"); } };
        } catch {}
        function drain() { throw "user"; }
        try { drain(); } catch {}
        return true;
    `).poll()
    assert.equal(outcome.result, true)
    assert.deepEqual(outcome.thrown.map(issue => issue.message), ["sync", "async", "user"])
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
