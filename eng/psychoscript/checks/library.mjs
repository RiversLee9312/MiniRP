import { strict as assert } from "node:assert"
import { test } from "node:test"
import { createContext, runInContext } from "node:vm"
import { parseURL } from "../../../sdk/javascript/index.js"
import { read, interpreter, librarySource, codeBootstrap, isolate } from "../test-fixture.mjs"

test("Library finish, cancellation and disposal arbitrate concurrent calls exactly once", async () => {
    const context = createContext()
    const instantiate = runInContext(`${read("Storage/Binary.js")}\n${librarySource}\ncreateStorageApi`, context)
    const Transform = runInContext("Transform", context)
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
            if (method === "apply") {
                assert.equal(phase, "active")
                assert.equal(args.store, "records")
                assert.equal(args.steps[0].op, "insert")
                assert.equal(args.steps[0].value, args.steps[0].key)
                writes++
                return 1
            }
            if (method === "commit" || method === "abort") {
                assert.equal(phase, "active"); assert.equal(args.close, true); phase = "closed"; terminal = method; closes++; return { ...schema, closed: true }
            }
            throw new Error(`Unexpected Library request: ${operation}`)
        })
        const edit = await library.modify("fixture")
        random = (Math.imul(random, 1664525) + 1013904223) >>> 0
        const count = random % 8
        const writesInFlight = Array.from({ length: count }, (_, index) =>
            Transform.insert(index, index).apply(edit.tables.records))
        const choice = (random >>> 16) % 3
        const cancelled = choice === 0
        const first = cancelled ? edit.cancel() : choice === 1 ? edit.finish() : edit[asyncDispose]()
        const later = [edit.finish(), edit[asyncDispose](), edit.finish()]
        assert.equal(edit.finish, edit[asyncDispose])
        assert.ok(later.every(value => value === first))
        const secondCancel = edit.cancel()
        if (cancelled) assert.equal(secondCancel, first)
        else await assert.rejects(secondCancel, /finishing/)
        await assert.rejects(Transform.insert("late", "late").apply(edit.tables.records), /inactive/)
        const results = await Promise.allSettled([first, ...later, ...writesInFlight])
        assert.equal(terminal, cancelled ? "abort" : "commit", `seed ${sample}`)
        assert.equal(writes, count)
        assert.equal(closes, 1)
        assert.equal(phase, "closed")
        assert.ok(results.every(item => item.status === "fulfilled"))
    }
})

test("Library selections transmit typed URL keys and project detached values", async () => {
    const context = createContext()
    const instantiate = runInContext(`${read("Storage/Binary.js")}\n${librarySource}\ncreateStorageApi`, context)
    const Selector = runInContext("Selector", context)
    const schema = { scopeId: "fixture", version: 1, stores: { pages: {} } }
    const address = parseURL("https://fixture.invalid/page", "web")
    const requests = []
    const copy = value => JSON.parse(JSON.stringify(value))
    const { library } = instantiate(async (operation, args) => {
        switch (operation) {
            case "library.open": assert.equal(args.begin, true); return { ...schema, begun: true }
            case "library.select": {
                assert.equal(args.store, "pages")
                assert.equal(args.scopeId, schema.scopeId)
                const [stage] = args.selector.stages
                const [filter] = stage.where
                assert.deepEqual(copy(filter), { op: "eq", left: { op: "key" }, right: { op: "literal", value: address } })
                assert.equal(stage.limit, 1)
                assert.deepEqual(copy(args.projection), { key: { op: "key" }, value: { op: "value" } })
                requests.push(copy(args.selector))
                return [{ key: { ...address }, value: { title: "Fixture page" } }]
            }
            case "library.commit": assert.equal(args.close, true); return { ...schema, closed: true }
            default: assert.fail(operation)
        }
    }, { add: () => assert.fail("Unexpected idle timer."), delete() {} })
    const db = await library.read("fixture")
    const key = Selector.key()
    const selection = Selector.where(key.eq(address)).limit(1).select(db.tables.pages)
    const projection = { key, value: Selector.value() }
    const [row] = await selection.result(projection)
    assert.deepEqual(copy(row), { key: address, value: { title: "Fixture page" } })
    row.key.href = "https://fixture.invalid/changed"
    row.value.title = "Changed"
    const [second] = await selection.result(projection)
    assert.deepEqual(copy(second), { key: address, value: { title: "Fixture page" } })
    assert.equal(requests.length, 2)
    assert.deepEqual(requests[0], requests[1])
    await db.finish()
})

