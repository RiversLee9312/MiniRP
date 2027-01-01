import { strict as assert } from "node:assert"
import { test } from "node:test"
import { parseURL } from "../../../sdk/javascript/index.js"
import { read, interpreter, codeBootstrap, isolate, run } from "../test-fixture.mjs"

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

test("A locked close can be retried and concurrent disposal commits exactly once", () => {
    const vm = run(`
        const stream = await api.Assets.openWrite("fixture");
        const writer = stream.getWriter();
        let refused = false;
        try { await stream.close(); } catch { refused = true; }
        if (!refused) throw new Error("Expected a locked stream");
        const pending = writer.write(new Uint8Array([1]));
        writer.releaseLock();
        await Promise.all([pending, stream.close(), stream[Symbol.asyncDispose]()]);
        await stream.close();
        return true;
    `);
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
    assert.deepEqual(calls, ["assets.writeStart", "assets.writeChunk", "assets.writeCommit"]);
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

for (const client of ['await api.Skills.open(parseURL("minirp://skills/test.source/Source", "skill"))', 'await api.Skills.open("Source")'])
test("Code Mode binary round trip via " + client, () => {
    const vm = isolate(interpreter + "\n" + codeBootstrap, {
        skills: { Source: { url: parseURL("minirp://skills/test.source/Source", "skill"), methods: [{ name: "echo" }] } },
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
        skills: { Source: { url: parseURL("minirp://skills/test.source/Source", "skill"), methods: [{name:"ping"}], hooks: {myHook:url} } },
        code: `const stub = await api.Skills.open("Source")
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
        skills: { Source: { url: parseURL("minirp://skills/test.source/Source", "skill"), methods: [], hooks: {changed:"minirp://hooks/test.source/changed"} } },
        code: `const flow = api.Hooks.stateFlow((await api.Skills.open("Source")).changed);
            const reader = flow[Symbol.asyncIterator]();
            const first = await reader.next();
            return [first.done, (await reader.next()).done, (await reader.return()).done];`
    })
    const [first] = vm.poll().flows
    assert.equal(first.mode, "state")
    vm.flow(first.id, false, undefined, true)
    assert.deepEqual(vm.poll(), {done:true, result:[true, true, true]})
})
