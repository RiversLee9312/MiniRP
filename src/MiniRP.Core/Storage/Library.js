// V8 is hosted without the browser's File API. Keep Blob contents immutable.
if (typeof Blob === "undefined") {
    globalThis.Blob = class Blob {
        #data;
        constructor(parts = [], { type = "" } = {}) {
            const arrays = parts.map(part => {
                if (part instanceof Blob) return part.#data;
                if (ArrayBuffer.isView(part)) return new Uint8Array(part.buffer, part.byteOffset, part.byteLength);
                if (part instanceof ArrayBuffer) return new Uint8Array(part);
                const utf8 = unescape(encodeURIComponent(String(part).toWellFormed()));
                return Uint8Array.from(utf8, c => c.charCodeAt(0));
            });
            this.#data = new Uint8Array(arrays.reduce((n, bytes) => n + bytes.length, 0));
            let offset = 0;
            for (const bytes of arrays) { this.#data.set(bytes, offset); offset += bytes.length; }
            this.type = /[^ -~]/.test(type) ? "" : type.toLowerCase();
            Object.freeze(this);
        }
        get size() { return this.#data.length; }
        slice(start, end, type) { return new Blob([this.#data.slice(start, end)], { type }); }
        async arrayBuffer() { return this.#data.slice().buffer; }
        async bytes() { return this.#data.slice(); }
        async text() {
            let encoded = "";
            for (let i = 0; i < this.size; i += 8192)
                encoded += String.fromCharCode(...this.#data.subarray(i, i + 8192));
            return decodeURIComponent(escape(encoded));
        }
        stream() {
            const data = this.#data;
            let offset = 0;
            return new ReadableStream({ type: "bytes", pull(controller) {
                if (offset >= data.length) { controller.close(); return; }
                controller.enqueue(data.slice(offset, offset + 65536));
                offset += 65536;
            } });
        }
    };
}

function createStorageApi(call) {
    "use strict";
    const freeze = Object.freeze;
    const containerFS = freeze({
        getFile: (url, path, { create = false } = {}) => call("containerFS.file", { url, path, create }),
        getDirectory: (url, path, { create = false } = {}) => call("containerFS.directory", { url, path, create }),
        entries: (url, path = "") => call("containerFS.list", { url, path }),
        stat: url => call("containerFS.stat", { url }),
        move: (url, path) => call("containerFS.move", { url, path }),
        remove: url => call("containerFS.remove", { url }),
        open: (url, access = ["read"]) => call("containerFS.open", { url, access }),
        close: url => call("containerFS.close", { url }),
    });
    const assets = freeze({
        grant: (url, recipient, access) => call("assets.grant", { url, recipient, access }),
        revoke: (url, grant) => call("assets.revoke", { url, grant }),
        async write(url, source) {
            if (source instanceof Blob) source = source.stream();
            if (source instanceof ArrayBuffer) source = new Uint8Array(source);
            if (source instanceof Uint8Array) source = [source];
            await call("assets.writeStart", { url });
            try {
                for await (const chunk of source) {
                    if (!(chunk instanceof Uint8Array)) throw new TypeError("Expected bytes.");
                    for (let i = 0; i < chunk.length; i += 65536)
                        await call("assets.writeChunk", { url, bytes: Array.from(chunk.subarray(i, i + 65536)) });
                }
                await call("assets.writeCommit", { url });
            } catch (error) {
                await call("assets.writeAbort", { url }).catch(() => {});
                throw error;
            }
        },
    });

    async function encode(value) {
        if (value instanceof Blob) return { $minirpBinary: "blob", type: value.type, bytes: Array.from(new Uint8Array(await value.arrayBuffer())) };
        if (value instanceof ArrayBuffer) return { $minirpBinary: "buffer", bytes: Array.from(new Uint8Array(value)) };
        if (value instanceof Uint8Array) return { $minirpBinary: "bytes", bytes: Array.from(value) };
        if (Array.isArray(value)) return Promise.all(value.map(encode));
        if (value && typeof value === "object") {
            if (Object.hasOwn(value, "$minirpBinary")) throw new TypeError("Reserved Library field.");
            const fields = Object.create(null);
            for (const [key, item] of Object.entries(value)) fields[key] = await encode(item);
            return fields;
        }
        if (value !== null && !["number", "boolean", "string"].includes(typeof value) ||
            typeof value === "number" && !Number.isFinite(value)) throw new TypeError("Unsupported Library value.");
        return value;
    }

    function decode(value) {
        if (value && typeof value === "object") {
            if (Object.hasOwn(value, "$minirpBinary")) {
                const bytes = Uint8Array.from(value.bytes);
                if (value.$minirpBinary === "buffer") return bytes.buffer;
                if (value.$minirpBinary === "blob") return new Blob([bytes], { type: value.type });
                return bytes;
            }
            for (const key of Object.keys(value)) value[key] = decode(value[key]);
        }
        return value;
    }

    const library = freeze({
        embed: text => call("library.embed", { text }),
        async open(url, { version, upgrade } = {}) {
            const request = (method, args = {}) => call("library." + method, { ...args, url });
            let schema = await request("open");
            let busy = false, closed = false;
            async function transaction(stores, mode, run) {
                if (busy || closed) throw new Error("The library is busy or closed.");
                busy = true;
                let active = false;
                const invoke = (method, args) => {
                    if (!active) throw new Error("Inactive transaction.");
                    return request(method, args);
                };
                function objectStore(store) {
                    const execute = (method, args) => invoke(method, { ...args, store });
                    function reader(index) {
                        const range = input => input !== undefined && (input === null || typeof input !== "object" || Array.isArray(input))
                            ? { only: input } : input;
                        const scan = options => execute("scan", { options: { ...options, index } }).then(decode);
                        return {
                            async get(key) { return (await scan({ only: key, limit: 1 }))[0]?.value; },
                            async getKey(key) { return (await scan({ only: key, limit: 1 }))[0]?.primaryKey; },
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
                                let offset = 0;
                                for (;;) {
                                    const rows = await scan({ ...range(query), direction, offset, limit: 128 });
                                    yield* rows;
                                    if (rows.length < 128) break;
                                    offset += rows.length;
                                }
                            },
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
                try {
                    await request("begin", { stores: Array.isArray(stores) ? stores : [stores], mode, version });
                    active = true;
                    const tx = freeze({
                        objectStore,
                        async createObjectStore(store, options) {
                            await invoke("createStore", { store, options });
                            return objectStore(store);
                        },
                        deleteObjectStore: store => invoke("deleteStore", { store }),
                    });
                    const result = await run(tx);
                    active = false;
                    schema = await request("commit");
                    return result;
                } catch (error) {
                    active = false;
                    await request("abort").catch(() => {});
                    throw error;
                } finally { busy = false; }
            }
            try {
                version ??= schema.version || 1;
                if (!Number.isSafeInteger(version) || version < 1 || version > 2147483647 || version < schema.version)
                    throw new RangeError("Invalid Library version.");
                if (version > schema.version)
                    await transaction([], "versionchange", tx => upgrade?.(tx, schema.version, version));
            } catch (error) {
                await request("close");
                throw error;
            }
            return freeze({
                get version() { return schema.version; },
                get objectStoreNames() { return Object.keys(schema.stores); },
                transaction(stores, mode, run) {
                    if (mode !== "readonly" && mode !== "readwrite") throw new TypeError("Invalid transaction mode.");
                    return transaction(stores, mode, run);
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