test("Library reports the host's committed schema version after finishing", async () => {
    const context = createContext()
    const instantiate = runInContext(`${read("Storage/Binary.js")}\n${librarySource}\ncreateStorageApi`, context)
    const { library } = instantiate(async operation => {
        switch (operation) {
            case "library.open": return { scopeId: "fixture", version: 4, stores: {}, begun: true }
            case "library.schemaEdit": return {}
            case "library.commit": return { closed: true, version: 4 }
            default: assert.fail(operation)
        }
    })
    await assert.rejects(library.upgrade("fixture", { version: 5, tables: {} }), /mutableSchema/)
    const edit = await library.upgrade("fixture")
    edit.mutableSchema().tables.notes = { fields: {}, indexes: {} }
    assert.equal(edit.schema().version, 5)
    await edit.finish()
    assert.equal(edit.schema().version, 4)
})

test("Library terminal receipts fall back to the legacy protocol and preserve failure cleanup", async () => {
    const context = createContext()
    const instantiate = runInContext(`${read("Storage/Binary.js")}\n${librarySource}\ncreateStorageApi`, context)
    const Transform = runInContext("Transform", context)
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
            if (method === "apply") { assert.equal(phase, "active"); throw new Error("write failed") }
            if (method === "commit" || method === "abort") {
                assert.equal(args.close, true); phase = "ended"; return method === "commit" ? schema : null
            }
            if (method === "close") { assert.equal(phase, "ended"); phase = "closed"; return null }
            assert.fail(operation)
        })
        const edit = await library.modify("fixture")
        assert.equal(edit.finish, edit[asyncDispose])
        if (terminal === "commit") await edit.finish()
        else if (terminal === "dispose") await edit[asyncDispose]()
        else {
            await assert.rejects(Transform.insert({}, "key").apply(edit.tables.records), /write failed/)
            await assert.rejects(edit.finish(), /write failed/)
        }
        assert.equal(edit.finish(), edit[asyncDispose]())
        assert.deepEqual(actions, terminal === "failed" ? ["open", "begin", "apply", "abort", "close"] :
            ["open", "begin", "commit", "close"])
        assert.equal(phase, "closed")
        assertIdle()
    }
})

