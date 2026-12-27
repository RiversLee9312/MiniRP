(() => {
    "use strict";
    const parse = JSON.parse.bind(JSON);
    const stringify = JSON.stringify.bind(JSON);
    const freeze = Object.freeze;
    const Bytes = Uint8Array;
    const asyncMethod = Object.getPrototypeOf(async function () {});
    const asyncGeneratorMethod = Object.getPrototypeOf(async function* () {});
    const wire = createBinaryCodec();
    const makeTaskClient = createTaskClient;
    const WeakReferences = WeakMap;
    const remember = Function.call.bind(WeakMap.prototype.set);
    const recall = Function.call.bind(WeakMap.prototype.get);
    const keys = Object.keys;
    const entries = Object.entries;
    const hasOwn = Object.hasOwn;
    const create = Object.create;
    const makeRecord = () => create(null);
    const Stream = ReadableStream;
    const slice = Function.call.bind(Bytes.prototype.slice);
    const reader = Function.call.bind(Stream.prototype.getReader);
    const chunkSize = 65536;
    for (const name of ["WebAssembly", "SharedArrayBuffer", "Atomics"]) {
        if (Object.prototype.hasOwnProperty.call(globalThis, name))
            Object.defineProperty(globalThis, name, { value: undefined, writable: false, configurable: false });
    }
    function invocation() {
        const cancellation = new AbortController();
        const signal = cancellation.signal;
        const abortReason = Object.assign(new Error("Execution cancelled."), {name: "AbortError"});
        if (!("reason" in signal))
            Object.defineProperty(signal, "reason", {get: () => signal.aborted ? abortReason : undefined});
        if (!("throwIfAborted" in signal))
            Object.defineProperty(signal, "throwIfAborted", {value: () => {
                if (signal.aborted) throw abortReason;
            }});
        let nextId = 0;
        const pending = new Map();
        const flowRequests = [];
        const flows = createFlows((source, mode, reader) => new Promise((resolve, reject) => {
            if (closed) throw new Error("Plugin call is closed.");
            const id = ++nextId;
            pending.set(id, { resolve, reject });
            flowRequests.push({ id, source, mode, reader });
        }), wire.decode);
        const outputInlineChars = 16 * 1024;
        const maxChunkChars = 16 * 1024;
        let pendingInput = null;
        let inputKind;
        let pendingOutput;
        let outputOffset = 0;
        const hostServices = new Map();
        const serviceClients = new Map();
        const hostFailures = new WeakMap();
        const requests = [];
        let state = { done: false };
        let output;
        let remainder;
        let bytes;
        let closed = false;
        let actionOutput;
        const call = (method, args) => new Promise((resolve, reject) => {
            if (closed) throw new Error("Plugin call is closed.");
            const id = ++nextId;
            pending.set(id, { resolve, reject });
            requests.push({ id, method, args });
        });
        const tickets = makeRecord();
        const returnedTasks = new WeakReferences();
        const tasks = makeTaskClient((operation, args) => call("skillTasks." + operation, args), wire, flows,
            (task, id) => {
                const ticket = tickets[id];
                if (!ticket) throw new Error("Missing host-issued task reference.");
                remember(returnedTasks, task, ticket);
            });

        function locateTaskResults(value, schema) {
            if (!schema) return value;
            if (schema.format === "action-task") {
                const locator = recall(returnedTasks, value);
                if (!locator) throw new TypeError("Only a host-issued task from this invocation can be returned.");
                return locator;
            }
            if (!value || typeof value !== "object") return value;
            if (Array.isArray(value)) {
                if (!schema.items) return value;
                const items = [];
                for (let i = 0; i < value.length; i++) items[i] = locateTaskResults(value[i], schema.items);
                return items;
            }
            if (schema.oneOf) {
                const variants = schema.oneOf.filter(variant => variant.required.every(key => hasOwn(value, key) &&
                    (!hasOwn(variant.properties[key], "const") || variant.properties[key].const === value[key])));
                if (variants.length !== 1) throw new TypeError("Expected exactly one declared result variant.");
                return locateTaskResults(value, variants[0]);
            }
            if (!schema.properties) return value;
            const fields = makeRecord();
            for (const key of keys(value))
                fields[key] = locateTaskResults(value[key], schema.properties[key]);
            return fields;
        }
        const bind = (group, names) => freeze(Object.fromEntries(names.map(name =>
            [name, (args = {}) => call(group + "." + name, args)])));
        const storage = createStorageApi(call);
        const streams = createActionStreams(() => closed, args => call("actions.streamNext", args),
            args => call("actions.streamClose", args), wire.encode, wire.decode);
        const openContent = storage.openContent;
        const openAsset = storage.assets.openRead;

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
                    if (length > 8 * 1024 * 1024) throw new RangeError("Use Assets.openRead() for assets larger than 8 MiB.");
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
            if (error?.name === "SuppressedError" && error.error === error.suppressed) error = error.error;
            state = { done: true, error: String(error?.message ?? error), diagnostic: hostFailures.get(error) };
        }
        function start(payload) {
                if (pendingInput !== null) throw new Error("Plugin input is incomplete.");
                const info = parse(payload);
                const groups = freeze({
                    skills: createSkillClient(
                        () => call("skills.list", {}),
                        url => call("skills.inspect", {url}),
                        info => groups.actions.stub(info.service),
                        () => call("skills.list", {})
                    ),
                    storage: freeze({
                        listLibraries: () => call("storage.listLibraries", {}),
                        async getContainer(kind, scope) {
                            if (kind === "plugin") return storage.storage.plugin(scope);
                            if (kind === "workspace" && scope === undefined) return call("storage.workspace", {});
                            throw new TypeError("Unknown container or unsupported scope.");
                        },
                        async getLibrary(kind, scope) {
                            if (kind === "sessions") return call("storage.sessions", scope ?? {});
                            if (kind !== "state" || !scope) throw new TypeError("Expected a scoped state Library.");
                            return call("storage.state", {scope});
                        },
                    }),
                    workspace: freeze({
                        async shell(...args) {
                            if (args.length !== 1 || !args[0] || typeof args[0] !== "object" || Array.isArray(args[0]))
                                throw new TypeError("Workspace.shell expects one command object.");
                            return call("workspace.shell", args[0]);
                        },
                        startShell: input => call("workspace.startShell", input),
                    }),
                    containerFS: storage.containerFS,
                    Library: freeze({
                        embed: storage.library.embed,
                        read: storage.library.read,
                        transform: storage.library.transform,
                    }),
                    environment: freeze(info.environment),
                    assetView: freeze({
                        present({ url, resource }) {
                            const handle = resource === undefined ? undefined : storage.assetHandle(resource);
                            if (resource !== undefined && !handle) throw new TypeError("Expected an open codec output.");
                            return call("assetView.present", { url, resource: handle });
                        },
                    }),
                    attachments: freeze({
                        open: ({ id }) => openContent("attachments.open", { id }),
                    }),
                    hooks: freeze({
                        source(url) {
                            if (url?.type !== "action" || Object.keys(url).length !== 2)
                                throw new TypeError("Expected an Action URL object.");
                            const service = info.services[url.href];
                            if (!service?.emit) throw new Error("Only the owner may emit to this service.");
                            const fields = Object.create(null);
                            for (const [name, source] of Object.entries(service.hooks))
                                fields[name] = freeze({ async emit(data) {
                                    await call("hooks.source", { url: {type: "hook", href: source}, data: await wire.encode(data) });
                                }});
                            return freeze(fields);
                        },
                        stateFlow: flows.stateFlow,
                        sharedFlow: flows.sharedFlow
                    }),
                    actions: freeze({
                        ...bind("actions", ["publishOutput"]),
                        stub(url) {
                            if (url?.type !== "action" || Object.keys(url).length !== 2)
                                throw new TypeError("Expected an Action URL object.");
                            if (hostServices.has(url.href)) return hostServices.get(url.href);
                            if (!info.services[url.href]?.read) throw new Error("Action unavailable.");
                            if (serviceClients.has(url.href)) return serviceClients.get(url.href);
                            const service = info.services[url.href];
                            const client = createSkillStub(service.methods, method => {
                                if (service.streams?.includes(method))
                                    return {enumerable: true, value: input => streams.open({url, method}, input)};
                                const action = wire.wrap(input => call("actions.call", {url, method, input}));
                                const schema = service.taskResults?.[method];
                                return {enumerable: true, value: schema
                                    ? async input => tasks.hydrate(await action(input), schema) : action};
                            }, service.hooks, flows.field);
                            serviceClients.set(url.href, client);
                            return client;
                        },
                    }),
                    assets: freeze({
                        ...storage.assets,
                        url(id) {
                            if (typeof id !== "string" || !/^[a-z][a-z0-9_-]{0,47}$/.test(id)) throw new TypeError("Invalid asset ID.");
                            return freeze({type:"asset", href:"minirp://assets/" + info.packageName + "/" + id});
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
                });
                const surface = Object.create(null);
                const native = Object.create(null);
                native.Ripgrep = createRipgrep(async (method, args) => wire.decode(await call("Ripgrep." + method, await wire.encode(args))));
                surface.environment = groups.environment;
                const self = freeze(info.executionInfo);
                const upstream = freeze(info.callerInfo);
                native.Harness = freeze({
                    selfUUID: self.uuid, callerUUID: upstream.uuid,
                    execution: self.execution, callerExecution: upstream.execution,
                    signal,
                    async getCaller() { return upstream; },
                    async getExecution(id = self.execution) {
                        if (id === self.execution) return self;
                        if (id === upstream.execution) return upstream;
                        throw new Error("Execution unavailable.");
                    }
                });
                for (const [name, {name: symbol, methods, service, hooks = {}, registered = [],
                    resultFlows = {}, taskResults = {}}] of Object.entries(info.hostSkills)) {
                    // Object-argument RPC methods bind directly from the authorized catalog.
                    // Only streams, codecs and local helpers need a custom implementation.
                    const implementation = native[name] ?? groups[name] ?? bind(name, methods);
                    const exported = createSkillStub(methods, method => {
                        if (registered.includes(method)) return {value: flows.registeredAction(service, method), enumerable: true};
                        if (!Object.hasOwn(implementation, method) || (typeof implementation[method] !== "function" && name !== "Harness"))
                            throw new Error("Missing host Skill method: " + name + "." + method);
                        const descriptor = Object.getOwnPropertyDescriptor(implementation, method);
                        if (resultFlows[method] && descriptor && typeof descriptor.value === "function") {
                            const action = descriptor.value;
                            return { value: async (...args) => flows.result(await action(...args), resultFlows[method]),
                                enumerable: descriptor.enumerable ?? true };
                        }
                        if (taskResults[method] && typeof descriptor?.value === "function") {
                            const action = descriptor.value;
                            const schema = taskResults[method];
                            return {value: async (...args) => tasks.hydrate(wire.decode(await action(...args)), schema),
                                enumerable: descriptor.enumerable ?? true};
                        }
                        return descriptor;
                    }, hooks, flows.field);
                    surface[symbol] = exported;
                    if (service) hostServices.set(service, surface[symbol]);
                }
                const names = new Set(Object.keys(surface));
                const ambiguous = new Set();
                for (const [href, service] of Object.entries(info.services)) {
                    if (!service.read || !service.name) continue;
                    if (names.has(service.name) || ambiguous.has(service.name)) {
                        // Keep the management entry points available for qualified lookup.
                        if (service.name !== "Skills" && service.name !== "Actions") delete surface[service.name];
                        ambiguous.add(service.name);
                        continue;
                    }
                    surface[service.name] = groups.actions.stub(freeze({type:"action", href}));
                    names.add(service.name);
                }
                const api = freeze(surface);
                Promise.resolve().then(() => {
                    if (info.service) {
                        const service = globalThis.services?.[info.service];
                        const method = service && (Object.getOwnPropertyDescriptor(service, info.handler) ??
                            Object.getOwnPropertyDescriptor(Object.getPrototypeOf(service) ?? {}, info.handler))?.value;
                        if (typeof method !== "function")
                            throw new Error("Missing service method: " + info.handler);
                        if (info.stream) {
                            if (Object.getPrototypeOf(method) !== asyncGeneratorMethod)
                                throw new TypeError("A streaming Action must be an async generator method.");
                            actionOutput = method.call(service, wire.decode(info.event.arguments), api);
                            return;
                        }
                        if (Object.getPrototypeOf(method) !== asyncMethod)
                            throw new TypeError("An Action must be an async method.");
                        return Promise.resolve(method.call(service, wire.decode(info.event.arguments), api))
                            .then(result => wire.encode(locateTaskResults(result ?? null, info.taskReturn)));
                    }
                    const handler = globalThis.handlers?.[info.handler];
                    if (typeof handler !== "function") throw new Error("Missing plugin handler: " + info.handler);
                     const result = handler(freeze(info.event), api);
                     return info.taskReturn ? Promise.resolve(result).then(value =>
                         wire.encode(locateTaskResults(value ?? null, info.taskReturn))) : result;
                }).then(result => {
                    if (actionOutput) { state = {ready: true}; return; }
                    storage.assertIdle();
                    streams.assertIdle();
                    if (!info.binary) {
                        state = { done: true, result: result ?? null };
                        return;
                    }
                    if (result instanceof Bytes) remainder = result;
                    else if (result instanceof Stream) output = reader(result);
                    else throw new TypeError("An asset handler must return Uint8Array or ReadableStream.");
                    state = { ready: true };
                }).catch(fail);
        }
        function reply(payload, chunk) {
            if (pendingInput !== null) throw new Error("Plugin input is incomplete.");
            const message = parse(payload);
            const { id = message.flow, result, error, diagnostic } = message;
            const responder = pending.get(id);
            if (!responder) throw new Error("Unknown plugin API request");
            pending.delete(id);
            if (error) {
                const failure = new Error(error);
                if (diagnostic) hostFailures.set(failure, diagnostic);
                responder.reject(failure);
            } else {
                if (message.taskTickets)
                    for (const [task, ticket] of entries(message.taskTickets)) tickets[task] = ticket;
                responder.resolve(message.flow ? message : chunk ?? result);
            }
        }
        function pull() {
            state = {};
            Promise.resolve().then(async () => {
                if (actionOutput) {
                    const item = await actionOutput.next();
                    if (item.done) {
                        actionOutput = undefined;
                        storage.assertIdle();
                        streams.assertIdle();
                        if (item.value !== undefined)
                            throw new TypeError("Yield a terminal item instead of returning a streaming Action result.");
                        state = {done: true};
                    } else state = {item: true, result: await wire.encode(item.value)};
                    return;
                }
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
        }
        function finish(abort) {
            closed = true;
            try {
                if (abort) {
                    cancellation.abort(abortReason);
                    if (output) void output.cancel(abortReason).catch(() => {});
                    if (actionOutput) void actionOutput.return().catch(() => {});
                }
            } finally {
                for (const responder of pending.values())
                    responder.reject(abort ? abortReason : new Error("Plugin call is closed."));
                pending.clear();
                requests.length = 0;
                flowRequests.length = 0;
                pendingInput = null;
                inputKind = undefined;
                pendingOutput = undefined;
                outputOffset = 0;
                output = remainder = bytes = actionOutput = undefined;
            }
        }
        function takeBytes() {
            const chunk = bytes;
            bytes = undefined;
            return chunk;
        }
        function poll() {
            if (pendingOutput !== undefined) throw new Error("Previous plugin output has not been read.");
            const text = stringify({ ...state, requests: requests.splice(0), flows: flowRequests.splice(0) });
            if (text.length <= outputInlineChars) return text;
            pendingOutput = text;
            outputOffset = 0;
            return stringify({ __minirpStream: true });
        }
        function beginInput(kind) {
            if (kind !== "start" && kind !== "reply") throw new TypeError("Invalid plugin input kind.");
            if (pendingInput !== null) throw new Error("Plugin input is already in progress.");
            inputKind = kind;
            pendingInput = [];
        }
        function chunkInput(chunk) {
            if (pendingInput === null || typeof chunk !== "string" || chunk.length > 65536)
                throw new TypeError("Invalid plugin input chunk.");
            pendingInput.push(chunk);
        }
        function endInput(kind, bytes) {
            if (pendingInput === null || inputKind !== kind) throw new Error("Plugin input is not active.");
            const payload = pendingInput.join("");
            pendingInput = null;
            inputKind = undefined;
            if (kind === "start") start(payload);
            else if (kind === "reply") reply(payload, bytes);
            else throw new TypeError("Invalid plugin input kind.");
        }
        function takeOutputChunk(maxChars) {
            if (pendingOutput === undefined) throw new Error("No plugin output is pending.");
            if (!Number.isSafeInteger(maxChars) || maxChars < 1 || maxChars > maxChunkChars)
                throw new TypeError("Invalid plugin output chunk size.");
            let end = Math.min(outputOffset + maxChars, pendingOutput.length);
            if (end < pendingOutput.length) {
                const unit = pendingOutput.charCodeAt(end - 1);
                if (unit >= 0xD800 && unit <= 0xDBFF) end--;
            }
            if (end <= outputOffset) throw new Error("Invalid plugin output boundary.");
            const chunk = pendingOutput.slice(outputOffset, end);
            outputOffset = end;
            if (outputOffset >= pendingOutput.length) { pendingOutput = undefined; outputOffset = 0; }
            return (pendingOutput === undefined ? "1" : "0") + chunk;
        }
        return freeze({ start, reply, pull, finish, takeBytes, poll, beginInput, chunkInput, endInput, takeOutputChunk });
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
        beginInput(id, kind) {
            if (kind === "start") {
                if (runs.has(id) || runs.size >= 32) throw new Error("Too many active calls for this plugin.");
                const current = invocation();
                runs.set(id, current);
                current.beginInput(kind);
                return;
            }
            run(id).beginInput(kind);
        },
        chunkInput(id, text) { run(id).chunkInput(text); },
        endInput(id, kind, bytes) { run(id).endInput(kind, bytes); },
        takeOutputChunk(id, maxChars) { return run(id).takeOutputChunk(maxChars); },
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
