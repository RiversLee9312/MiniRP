import { strict as assert } from "node:assert"
import { test } from "node:test"
import { interpreter, codeBootstrap, isolate, run } from "../test-fixture.mjs"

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
