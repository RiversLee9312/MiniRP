// The plugin isolate and the Code Mode guest share one tagged JSON representation.
// Only the host's Asset stream protocol may carry unbounded binary content.
function createBinaryCodec() {
    const limit = 8 * 1024 * 1024;
    async function encode(value, depth = 0) {
        if (depth > 64) throw new RangeError("Value is too deeply nested.");
        if (value instanceof Blob || value instanceof ArrayBuffer || value instanceof Uint8Array) {
            if ((value instanceof Blob ? value.size : value.byteLength) > limit)
                throw new RangeError("Use an Asset URL for binary content over 8 MiB.");
            if (value instanceof Blob)
                return { $minirpBinary: "blob", type: value.type, base64: new Uint8Array(await value.arrayBuffer()).toBase64() };
            if (value instanceof ArrayBuffer) return { $minirpBinary: "buffer", base64: new Uint8Array(value).toBase64() };
            return { $minirpBinary: "bytes", base64: value.toBase64() };
        }
        if (Array.isArray(value)) return Promise.all(value.map(item => encode(item, depth + 1)));
        if (value && typeof value === "object") {
            if (Object.hasOwn(value, "$minirpBinary")) throw new TypeError("Reserved binary field.");
            const fields = Object.create(null);
            for (const [key, item] of Object.entries(value)) fields[key] = await encode(item, depth + 1);
            return fields;
        }
        if (value !== null && !["number", "boolean", "string"].includes(typeof value) ||
            typeof value === "number" && !Number.isFinite(value)) throw new TypeError("Unsupported value.");
        return value;
    }
    function decode(value) {
        if (value && typeof value === "object") {
            if (Object.hasOwn(value, "$minirpBinary")) {
                const tag = value.$minirpBinary;
                const encoded = value.base64;
                const legacy = encoded === undefined && Array.isArray(value.bytes);
                if (!["blob", "buffer", "bytes"].includes(tag) ||
                    !legacy && (typeof encoded !== "string" || encoded.length > Math.ceil(limit / 3) * 4 || "bytes" in value))
                    throw new TypeError("Invalid binary value.");
                // Read old Library entries without rewriting the source database.
                const bytes = legacy ? Uint8Array.from(value.bytes) : Uint8Array.fromBase64(encoded);
                if (bytes.byteLength > limit || !legacy && bytes.toBase64() !== encoded)
                    throw new TypeError("Invalid binary encoding.");
                if (tag === "buffer") return bytes.buffer;
                if (tag === "blob") return new Blob([bytes], { type: value.type });
                return bytes;
            }
            for (const key of Object.keys(value)) value[key] = decode(value[key]);
        }
        return value;
    }
    const wrap = invoke => async (input = {}) => decode(await invoke(await encode(input)));
    return Object.freeze({ encode, decode, wrap });
}

// Bare V8 and PsychoScript do not provide the browser File API.
function createBinaryBlob() {
    const storage = new WeakMap();
    return class Blob {
        constructor(parts = [], { type = "" } = {}) {
            const arrays = parts.map(part => {
                if (part instanceof Blob) return storage.get(part);
                if (ArrayBuffer.isView(part)) return new Uint8Array(part.buffer, part.byteOffset, part.byteLength);
                if (part instanceof ArrayBuffer) return new Uint8Array(part);
                if (typeof TextEncoder !== "undefined") return new TextEncoder().encode(String(part));
                const utf8 = unescape(encodeURIComponent(String(part).toWellFormed()));
                return Uint8Array.from(utf8, c => c.charCodeAt(0));
            });
            const data = new Uint8Array(arrays.reduce((n, bytes) => n + bytes.length, 0));
            let offset = 0;
            for (const bytes of arrays) { data.set(bytes, offset); offset += bytes.length; }
            storage.set(this, data);
            this.type = /[^ -~]/.test(type) ? "" : type.toLowerCase();
            Object.freeze(this);
        }
        get size() { return storage.get(this).length; }
        slice(start, end, type) { return new Blob([storage.get(this).slice(start, end)], { type }); }
        async arrayBuffer() { return storage.get(this).slice().buffer; }
        async bytes() { return storage.get(this).slice(); }
        async text() {
            const data = storage.get(this);
            if (typeof TextDecoder !== "undefined") return new TextDecoder().decode(data);
            let encoded = "";
            for (let i = 0; i < data.length; i += 8192)
                encoded += String.fromCharCode(...data.subarray(i, i + 8192));
            return decodeURIComponent(escape(encoded));
        }
        stream() {
            const data = storage.get(this);
            let offset = 0;
            return new ReadableStream({ type: "bytes", pull(controller) {
                if (offset >= data.length) { controller.close(); return; }
                controller.enqueue(data.slice(offset, offset + 65536));
                offset += 65536;
            } });
        }
    };
}
