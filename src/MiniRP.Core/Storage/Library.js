if (typeof Blob === "undefined") globalThis.Blob = createBinaryBlob();

function createStorageApi(call) {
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
    const assets = freeze({
        grant: (url, recipient, access) => call("assets.grant", { url, recipient, access }),
        revoke: (url, grant) => call("assets.revoke", { url, grant }),
        async write(url, source) {
            if (source instanceof Blob) source = typeof ReadableStream === "function" ? source.stream() : await source.bytes();
            if (source instanceof ArrayBuffer) source = new Uint8Array(source);
            if (source instanceof Uint8Array) source = [source];
            await call("assets.writeStart", { url });
            try {
                for await (const chunk of source) {
                    if (!(chunk instanceof Uint8Array)) throw new TypeError("Expected bytes.");
                    for (let i = 0; i < chunk.length; i += 65536)
                        await call("assets.writeChunk", { url, base64: chunk.subarray(i, i + 65536).toBase64() });
                }
                await call("assets.writeCommit", { url });
            } catch (error) {
                await call("assets.writeAbort", { url }).catch(() => {});
                throw error;
            }
        },
    });

    const { encode, decode } = createBinaryCodec();
    const asyncDispose = Symbol.asyncDispose ?? Symbol("Symbol.asyncDispose");
    if (Symbol.asyncDispose === undefined) Object.defineProperty(Symbol, "asyncDispose", { value: asyncDispose });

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
            schema = await request("open", { scope: mode });
            scopeId = schema.scopeId;
            await request("begin", { stores: Object.keys(schema.stores), mode });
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
            try { await request("abort"); }
            finally { await request("close"); }
        }

        async function commit() {
            try {
                await Promise.all(pending);
                if (failure) throw failure.error;
                schema = await request("commit");
            } catch (error) {
                await discard().catch(() => {});
                throw error;
            }
            await request("close");
        }

        const finish = () => {
            if (terminal?.operation === "discard") return Promise.reject(new Error("The Library scope was disposed."));
            if (!terminal) terminal = { operation: "finish", result: commit().finally(() => activeScopes.delete(scope)) };
            return terminal.result;
        };
        const dispose = () => {
            if (terminal?.operation === "finish") return terminal.result.then(() => {}, () => {});
            if (!terminal) terminal = { operation: "discard", result: discard().finally(() => activeScopes.delete(scope)) };
            return terminal.result;
        };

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
                const scan = options => execute("scan", { options: { ...options, index } }).then(decode);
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
                    async *openCursor(query, direction = "next") {
                        const bounds = JSON.parse(JSON.stringify(range(query)));
                        let position, limit = 128;
                        for (;;) {
                            const rows = await scan({ ...bounds, direction, ...position, limit });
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
                    },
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
            count: (store, query) => objectStore(store).count(query),
            finish,
            [asyncDispose]: dispose,
            ...editor,
        });
    }

    return freeze({
        storage: freeze({ plugin: (scope) => call("storage.plugin", { scope }) }), assets, containerFS, library,
        assertIdle() {
            if (activeScopes.size) throw new Error("Release every Library scope with await using or await finish() before returning.");
        },
    });
}
