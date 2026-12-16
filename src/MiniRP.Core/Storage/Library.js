if (typeof Blob === "undefined") globalThis.Blob = createBinaryBlob();

function createStorageApi(call, transactions) {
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

    const library = freeze({
        embed: text => call("library.embed", { text }),
        async open(url, { version, upgrade } = {}) {
            const request = (method, args = {}) => call("library." + method, { ...args, url });
            let schema = await request("open");
            let busy = false, closed = false;
            function transaction(stores, mode, upgrading = false) {
                if (busy || closed) throw new Error("The library is busy or closed.");
                busy = true;
                let active = true, revision = 0, pending = 1, hold = upgrading;
                let resolveDone, rejectDone;
                const done = new Promise((resolve, reject) => { resolveDone = resolve; rejectDone = reject; });
                done.catch(() => {});
                const finish = (error) => {
                    active = false; busy = false; transactions.delete(idle);
                    if (error) rejectDone(error); else resolveDone();
                };
                const begin = request("begin", { stores: Array.isArray(stores) ? stores : [stores], mode, version });
                begin.then(() => { pending--; }, finish);
                function idle() {
                    if (!active || pending || hold) return;
                    active = false;
                    request("commit").then(value => { schema = value; finish(); }, finish);
                }
                transactions.add(idle);
                const invoke = (method, args) => {
                    if (!active) return Promise.reject(new Error("Inactive transaction."));
                    pending++;
                    return begin.then(() => request(method, args)).then(result => { pending--; return result; }, error => {
                        pending--; finish(error); throw error;
                    });
                };
                function objectStore(store) {
                    const execute = (method, args) => invoke(method, { ...args, store }).then(result => {
                        if (["add", "put", "delete", "clear", "createIndex", "deleteIndex"].includes(method)) revision++;
                        return result;
                    });
                    function reader(index) {
                        const exact = key => {
                            if (key == null || typeof key === "number" && !Number.isFinite(key))
                                throw new TypeError("Expected a Library key.");
                            return { only: key };
                        };
                        const range = input => input == null ? {} :
                            typeof input === "object" && !Array.isArray(input) ? input : exact(input);
                        const copyKey = key => Array.isArray(key) ? key.map(copyKey) : key;
                        const scan = options => execute("scan", { options: { ...options, index } }).then(decode);
                        return {
                            async get(key) { return (await scan({ ...exact(key), limit: 1 }))[0]?.value; },
                            async getKey(key) { return (await scan({ ...exact(key), limit: 1 }))[0]?.primaryKey; },
                            count: query => execute("count", { options: { ...range(query), index } }),
                            async getAll(query, count) {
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
                                        // Keep the continuation independent of objects exposed to callers.
                                        position = { afterKey: copyKey(row.key), afterPrimaryKey: copyKey(row.primaryKey) };
                                        yield row;
                                        if (revision !== scannedRevision) break;
                                    }
                                    // Writes invalidate prefetched rows. Read singly during a
                                    // mutation loop, then grow back to full pages for stable scans.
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
                    return freeze({
                        ...reader(),
                        async add(value, key) { return execute("add", { key, value: await encode(value) }); },
                        async put(value, key) { return execute("put", { key, value: await encode(value) }); },
                        delete: key => execute("delete", { key }),
                        clear: () => execute("clear"),
                        createIndex: (index, keyPath, options) => execute("createIndex", { index, options: { ...options, keyPath } }),
                        deleteIndex: index => execute("deleteIndex", { index }),
                        index: name => freeze(reader(name)),
                    });
                }
                const names = Array.isArray(stores) ? stores : [stores];
                const tx = freeze({
                    objectStore,
                    get store() { return names.length === 1 ? objectStore(names[0]) : undefined; },
                    done,
                    abort() {
                        if (!active) throw new Error("Inactive transaction.");
                        active = false;
                        begin.then(() => request("abort")).then(() => finish(new Error("Transaction aborted.")), finish);
                    },
                    async createObjectStore(store, options) {
                        await invoke("createStore", { store, options });
                        return objectStore(store);
                    },
                    deleteObjectStore: store => invoke("deleteStore", { store }),
                });
                return { tx, release: () => { hold = false; } };
            }
            try {
                version ??= schema.version || 1;
                if (!Number.isSafeInteger(version) || version < 1 || version > 2147483647 || version < schema.version)
                    throw new RangeError("Invalid Library version.");
                if (version > schema.version) {
                    const { tx, release } = transaction([], "versionchange", true);
                    try { await upgrade?.(tx, schema.version, version); release(); await tx.done; }
                    catch (error) { try { tx.abort(); } catch {} await tx.done.catch(() => {}); throw error; }
                }
            } catch (error) {
                await request("close");
                throw error;
            }
            async function single(store, method, args, mode = "readonly") {
                if (typeof store !== "string") throw new TypeError("Expected a single store name.");
                const { tx } = transaction(store, mode);
                try {
                    const value = await tx.store[method](...args);
                    await tx.done;
                    return value;
                } catch (error) {
                    try { tx.abort(); } catch {}
                    await tx.done.catch(() => {});
                    throw error;
                }
            }
            return freeze({
                get: (store, key) => single(store, "get", [key]),
                getKey: (store, key) => single(store, "getKey", [key]),
                getAll: (store, query, count) => single(store, "getAll", [query, count]),
                count: (store, query) => single(store, "count", [query]),
                add: (store, value, key) => single(store, "add", [value, key], "readwrite"),
                put: (store, value, key) => single(store, "put", [value, key], "readwrite"),
                delete: (store, key) => single(store, "delete", [key], "readwrite"),
                clear: store => single(store, "clear", [], "readwrite"),
                get diagnostic() { return schema.diagnostic; },
                get version() { return schema.version; },
                get objectStoreNames() { return Object.keys(schema.stores); },
                transaction(stores, mode = "readonly") {
                    if (arguments.length > 2) throw new TypeError("Transaction callbacks are not supported.");
                    if (mode !== "readonly" && mode !== "readwrite") throw new TypeError("Invalid transaction mode.");
                    return transaction(stores, mode).tx;
                },
                async close() {
                    if (busy) throw new Error("The library has an active transaction.");
                    if (!closed) { closed = true; await request("close"); }
                },
            });
        }
    });
    return freeze({ storage: freeze({ plugin: (scope) => call("storage.plugin", {scope}) }), assets, containerFS, library });
}
