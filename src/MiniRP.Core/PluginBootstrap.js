(() => {
    "use strict";
    const parse = JSON.parse.bind(JSON);
    const stringify = JSON.stringify.bind(JSON);
    const freeze = Object.freeze;
    const Bytes = Uint8Array;
    const wire = createBinaryCodec();
    const Stream = ReadableStream;
    const slice = Function.call.bind(Bytes.prototype.slice);
    const reader = Function.call.bind(Stream.prototype.getReader);
    const chunkSize = 65536;
    for (const name of ["WebAssembly", "SharedArrayBuffer", "Atomics"]) {
        if (Object.prototype.hasOwnProperty.call(globalThis, name))
            Object.defineProperty(globalThis, name, { value: undefined, writable: false, configurable: false });
    }
    function invocation() {
        let nextId = 0;
        const pending = new Map();
        const flowRequests = [];
        const flows = createFlows((url, mode, reader) => new Promise((resolve, reject) => {
            if (closed) throw new Error("Plugin call is closed.");
            const id = ++nextId;
            pending.set(id, { resolve, reject });
            flowRequests.push({ id, url, mode, reader });
        }), wire.decode);
        const assetHandles = new WeakMap();
        const hostFailures = new WeakMap();
        const requests = [];
        const libraryTransactions = new Set();
        let state = { done: false };
        let output;
        let remainder;
        let bytes;
        let closed = false;
        const call = (method, args) => new Promise((resolve, reject) => {
            if (closed) throw new Error("Plugin call is closed.");
            const id = ++nextId;
            pending.set(id, { resolve, reject });
            requests.push({ id, method, args });
        });
        const bind = (group, names) => freeze(Object.fromEntries(names.map(name =>
            [name, (args = {}) => call(group + "." + name, args)])));
        async function openContent(method, args) {
            const { handle, length, mimeType, ...metadata } = await call(method, args);
            const body = new Stream({
                type: "bytes",
                async pull(controller) {
                    const part = await call("assets.pull", { handle });
                    if (part === null || part === undefined) {
                        controller.close();
                        controller.byobRequest?.respond(0);
                    } else controller.enqueue(part);
                },
                cancel() { return call("assets.close", { handle }); },
            });
            const result = freeze({ body, length, mimeType, ...metadata });
            assetHandles.set(result, handle);
            return result;
        }
        const openAsset = (url, options = {}) => openContent("assets.open", { url, options });

        async function readAsset(url, options) {
            const opened = await openAsset(url, options);
            const source = reader(opened.body);
            try {
                const parts = [];
                let length = 0;
                for (;;) {
                    const part = await source.read();
                    if (part.done) break;
                    length += part.value.byteLength;
                    if (length > 8 * 1024 * 1024) throw new RangeError("Use assets.open() for assets larger than 8 MiB.");
                    parts.push(part.value);
                }
                const result = new Bytes(length);
                let offset = 0;
                for (const part of parts) {
                    result.set(part, offset);
                    offset += part.byteLength;
                }
                return freeze({ mimeType: opened.mimeType, bytes: result });
            } finally { await source.cancel(); }
        }

        function fail(error) {
            state = { done: true, error: String(error?.message ?? error), diagnostic: hostFailures.get(error) };
        }
        return freeze({
            start(payload) {
                const info = parse(payload);
                const storage = createStorageApi(call, libraryTransactions);
                const groups = freeze({
                    skills: freeze({
                        list: () => call("skills.list", {}),
                        async inspect(url) {
                            const info = (await call("skills.list", {})).find(item => item.url === url);
                            if (!info) throw new Error("Skill unavailable.");
                            return info;
                        },
                        async open(url) {
                            const info = await groups.skills.inspect(url);
                            if (url.startsWith("minirp://skills/minirp.api/")) return surface[info.name];
                            return groups.actions.stub(info.service);
                        }
                    }),
                    storage: freeze({
                        async getContainer(kind, scope) {
                            if (kind === "plugin") return storage.storage.plugin(scope);
                            if (kind === "workspace" && scope === undefined) return call("storage.workspace", {});
                            throw new TypeError("Unknown container or unsupported scope.");
                        },
                        async getLibrary(kind, scope) {
                            if (kind === "sessions") return call("storage.sessions", scope ?? {});
                            if (kind !== "state" || !scope) throw new TypeError("Expected a scoped state Library.");
                            const container = await storage.storage.plugin(scope);
                            const file = await storage.containerFS.getFile(container, "state.library");
                            return storage.containerFS.open(file, ["read", "write"]);
                        },
                    }),
                    workspace: freeze({
                        async shell(...args) {
                            if (args.length !== 1 || !args[0] || typeof args[0] !== "object" || Array.isArray(args[0]))
                                throw new TypeError("Workspace.shell expects one command object.");
                            return call("workspace.shell", args[0]);
                        },
                        waitShell: args => call("workspace.waitShell", args),
                    }),
                    containerFS: storage.containerFS,
                    library: freeze({
                        embed: storage.library.embed,
                        async openDB(url, version, options = {}) {
                            if (version !== undefined && (!Number.isSafeInteger(version) || version < 1))
                                throw new TypeError("Expected a positive integer Library version.");
                            return storage.library.open(url, { version, upgrade: options.upgrade });
                        }
                    }),
                    environment: freeze(info.environment),
                    assetView: freeze({
                        present({ url, resource }) {
                            const handle = resource === undefined ? undefined : assetHandles.get(resource);
                            if (resource !== undefined && !handle) throw new TypeError("Expected an open codec output.");
                            return call("assetView.present", { url, resource: handle });
                        },
                    }),
                    attachments: freeze({
                        open: ({ id }) => openContent("attachments.open", { id }),
                        ...(info.legacy ? bind("attachments", ["read"]) : {}),
                    }),
                    hooks: freeze({
                        source(url) {
                            const service = info.services[url];
                            if (!service?.emit) throw new Error("Only the owner may emit to this service.");
                            const fields = Object.create(null);
                            for (const [name, source] of Object.entries(service.hooks))
                                fields[name] = freeze({ async emit(data) {
                                    await call("hooks.source", { url: source, data: await wire.encode(data) });
                                }});
                            return freeze(fields);
                        },
                        stateFlow: flows.stateFlow,
                        sharedFlow: flows.sharedFlow
                    }),
                    actions: freeze({
                        ...bind("actions", ["publishOutput"]),
                        stub(url) {
                            if (!info.services[url]?.read) throw new Error("Action unavailable.");
                            const service = info.services[url];
                            const target = Object.create(null);
                            for (const method of service.methods)
                                target[method] = wire.wrap(input => call("actions.call", { url, method, input }));
                            for (const [name, source] of Object.entries(service.hooks))
                                target[name] = flows.field(source);
                            return freeze(target);
                        },
                    }),
                    assets: freeze({
                        ...storage.assets,
                        url(id) {
                            if (typeof id !== "string" || !/^[a-z][a-z0-9_-]{0,47}$/.test(id)) throw new TypeError("Invalid asset ID.");
                            return "minirp://assets/" + info.packageName + "/" + id;
                        },
                        open: openAsset, read: readAsset, describe: (url) => call("assets.describe", { url }),
                        notifyChanged: (url) => call("assets.notifyChanged", { url }),
                    }),
                    text: freeze({
                        async encode(text, options = {}) {
                            if (typeof text !== "string") throw new TypeError("Expected text.");
                            return Bytes.fromBase64(await call("text.encode", { ...options, text }));
                        },
                        decode(bytes, options = {}) {
                            if (!(bytes instanceof Bytes) || bytes.byteLength > chunkSize)
                                throw new TypeError("Expected up to 64 KiB of bytes.");
                            return call("text.decode", { ...options, base64: bytes.toBase64() });
                        },
                        read: (url, options = {}) => call("text.read", { ...options, url }),
                    }),
                    image: freeze({
                        metadata: (url) => call("codecs.image_metadata", { url }),
                        preview: (url, options = {}) => openContent("codecs.image_preview", { ...options, url }),
                    }),
                    viewer: freeze({
                        videoMetadata: (url) => call("codecs.video_metadata", { url }),
                        decodeFrame: (url, options = {}) => openContent("codecs.video_frame", { ...options, url }),
                        decodeAudio: (url, options = {}) => openContent("codecs.audio_clip", { ...options, url }),
                    }),
                    pdf: freeze({
                        metadata: (url) => call("codecs.pdf_metadata", { url }),
                        renderPage: (url, options = {}) => openContent("codecs.pdf_page", { ...options, url }),
                        createPage: (url) => openContent("codecs.pdf_create_page", { url }),
                    }),
                    ...(info.legacy ? { url: bind("url", ["open"]) } : {}),
                });
                const surface = Object.create(null);
                surface.Ripgrep = createRipgrep(async (method, args) => wire.decode(await call("Ripgrep." + method, await wire.encode(args))));
                surface.environment = groups.environment;
                const self = freeze(info.executionInfo);
                const upstream = freeze(info.callerInfo);
                surface.Harness = freeze({
                    selfUUID: self.uuid, callerUUID: upstream.uuid,
                    execution: self.execution, callerExecution: upstream.execution,
                    async getCaller() { return upstream; },
                    async getExecution(id = self.execution) {
                        if (id === self.execution) return self;
                        if (id === upstream.execution) return upstream;
                        throw new Error("Execution unavailable.");
                    }
                });
                for (const [name, {name: symbol, methods}] of Object.entries(info.hostSkills)) {
                    // Object-argument RPC methods bind directly from the authorized catalog.
                    // Only streams, codecs and local helpers need a custom implementation.
                    const implementation = surface[name] ?? groups[name] ?? bind(name, methods);
                    const exported = Object.create(null);
                    for (const method of methods) {
                        if (!Object.hasOwn(implementation, method) || (typeof implementation[method] !== "function" && name !== "Harness"))
                            throw new Error("Missing host Skill method: " + name + "." + method);
                        exported[method] = implementation[method];
                    }
                    surface[symbol] = freeze(exported);
                }
                const api = freeze(surface);
                Promise.resolve().then(() => {
                    if (info.service) {
                        const service = globalThis.services?.[info.service];
                        if (!service || !Object.hasOwn(service, info.handler) || typeof service[info.handler] !== "function")
                            throw new Error("Missing service method: " + info.handler);
                        return Promise.resolve(service[info.handler](wire.decode(info.event.arguments), api))
                            .then(result => wire.encode(result ?? null));
                    }
                    const handler = globalThis.handlers?.[info.handler];
                    if (typeof handler !== "function") throw new Error("Missing plugin handler: " + info.handler);
                    return handler(freeze(info.event), api);
                }).then(result => {
                    if (!info.binary) {
                        state = { done: true, result: result ?? null };
                        return;
                    }
                    if (result instanceof Bytes) remainder = result;
                    else if (result instanceof Stream) output = reader(result);
                    else throw new TypeError("An asset handler must return Uint8Array or ReadableStream.");
                    state = { ready: true };
                }).catch(fail);
            },
            reply(payload, chunk) {
                const reply = parse(payload);
                const { id = reply.flow, result, error, diagnostic } = reply;
                const responder = pending.get(id);
                if (!responder) throw new Error("Unknown plugin API request");
                pending.delete(id);
                if (error) {
                    const failure = new Error(error);
                    if (diagnostic) hostFailures.set(failure, diagnostic);
                    responder.reject(failure);
                } else responder.resolve(reply.flow ? reply : chunk ?? result);
            },
            pull() {
                state = {};
                Promise.resolve().then(async () => {
                    while ((!remainder || remainder.byteLength === 0) && output) {
                        const part = await output.read();
                        if (part.done) { output = undefined; break; }
                        if (!(part.value instanceof Bytes)) throw new TypeError("Asset chunks must be Uint8Array.");
                        remainder = part.value;
                    }
                    if (!remainder?.byteLength) { state = { done: true }; return; }
                    bytes = slice(remainder, 0, chunkSize);
                    remainder = remainder.subarray(bytes.byteLength);
                    state = { ready: true, binary: true };
                }).catch(fail);
            },
            finish(abort) {
                closed = true;
                try {
                    if (abort && output) void output.cancel().catch(() => {});
                } finally {
                    for (const responder of pending.values()) responder.reject(new Error("Plugin call is closed."));
                    pending.clear();
                    requests.length = 0;
                    output = remainder = bytes = undefined;
                }
            },
            takeBytes() {
                const chunk = bytes;
                bytes = undefined;
                return chunk;
            },
            poll() {
                for (const idle of libraryTransactions) idle();
                return stringify({ ...(libraryTransactions.size ? { ...state, done: false } : state), requests: requests.splice(0), flows: flowRequests.splice(0) });
            }
        });
    }

    const runs = new Map();
    function run(id) {
        const current = runs.get(id);
        if (!current) throw new Error("Plugin call is closed.");
        return current;
    }
    const bridge = freeze({
        start(id, payload) {
            if (runs.has(id) || runs.size >= 32) throw new Error("Too many active calls for this plugin.");
            const current = invocation();
            runs.set(id, current);
            current.start(payload);
        },
        reply(id, payload, bytes) { run(id).reply(payload, bytes); },
        pull(id) { run(id).pull(); },
        takeBytes(id) { return run(id).takeBytes(); },
        poll(id) { return run(id).poll(); },
        finish(id, abort) {
            const current = runs.get(id);
            runs.delete(id);
            current?.finish(abort);
        },
    });
    Object.defineProperty(globalThis, "__minirp", { value: bridge, writable: false, configurable: false });
})();
