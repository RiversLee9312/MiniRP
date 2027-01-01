if (typeof Blob === "undefined") globalThis.Blob = createBinaryBlob();

function createStorageApi(call, trackAssets) {
    "use strict";
    const freeze = Object.freeze;
    const containerFS = freeze({
        getFile: (url, path, { create = false, mime } = {}) => call("containerFS.file", { url, path, create, mime }),
        getDirectory: (url, path, { create = false } = {}) => call("containerFS.directory", { url, path, create }),
        entries: (url, path = "") => call("containerFS.list", { url, path }),
        stat: url => call("containerFS.stat", { url }),
        move: (url, path) => call("containerFS.move", { url, path }),
        rename: (url, name) => call("containerFS.rename", { url, name }),
        remove: url => call("containerFS.remove", { url }),
        open: (url, access = ["read"]) => call("containerFS.open", { url, access }),
        close: url => call("containerFS.close", { url }),
    });
    const asyncDispose = Symbol.asyncDispose ?? Symbol("Symbol.asyncDispose");
    if (Symbol.asyncDispose === undefined) Object.defineProperty(Symbol, "asyncDispose", { value: asyncDispose });
    const activeAssets = new Set();
    const assetHandles = new WeakMap();
    async function openContent(method, args) {
        const { handle, ...metadata } = await call(method, args);
        let closing;
        const release = () => closing ??= call("assets.close", { handle }).finally(() => activeAssets.delete(handle));
        const body = new ReadableStream({
            type: "bytes",
            async pull(controller) {
                try {
                    const part = closing ? null : await call("assets.pull", { handle });
                    if (closing || part == null) {
                        await release();
                        controller.close();
                        controller.byobRequest?.respond(0);
                    } else controller.enqueue(typeof part === "string" ? Uint8Array.fromBase64(part) : part);
                } catch (error) {
                    await release().catch(() => {});
                    throw error;
                }
            },
            cancel: release,
        });
        const close = () => closing || body.locked ? release() : body.cancel();
        const resource = freeze({ ...metadata, body, close, [asyncDispose]: close });
        if (!trackAssets) assetHandles.set(resource, handle);
        if (trackAssets) activeAssets.add(handle);
        return resource;
    }
    const openRead = (url, options = {}) => openContent("assets.openRead", { url, options });
    async function openWrite(url) {
        await call("assets.writeStart", { url });
        const token = {};
        if (trackAssets) activeAssets.add(token);
        let state = { phase: "open" };
        // Closing drains queued stream writes. Only the sink can commit or abort.
        function finish(phase) {
            if (state.phase === "commit" || state.phase === "abort") return state.completion;
            const completion = (phase === "abort" ? call("assets.writeAbort", { url }) :
                call("assets.writeCommit", { url }).catch(async error => {
                    await call("assets.writeAbort", { url }).catch(() => {});
                    throw error;
                })).finally(() => activeAssets.delete(token));
            state = { phase, completion };
            return completion;
        }
        const stream = new WritableStream({
            async write(chunk) {
                try {
                    if (!(chunk instanceof Uint8Array)) throw new TypeError("Expected bytes.");
                    for (let i = 0; i < chunk.length; i += 65536)
                        await call("assets.writeChunk", { url, base64: chunk.subarray(i, i + 65536).toBase64() });
                } catch (error) {
                    await finish("abort").catch(() => {});
                    throw error;
                }
            },
            close: () => finish("commit"),
            abort: () => finish("abort"),
        });
        const nativeClose = stream.close.bind(stream);
        const close = () => {
            if (state.phase === "abort") return Promise.reject(new TypeError("The Asset write was aborted."));
            if (state.phase !== "open") return state.completion;
            if (stream.locked) return nativeClose();
            const completion = nativeClose();
            if (state.phase === "open") state = { phase: "closing", completion };
            return completion;
        };
        Object.defineProperty(stream, "close", { value: close });
        Object.defineProperty(stream, asyncDispose, { value: close });
        return stream;
    }
    const assets = freeze({
        grant: (url, recipient, access) => call("assets.grant", { url, recipient, access }),
        revoke: (url, grant) => call("assets.revoke", { url, grant }),
        openRead,
        openWrite,
        open: openRead,
        async write(url, source) {
            if (source instanceof Blob) source = source.stream();
            if (source instanceof ArrayBuffer) source = new Uint8Array(source);
            if (source instanceof Uint8Array) source = [source];
            const stream = await openWrite(url);
            const writer = stream.getWriter();
            try {
                for await (const chunk of source) await writer.write(chunk);
                await writer.close();
            } catch (error) {
                await writer.abort().catch(() => {});
                throw error;
            } finally { writer.releaseLock(); }
        },
    });

    const { encode, decode } = createBinaryCodec();

    const activeScopes = new Set();
    const library = freeze({
        async embed(source, modality) {
            if (typeof source === "string" && modality === undefined) return call("library.embed", { text: source });
            if (source?.type !== "asset" || !["text", "image", "video", "audio"].includes(modality))
                throw new TypeError("Supply text or an Asset URL object and its modality.");
            return call("library.embed", { asset: source, modality });
        },
        read: url => openScope(url, "readonly"),
        modify: url => openScope(url, "readwrite"),
        async init(url, schema) { return openScope(url, "readwrite", { schema: schemaWire(schema), init: true }); },
        async upgrade(url, ...extra) {
            if (extra.length) throw new TypeError("Call Library.upgrade(url) and edit mutableSchema() on the returned scope.");
            return openScope(url, "upgrade");
        },
    });

    const schemaWire = value => JSON.parse(JSON.stringify(value, (_, item) => item instanceof Selector ? item.plan : item));
    const schemaFingerprint = value => JSON.stringify(schemaWire(value), (_, item) =>
        item && typeof item === "object" && !Array.isArray(item)
            ? Object.fromEntries(Object.keys(item).sort().map(name => [name, item[name]])) : item);

    function copySchema(value, immutable = false) {
        if (value == null || typeof value !== "object" || value instanceof Selector) return value;
        const copy = Array.isArray(value) ? [] : Object.create(null);
        for (const [name, item] of Object.entries(value)) copy[name] = copySchema(item, immutable);
        return immutable ? freeze(copy) : copy;
    }

    function parseSchema(schema) {
        function accessRules(access) {
            if (!access) return access;
            for (const [name, rule] of Object.entries(access)) {
                if (name === "rows") access[name] = librarySelector(rule);
                else if (rule.status === "conditional") rule.condition = librarySelector(rule.condition);
            }
            return access;
        }
        const tables = Object.create(null);
        for (const [name, definition] of Object.entries(schema.stores)) {
            const { keyPath, fields = {}, indexes = {}, access } = copySchema(definition);
            for (const [field, specification] of Object.entries(fields)) {
                if (specification.access) accessRules(specification.access);
                if (specification.constraints) specification.constraints = librarySelector(specification.constraints);
                const generated = indexes["unique:" + field];
                if (specification.unique && generated?.keyPath === field && generated.unique === true)
                    delete indexes["unique:" + field];
            }
            tables[name] = { ...(keyPath ? { primaryKey: keyPath } : {}), fields, indexes,
                ...(access ? { access: accessRules(access) } : {}) };
        }
        return { tables, ...(schema.access ? { access: accessRules(copySchema(schema.access)) } : {}) };
    }

    function watchSchemaRecord(target, edit) {
        if (typeof __minirpWatchRecord === "function")
            return { view: target, update: __minirpWatchRecord(target, edit) };
        const view = new Proxy(target, {
            set: (_, name, value) => { edit(name, false, value); return true; },
            deleteProperty: (_, name) => { edit(name, true); return true; },
            defineProperty: () => false,
            setPrototypeOf: () => false,
            preventExtensions: () => false,
        });
        function update(...args) {
            if (!args.length) { freeze(target); return; }
            const [name, remove, value] = args;
            if (remove) delete target[name];
            else target[name] = value;
        }
        return { view, update };
    }

    async function openScope(url, mode, change) {
        const scope = {};
        activeScopes.add(scope);
        let scopeId;
        const request = (method, args = {}) => call("library." + method, { ...args, url, scopeId });
        let schema;
        try {
            schema = await request("open", { scope: mode, begin: true });
            scopeId = schema.scopeId;
            if (schema.begun !== true) await request("begin", { stores: Object.keys(schema.stores),
                mode: mode === "upgrade" ? "readwrite" : mode });
        }
        catch (error) {
            if (scopeId) await request("close").catch(() => {});
            activeScopes.delete(scope);
            throw error;
        }

        const changes = [];
        const schemaWriters = new Set();
        let tail = Promise.resolve();
        let failed = false;
        let committedVersion;
        let state = { phase: "active" };
        const enqueue = work => {
            const edits = changes.splice(0);
            const operation = tail.then(async () => {
                if (edits.length) await request("schemaEdit", { edits });
                return work();
            });
            tail = operation;
            operation.catch(() => { failed = true; });
            return operation;
        };
        const invoke = (method, args) => {
            if (state.phase !== "active") return Promise.reject(new Error("The Library scope is inactive."));
            return enqueue(async () => request(method, typeof args === "function" ? await args() : args));
        };

        async function discard() {
            try {
                const receipt = await request("abort", { close: true });
                if (receipt?.closed !== true) await request("close");
            }
            catch (error) {
                await request("close").catch(() => {});
                throw error;
            }
        }

        async function commit() {
            try {
                await enqueue(() => {});
                const receipt = await request("commit", { close: true });
                if (Number.isInteger(receipt?.version)) committedVersion = receipt.version;
                if (receipt?.closed !== true) await request("close");
            } catch (error) {
                await discard().catch(() => {});
                throw error;
            }
        }

        function closeScope() {
            for (const update of schemaWriters) update();
            schemaWriters.clear();
            activeScopes.delete(scope);
        }

        function finish() {
            if (state.phase === "active") {
                const completion = commit().finally(closeScope);
                state = { phase: "finishing", completion };
            }
            return state.completion;
        }

        function cancel() {
            if (state.phase === "finishing") return Promise.reject(new Error("The Library scope is finishing."));
            if (state.phase === "active") {
                changes.length = 0;
                const completion = tail.catch(() => {}).then(discard).finally(closeScope);
                state = { phase: "cancelling", completion };
            }
            return state.completion;
        }

        let draft;
        try {
            if (change) schema = await invoke("schemaEdit", change);
            draft = copySchema(parseSchema(schema));
        } catch (error) {
            await discard().catch(() => {});
            activeScopes.delete(scope);
            throw error;
        }
        const schemaFields = () => ({ tables: draft.tables, ...(draft.access ? { access: draft.access } : {}) });
        const original = mode === "upgrade" ? schemaFingerprint(schemaFields()) : null;
        Object.defineProperty(draft, "version", { enumerable: true, get: () => committedVersion ?? (schema.version +
            (original !== null && original !== schemaFingerprint(schemaFields()) ? 1 : 0)) });
        const describe = () => copySchema(draft, true);

        const views = new WeakMap();
        function mutable(value, path = []) {
            if (value == null || typeof value !== "object" || value instanceof Selector) return value;
            if (Array.isArray(value)) return copySchema(value, true);
            if (views.has(value)) return views.get(value);
            const record = Object.create(null);
            for (const name of Object.keys(value)) {
                if (path.length === 0 && name === "version")
                    Object.defineProperty(record, "version", { enumerable: true, get: () => draft.version });
                else record[name] = mutable(value[name], [...path, name]);
            }
            const { view, update } = watchSchemaRecord(record, (property, remove, replacement) => {
                remove ||= replacement === undefined;
                if (state.phase !== "active" || failed) throw new Error("The Library scope is inactive.");
                if (typeof property !== "string" || !property || path.length === 0 && (property !== "access" || remove))
                    throw new TypeError("Edit the Library access rules or entries in schema.tables.");
                if (path.reduce((current, key) => current?.[key], draft) !== value)
                    throw new Error("This schema object was replaced or removed.");
                const before = Object.getOwnPropertyDescriptor(value, property);
                if (remove && !before) return;
                if (remove) delete value[property];
                else value[property] = copySchema(replacement);
                try {
                    const next = remove ? undefined : mutable(value[property], [...path, property]);
                    let change;
                    if (path[0] === "tables") {
                        const table = path[1] ?? property;
                        change = Object.hasOwn(draft.tables, table)
                            ? { table, definition: schemaWire(draft.tables[table]) } : { table };
                    } else change = { access: schemaWire(draft.access) };
                    update(property, remove, next);
                    changes.push(change);
                } catch (error) {
                    if (before) Object.defineProperty(value, property, before);
                    else delete value[property];
                    throw error;
                }
            });
            views.set(value, view);
            schemaWriters.add(update);
            return view;
        }

        function bindTable(store) {
            const table = {
                itemTemplate: () => libraryTemplate(draft.tables[store]?.fields),
                select(selector) {
                    return new LibrarySelection(table, selector, async (_, projection) =>
                        decode(await invoke("select", { store, selector: selector.plan, projection })));
                },
                async apply(transform, selector, options) {
                    if (mode === "readonly") throw new TypeError("Open Library.modify for edits.");
                    return invoke("apply", async () => ({
                        store, selector: selector?.plan, steps: await encode(transform.steps), all: options?.all === true
                    }));
                }
            };
            if (mode === "readonly") delete table.apply;
            return freeze(table);
        }
        return freeze({
            schema: describe,
            get tables() { return freeze(Object.fromEntries(Object.keys(draft.tables).map(name => [name, bindTable(name)]))); },
            get diagnostic() { return schema.diagnostic; },
            ...(mode === "upgrade" ? { mutableSchema() {
                if (state.phase !== "active" || failed) throw new Error("The Library scope is inactive.");
                return mutable(draft);
            } } : {}),
            ...(mode !== "readonly" ? { cancel } : {}),
            finish,
            [asyncDispose]: finish,
        });
    }

    return freeze({
        assets, containerFS, library,
        openContent,
        assetHandle: resource => assetHandles.get(resource),
        assertIdle() {
            if (activeScopes.size) throw new Error("Release every Library scope with await using or await finish() before returning.");
            if (activeAssets.size) throw new Error("Close every Asset stream before returning.");
        },
    });
}
