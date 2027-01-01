import { strict as assert } from "node:assert"
import { test } from "node:test"
import { parseURL } from "../../../sdk/javascript/index.js"
import { interpreter, compiler, isolate, run } from "../test-fixture.mjs"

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
        ["skill", "minirp://skills/7tools/Reports2"],
        ["asset", "minirp://assets/example..reports/guide"],
        ["hook", "minirp://hooks/minirp.app/workspace-shell-jobs"],
        ["skill", "minirp://skills/minirp.base/Search"],
        ["web", "HTTPS://Fixture.Invalid:443/v1?workspace=qa"],
    ]
    const invalid = [
        ["skill", "minirp://skills/minirp.api/assets"],
        ["skill", "minirp://skills/example_reports/Reports"],
        ["skill", "minirp://skills/Example.reports/Reports"],
        ["asset", "minirp://assets/.example/guide"],
        ["asset", "minirp://assets/example./guide"],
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

test("plugin source compiles without duplicating declarations in TypeScript", () => {
    const files = {
        "index.mts": 'globalThis.skills = { Echo: { async echo({text}: {text: string}) { return {text} } } }',
        "util.ts": 'export const prefix: string = "msg"'
    }
    const result = isolate(compiler, { files, module: true }).poll()
    assert.deepEqual(Object.keys(result.result), Object.keys(files))
    assert.match(result.result["index.mts"], /globalThis\.skills/)
    assert.doesNotMatch(result.result["index.mts"], /: string/)
    const invalid = isolate(compiler, { files: { "bad.ts": "const invalid =" }, module: true }).poll()
    assert.match(invalid.error, /bad\.ts/)
})