test("a disposed Library scope leaves no pending work in the next execution", () => {
    const schema = { version: 1, scopeId: "fixture", stores: { notes: {} } }
    const reply = { open: schema, begin: null, select: [], commit: schema, close: null }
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
        return (await Selector.all().select(db.tables.notes).result()).length;
    `)
    assert.equal(previous.result, 0)
    assert.ok(previous.snapshot)
    const next = execute(`
        await using second = await api.Library.read("different-library");
        return (await Selector.all().select(second.tables.notes).result()).length;
    `, previous.snapshot)
    assert.equal(next.error, undefined)
    assert.equal(next.result, 0)
})

test("Code Mode applies live schema assignments and deletions in order before cancelling", () => {
    const allowed = { status: "allowed" }
    const rows = { stages: [{ where: [], order: [], offset: 0 }] }
    const accesses = { read: allowed, insert: allowed, update: allowed, remove: allowed, removeAll: allowed, rows }
    const replies = {
        open: { version: 1, scopeId: "fixture", begun: true, stores: { notes: { access: accesses } } },
        schemaEdit: {}, select: [], abort: { closed: true }
    }
    const requests = []
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: {}, persist: true, code: `
            const db = await api.Library.upgrade("fixture");
            const schema = db.mutableSchema();
            const name = "notes";
            const stale = schema.tables[name];
            const saved = db.schema().tables[name];
            if (!(saved.access.rows instanceof Selector)) throw new Error("Missing schema Selector");
            delete schema.tables[name];
            if (db.tables[name]) throw new Error("The deleted table remains visible");
            schema.tables[name] = saved;
            let rejected = false;
            try { stale.indexes.old = {keyPath:"title"}; } catch { rejected = true; }
            if (!rejected) throw new Error("A detached schema view accepted a change");
            Object.assign(schema.tables[name].indexes, {title:{kind:"key", keyPath:"title", unique:false, multiEntry:false}});
            if (db.schema().version !== 2) throw new Error("The draft version is stale");
            await Selector.all().select(db.tables[name]).result();
            await db.cancel();
            await db.finish();
            return true;
        `
    })
    for (let call = 0; call < 32; call++) {
        const state = vm.poll()
        if (state.done) {
            assert.equal(state.result, true, state.error)
            assert.ok(state.snapshot)
            assert.deepEqual(requests.map(request => request.name), ["open", "schemaEdit", "select", "abort"])
            const edits = requests[1].args.edits
            assert.equal(edits.length, 3)
            assert.deepEqual(edits[0], { table: "notes" })
            assert.deepEqual(edits[1].definition.access.rows, rows)
            assert.equal(edits[2].definition.indexes.title.keyPath, "title")
            return
        }
        assert.ok(state.requests?.length)
        for (const request of state.requests) {
            requests.push(request)
            assert.ok(Object.hasOwn(replies, request.name), request.name)
            vm.reply(request.id, replies[request.name])
        }
    }
    assert.fail("The Library upgrade did not finish")
})

test("Code Mode keeps seeded live schema edits and pending work in caller order", () => {
    for (const seed of [1683, 2774]) {
        const scopes = new Map()
        const confirmed = new Map()
        let terminal
        const vm = isolate(interpreter + "\n" + codeBootstrap, {
            skills: {}, code: `
                let random = ${seed};
                const next = limit => {
                    random = (Math.imul(1664525, random) + 1013904223) >>> 0;
                    return (random >>> 16) % limit;
                };
                const edit = await api.Library.upgrade("fixture");
                const schema = edit.mutableSchema();
                const model = Object.create(null);
                const allowed = {status:"allowed"};
                const access = {read:allowed, insert:allowed, update:allowed, remove:allowed, removeAll:allowed, rows:Selector.all()};
                const pending = [];
                let denied = 0;
                try { schema.version = 80; } catch { denied++; }
                try { schema.tables = {}; } catch { denied++; }
                try { Object.defineProperty(schema.tables, "forged", {value:{}}); } catch { denied++; }
                if (denied !== 3) throw new Error("An invalid schema mutation was accepted");
                for (let i = 0; i < 48; i++) {
                    const name = "t" + next(4);
                    const op = next(5);
                    if (op === 0 || !model[name]) {
                        const stale = schema.tables[name];
                        delete schema.tables[name];
                        schema.tables[name] = {access, fields:{}, indexes:{rank:{kind:"vector", keyPath:"data", dimensions:2}}};
                        model[name] = [];
                        if (stale) {
                            try { stale.indexes.rank.dimensions++; throw new Error("Stale update escaped"); }
                            catch (error) { if (!error.message.includes("replaced or removed")) throw error; }
                        }
                    } else if (op === 1) {
                        const before = schema.tables[name].indexes.rank.dimensions;
                        schema.tables[name].indexes.rank.dimensions++;
                        if (edit.schema().tables[name].indexes.rank.dimensions !== before + 1)
                            throw new Error("An index update did not appear in the draft");
                    } else if (op === 2) {
                        model[name].push(i);
                        pending.push(Transform.insert({value:i}, "k" + i).apply(edit.tables[name]));
                    } else {
                        const expected = model[name].join();
                        pending.push(Selector.all().select(edit.tables[name]).result().then(rows => {
                            if (rows.map(row => row.value).join() !== expected)
                                throw new Error("The selection was reordered across a schema edit");
                        }));
                    }
                    if (i % 8 === 7) await Promise.all(pending.splice(0));
                }
                const cancelled = ${seed} % 2 === 1;
                const completion = cancelled ? edit.cancel() : edit.finish();
                if (edit.finish() !== completion || cancelled && edit.cancel() !== completion)
                    throw new Error("Concurrent terminal requests did not share the same result");
                await Promise.all([...pending, completion]);
                return true;
            `
        })
        function answer(request) {
            const { name, args } = request
            const id = args.scopeId
            if (name === "open") {
                scopes.set("fixture", new Map())
                return { scopeId: "fixture", version: 1, begun: true, stores: {} }
            }
            const tables = scopes.get(id)
            assert.ok(tables, `${seed} ${name}`)
            switch (name) {
                case "schemaEdit":
                    for (const entry of args.edits) {
                        if (!entry.definition) tables.delete(entry.table)
                        else {
                            const rows = tables.get(entry.table)?.rows ?? []
                            tables.set(entry.table, { definition: entry.definition, rows })
                        }
                    }
                    return {}
                case "apply":
                    tables.get(args.store).rows.push(args.steps[0].value)
                    return 1
                case "select":
                    return tables.get(args.store).rows
                case "abort":
                case "commit":
                    assert.equal(terminal, undefined)
                    terminal = name
                    if (name === "commit") for (const [key, table] of tables) confirmed.set(key, table)
                    scopes.delete(id)
                    return { closed: true }
                default: assert.fail(name)
            }
        }
        let finished = false
        for (let call = 0; call < 160; call++) {
            const state = vm.poll()
            if (state.done) {
                assert.equal(state.result, true, state.error)
                finished = true
                break
            }
            assert.ok(state.requests?.length, `seed ${seed}, step ${call}`)
            for (const request of state.requests) vm.reply(request.id, answer(request))
        }
        assert.ok(finished, `seed ${seed}`)
        assert.equal(terminal, seed % 2 === 1 ? "abort" : "commit")
        assert.equal(scopes.size, 0)
        assert.equal(confirmed.size, seed % 2 === 1 ? 0 : 4)
    }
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
    assert.deepEqual(vm.poll(), {done:true, result:"invalidate",
        thrown: [{name:"TypeError", message:"Expected an Asset URL object."}]})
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
