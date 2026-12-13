(() => {
    "use strict";
    const parse = JSON.parse.bind(JSON);
    const stringify = JSON.stringify.bind(JSON);
    const freeze = Object.freeze;
    const Bytes = Uint8Array;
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
        }));
        const assetHandles = new WeakMap();
        const hostFailures = new WeakMap();
        const requests = [];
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
                const storage = createStorageApi(call);
                const groups = freeze({
                    skills: freeze({
                        list: () => call("skills.list", {}),
                        async open(url) {
                            const info = (await call("skills.list", {})).find(item => item.url === url);
                            if (!info) throw new Error("Skill unavailable.");
                            if (url.startsWith("minirp://skills/minirp.api/")) return surface[info.name];
                            return groups.actions.stub(info.service);
                        }
                    }),
                    storage: freeze({ ...storage.storage, workspace: () => call("storage.workspace", {}) }),
                    workspace: freeze({
                        shell: (container, command, options = {}) => call("workspace.shell", {
                            container, command, seconds: options.seconds, memory_mib: options.memoryMiB,
                        }),
                    }),
                    containerFS: storage.containerFS,
                    library: storage.library,
                    environment: freeze(info.environment),
                    harness: bind("harness", ["getSessionInfo", "readSession", "readChat", "listPresets", "listChats", "listRooms", "readRoom", "createChat", "createRoom", "createPreset", "send", "steer", "insertSystemMessage", "createTemporarySession", "runTemporary", "closeTemporary", "renameChat", "renameRoom", "generateTitle", "getWorldDate", "setWorldDate", "branchChat", "generate"]),
                    ...(info.development ? {
                        development: bind("development", ["run"]),
                        manual: bind("manual", ["read"]),
                        subagents: bind("subagents", ["run"]),
                        assetEdit: bind("assetEdit", ["binPatch", "textEdit"]),
                        research: bind("research", ["request", "local", "normalize", "backend", "register", "registerAll", "cached",
                            "recall", "selection", "metadata", "retain"]),
                        assetView: freeze({
                            grep: (args) => call("assetView.grep", args),
                            rawGrep: (args) => call("assetView.rawGrep", args),
                            present(url, resource) {
                                const handle = resource === undefined ? undefined : assetHandles.get(resource);
                                if (resource !== undefined && !handle) throw new TypeError("Expected an open codec output.");
                                return call("assetView.present", { url, handle });
                            },
                        }),
                    } : {}),
                    network: bind("network", ["curl"]),
                    picker: bind("picker", ["media", "file"]),
                    attachments: freeze({
                        open: ({ id }) => openContent("attachments.open", { id }),
                        ...(info.legacy ? bind("attachments", ["read"]) : {}),
                    }),
                    secrets: bind("secrets", ["status", "authorize", "poll", "refresh", "request", "revoke"]),
                    hooks: freeze({
                        source(url) {
                            const service = info.services[url];
                            if (!service?.emit) throw new Error("Only the owner may emit to this service.");
                            const fields = Object.create(null);
                            for (const [name, source] of Object.entries(service.hooks))
                                fields[name] = freeze({ async emit(data) {
                                    await call("hooks.source", { url: source, data });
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
                                target[method] = (input = {}) => call("actions.call", { url, method, input });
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
                            return new Bytes(await call("text.encode", { ...options, text }));
                        },
                        decode(bytes, options = {}) {
                            if (!(bytes instanceof Bytes) || bytes.byteLength > chunkSize)
                                throw new TypeError("Expected up to 64 KiB of bytes.");
                            return call("text.decode", { ...options, bytes: Array.from(bytes) });
                        },
                        read: (url, options = {}) => call("text.read", { ...options, url }),
                    }),
                    media: bind("media", ["ffmpeg", "ffprobe"]),
                    ...(info.viewer ? {
                        image: freeze({
                            metadata: (url) => call("codecs.image_metadata", { url }),
                            preview: (url, options = {}) => openContent("codecs.image_preview", { ...options, url }),
                            decode: (url) => openContent("codecs.image_decode", { url }),
                            encode: (url, options = {}) => openContent("codecs.image_encode", { ...options, url }),
                        }),
                        viewer: freeze({
                            videoMetadata: (url) => call("codecs.video_metadata", { url }),
                            decodeFrame: (url, options = {}) => openContent("codecs.video_frame", { ...options, url }),
                            decodeAudio: (url, options = {}) => openContent("codecs.audio_clip", { ...options, url }),
                            encodeVideo: (url, options = {}) => openContent("codecs.video_encode", { ...options, url }),
                            encodeAudio: (url, options = {}) => openContent("codecs.audio_clip", { ...options, url }),
                        }),
                    } : {}),
                    pdf: freeze({
                        metadata: (url) => call("codecs.pdf_metadata", { url }),
                        renderPage: (url, options = {}) => openContent("codecs.pdf_page", { ...options, url }),
                        createPage: (url) => openContent("codecs.pdf_create_page", { url }),
                    }),
                    ...(info.legacy ? { url: bind("url", ["open"]) } : {}),
                });
                const surface = Object.create(null);
                surface.environment = groups.environment;
                for (const [name, methods] of Object.entries(info.hostSkills)) {
                    const implementation = groups[name];
                    const exported = Object.create(null);
                    for (const method of methods) {
                        if (!Object.hasOwn(implementation, method) || typeof implementation[method] !== "function")
                            throw new Error("Missing host Skill method: " + name + "." + method);
                        exported[method] = implementation[method];
                    }
                    surface[name] = freeze(exported);
                }
                if (info.development) {
                    for (const name of ["development","manual","subagents","assetEdit","research","assetView","viewer","image"])
                        surface[name] = groups[name];
                }
                const api = freeze(surface);
                Promise.resolve().then(() => {
                    if (info.service) {
                        const service = globalThis.services?.[info.service];
                        if (!service || !Object.hasOwn(service, info.handler) || typeof service[info.handler] !== "function")
                            throw new Error("Missing service method: " + info.handler);
                        const { sender, agent } = info.event;
                        return service[info.handler](info.event.arguments, api, freeze({sender, agent}));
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
                return stringify({ ...state, requests: requests.splice(0), flows: flowRequests.splice(0) });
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
