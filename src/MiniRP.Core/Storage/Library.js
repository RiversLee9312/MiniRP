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
        let terminal;
        let closed = false;
        const release = () => {
            closed = true;
            if (!terminal) terminal = call("assets.close", { handle }).finally(() => activeAssets.delete(handle));
            return terminal;
        };
        const body = new ReadableStream({
            type: "bytes",
            async pull(controller) {
                try {
                    const part = closed ? null : await call("assets.pull", { handle });
                    if (closed || part == null) {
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
        const close = () => closed || body.locked ? release() : body.cancel();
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
        let terminal;
        let aborted = false;
        const abort = () => {
            if (!terminal) {
                aborted = true;
                terminal = call("assets.writeAbort", { url }).finally(() => activeAssets.delete(token));
            }
            return terminal;
        };
        const commit = () => terminal ??= call("assets.writeCommit", { url }).catch(async error => {
            await call("assets.writeAbort", { url }).catch(() => {});
            throw error;
        }).finally(() => activeAssets.delete(token));
        const stream = new WritableStream({
            async write(chunk) {
                try {
                    if (!(chunk instanceof Uint8Array)) throw new TypeError("Expected bytes.");
                    for (let i = 0; i < chunk.length; i += 65536)
                        await call("assets.writeChunk", { url, base64: chunk.subarray(i, i + 65536).toBase64() });
                } catch (error) {
                    await abort().catch(() => {});
                    throw error;
                }
            },
            close: commit,
            abort,
        });
        const nativeClose = stream.close.bind(stream);
        let closing;
        const close = () => aborted ? Promise.reject(new TypeError("The Asset write was aborted."))
            : terminal ?? (stream.locked ? nativeClose() : closing ??= nativeClose());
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
        transform: url => openScope(url, "readwrite"),
    });

    async function openScope(url, mode) {
        const scope = {};
        activeScopes.add(scope);
        let scopeId;
        const request = (method, args = {}) => call("library." + method, { ...args, url, scopeId });
        let schema;
        try {
            schema = await request("open", { scope: mode, begin: true });
            scopeId = schema.scopeId;
            if (schema.begun !== true) await request("begin", { stores: Object.keys(schema.stores), mode });
        }
        catch (error) {
            if (scopeId) await request("close").catch(() => {});
            activeScopes.delete(scope);
            throw error;
        }

        const pending = new Set();
        let revision = 0;
        let terminal;
        let failure;
        const invoke = (method, args) => {
            if (terminal || failure) return Promise.reject(new Error("The Library scope is inactive."));
            const operation = Promise.resolve().then(async () => {
                const values = typeof args === "function" ? await args() : args;
                return request(method, values);
            }).then(result => {
                if (["upgrade", "createStore", "deleteStore", "createIndex", "deleteIndex"].includes(method)) {
                    schema = { ...schema, ...result };
                    revision++;
                    return;
                }
                if (["add", "put", "delete", "clear"].includes(method)) revision++;
                return result;
            });
            pending.add(operation);
            return operation.then(
                result => { pending.delete(operation); return result; },
                error => { pending.delete(operation); failure ??= { error }; throw error; }
            );
        };

        async function discard() {
            await Promise.allSettled(pending);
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
                await Promise.all(pending);
                if (failure) throw failure.error;
                schema = await request("commit", { close: true });
                if (schema?.closed !== true) await request("close");
            } catch (error) {
                await discard().catch(() => {});
                throw error;
            }
        }

        const finish = () => terminal ??= commit().finally(() => activeScopes.delete(scope));

        function objectStore(store) {
            const execute = (method, args) => invoke(method, typeof args === "function"
                ? async () => ({ ...await args(), store }) : { ...args, store });
            function reader(index) {
                const exact = key => {
                    if (key == null || typeof key === "number" && !Number.isFinite(key))
                        throw new TypeError("Expected a Library key.");
                    return { only: key };
                };
                const range = input => input == null ? {} :
                    typeof input === "object" && !Array.isArray(input) && !("type" in input) && !("href" in input) ? input : exact(input);
                const copyKey = key => Array.isArray(key) ? key.map(copyKey) :
                    key && typeof key === "object" ? { ...key } : key;
                const scan = (options, keysOnly = false) => execute("scan", {
                    options: { ...options, index, ...(keysOnly ? { keysOnly: true } : {}) }
                }).then(decode);
                async function* cursor(query, direction, keysOnly) {
                    const bounds = JSON.parse(JSON.stringify(range(query)));
                    let position, limit = 128;
                    for (;;) {
                        const rows = await scan({ ...bounds, direction, ...position, limit }, keysOnly);
                        const scannedRevision = revision;
                        for (const row of rows) {
                            position = { afterKey: copyKey(row.key), afterPrimaryKey: copyKey(row.primaryKey) };
                            yield row;
                            if (revision !== scannedRevision) break;
                        }
                        if (revision !== scannedRevision) limit = 1;
                        else if (rows.length < limit) break;
                        else limit = Math.min(128, limit * 2);
                    }
                }
                return {
                    async get(key) { return (await scan({ ...exact(key), limit: 1 }))[0]?.value; },
                    async getKey(key) { return (await scan({ ...exact(key), limit: 1 }))[0]?.primaryKey; },
                    count: query => execute("count", { options: { ...range(query), index } }),
                    async getAll(query, count) {
                        if (count === 0) return [];
                        const values = [];
                        for await (const row of this.openCursor(query)) {
                            values.push(row.value);
                            if (values.length === count) break;
                        }
                        return values;
                    },
                    async getAllKeys(query, count) {
                        if (count === 0) {
                            await execute("count", { options: { index } });
                            return [];
                        }
                        const keys = [];
                        for await (const row of cursor(query, "next", true)) {
                            keys.push(row.primaryKey);
                            if (keys.length === count) break;
                        }
                        return keys;
                    },
                    async *openCursor(query, direction = "next") { yield* cursor(query, direction, false); },
                    iterate(query, direction) { return this.openCursor(query, direction); },
                    search: (query, options) => scan({ ...options, query }),
                    nearest: (vector, limit) => execute("nearest", { index, vector: Array.from(vector), limit }).then(decode),
                };
            }

            const writer = mode === "readwrite" ? {
                add: (value, key) => execute("add", async () => ({ key, value: await encode(value) })),
                put: (value, key) => execute("put", async () => ({ key, value: await encode(value) })),
                delete: key => execute("delete", { key }),
                clear: () => execute("clear", {}),
            } : {};
            return freeze({
                ...reader(),
                get indexNames() { return Object.keys(schema.stores[store]?.indexes ?? {}); },
                index: name => freeze(reader(name)),
                ...writer,
            });
        }

        const editor = mode === "readwrite" ? {
            add: (store, value, key) => objectStore(store).add(value, key),
            put: (store, value, key) => objectStore(store).put(value, key),
            delete: (store, key) => objectStore(store).delete(key),
            clear: store => objectStore(store).clear(),
            async upgrade(version) {
                if (!Number.isSafeInteger(version) || version <= schema.version || version > 2147483647)
                    throw new RangeError("Use a schema version greater than the current version.");
                await invoke("upgrade", { version });
                return freeze({
                    createStore: (store, options) => invoke("createStore", { store, options }),
                    deleteStore: store => invoke("deleteStore", { store }),
                    createIndex: (store, index, keyPath, options) =>
                        invoke("createIndex", { store, index, options: { ...options, keyPath } }),
                    deleteIndex: (store, index) => invoke("deleteIndex", { store, index }),
                });
            },
        } : {};
        return freeze({
            get diagnostic() { return schema.diagnostic; },
            get version() { return schema.version; },
            get objectStoreNames() { return Object.keys(schema.stores); },
            store: objectStore,
            get: (store, key) => objectStore(store).get(key),
            getKey: (store, key) => objectStore(store).getKey(key),
            getAll: (store, query, count) => objectStore(store).getAll(query, count),
            getAllKeys: (store, query, count) => objectStore(store).getAllKeys(query, count),
            count: (store, query) => objectStore(store).count(query),
            finish,
            [asyncDispose]: finish,
            ...editor,
        });
    }

    return freeze({
        storage: freeze({ plugin: (scope) => call("storage.plugin", { scope }) }), assets, containerFS, library,
        openContent,
        assetHandle: resource => assetHandles.get(resource),
        assertIdle() {
            if (activeScopes.size) throw new Error("Release every Library scope with await using or await finish() before returning.");
            if (activeAssets.size) throw new Error("Close every Asset stream before returning.");
        },
    });
}
