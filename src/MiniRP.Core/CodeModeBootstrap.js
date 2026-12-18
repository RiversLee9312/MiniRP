(() => {
    "use strict";
    const parse = JSON.parse;
    const stringify = JSON.stringify;
    const freeze = Object.freeze;
    const makeObject = () => Object.create(null);
    const requests = [];
    const pending = new Map();
    const lifecycle = new AbortController();
    const diagnostics = new Map();
    const flowRequests = [];
    const reads = new Map();
    const read = __minirpAsync(([source, mode, reader]) => new Promise((resolve, reject) => {
        const serial = ++id;
        reads.set(serial, {resolve, reject});
        flowRequests.push({id: serial, source, mode, reader});
    }));
    let key;
    let id = 0;
    let done = false;
    let result;
    let snapshot;
    let error;
    let failure;

    async function call(skill, name, args) {
        if (done) throw new Error("This program has already finished.");
        const request = parse(stringify({ id: ++id, skill, name, args }));
        return await new Promise((resolve, reject) => {
            pending.set(request.id, { resolve, reject });
            requests.push(request);
        });
    }

    async function main(encoded) {
        try {
            const { skills: docs, liveSkills, code, persist, previous, executionInfo, callerInfo, flowProof } = parse(encoded);
            const skills = makeObject();
            const services = new Map();
            const publicIds = new Map();
            const skillStreams = new Map();
            const serviceStreams = new Map();
            for (const [id, skill] of Object.entries(docs)) {
                if (id === "CodeMode" || id === "Skills") continue;
                const functions = makeObject();
                const streams = [];
                for (const { name, kind } of skill.methods ?? skill.tools) {
                    functions[name] = id === "Communications" && name === "subscribeFlow"
                        ? __minirpAsync(() => { throw new TypeError("Use a Flow from the current execution."); })
                        : __minirpAsync(([args = {}]) => call(id, name, args));
                    if (kind === "stream") streams.push(name);
                }
                const binding = skill.binding ?? id;
                publicIds.set(binding, id);
                skills[binding] = freeze(functions);
                skillStreams.set(id, streams);
                if (skill.service) {
                    services.set(skill.service.href, skills[binding]);
                    serviceStreams.set(skill.service.href, {skill:id, methods:streams});
                }
            }
            const actions = freeze({ stub: __minirpSync(([url]) => {
                if (url?.type !== "action" || Object.keys(url).length !== 2)
                    throw new TypeError("Expected an Action URL object.");
                if (!services.has(url.href)) throw new Error("Activate an authorized Skill for this service.");
                return services.get(url.href);
            }) });
            const describe = id => {
                if (id?.type === "skill") id = Object.keys(docs).find(key => docs[key].url?.href === id.href);
                if (typeof id !== "string" || !id) throw new TypeError("Choose a Skill from list() or listActive().");
                if (!Object.hasOwn(docs, id)) throw new Error("Activate the skill before inspecting it: " + id);
                const info = parse(stringify(docs[id]));
                info.name ??= id;
                info.callable = !!info.service || !!info.methods?.length;
                delete info.binding;
                delete info.methods;
                delete info.hooks;
                return info;
            };
            const inspect = __minirpAsync(([url]) => liveSkills ? call("Skills", "inspect", {url}) : describe(url));
            const list = __minirpAsync(async ([onlyActive]) => {
                if (liveSkills) return call("Skills", "list", {active: onlyActive});
                return Object.keys(docs).map(id => ({...describe(id), active: true}));
            });
            // A closure can retain a host function from an earlier capability set.
            // Rebind absent functions to a denial stub. Never use saved permissions.
            const bindings = makeObject();
            if (previous) for (const [id, methods] of Object.entries(previous.bindings)) {
                const functions = Object.assign(makeObject(), skills[id]);
                for (const name of methods)
                    if (!Object.hasOwn(functions, name))
                        functions[name] = __minirpAsync(() => { throw new Error("Skill access is no longer available."); });
                skills[id] = freeze(functions);
            }
            for (const [id, methods] of Object.entries(skills)) bindings[id] = Object.keys(methods);
            const fields = new Map(Object.values(docs).filter(s => s.service).map(s => [s.service.href, s.hooks ?? {}]));
            const surface = { __skills: freeze(skills), __inspect: inspect, require: undefined,
                __parseURL: __minirpSync(([text, type]) => __minirpParseURL(text, type)),
                __listSkills: list,
                __publicId: __minirpSync(([binding]) => publicIds.get(binding) ?? null),
                __skillStreams: __minirpSync(([id]) => skillStreams.get(id) ?? []),
                __serviceStreams: __minirpSync(([url]) => serviceStreams.get(url?.href) ?? {methods:[]}),
                __actionStreamNext: __minirpAsync(([args]) => call("ActionStreams", "next", args)),
                __actionStreamClose: __minirpAsync(([args]) => call("ActionStreams", "close", args)),
                __identity: __minirpSync(([caller]) => caller ? callerInfo : executionInfo),
                __signalState: __minirpSync(([execution]) => execution !== executionInfo?.execution
                    ? "Execution ended." : lifecycle.signal.aborted ? "Execution cancelled." : null),
                __ripgrepSearch: __minirpAsync(([args]) => call("Ripgrep", "search", args)),
                __ripgrepReplace: __minirpAsync(([args]) => call("Ripgrep", "replace", args)),
                __filesCall: __minirpAsync(([args]) => call("ContainerFS", args.method, args.args ?? {})),
                __libraryCall: __minirpAsync(([args]) => call("Library", args.method, args.args ?? {})),
                __storageCall: __minirpAsync(([args]) => call("Storage", args.method, args.args ?? {})),
                __subscribeFlow: __minirpAsync(([proof, source, mode]) => {
                    if (!flowProof || proof !== flowProof || !skills.Communications?.subscribeFlow)
                        throw new Error("Flow subscriptions are unavailable for this execution.");
                    return call("Communications", "subscribeFlow", {proof, source, mode});
                }),
                  __stub: actions.stub, __fields: __minirpSync(([url]) => fields.get(url?.href) ?? {}),
                __read: read };
            const runtime = __minirpRuntime(surface);
            const prelude = __minirpPatchSource + `
                const parseURL = (text, expectedType) => Object.freeze(__parseURL(text, expectedType));
                const Blob = createBinaryBlob();
                const __wire = createBinaryCodec();
                const __actionStreams = createActionStreams(() => __identity(false)?.execution,
                    __actionStreamNext, __actionStreamClose, __wire.encode, __wire.decode);
                ${__minirpLibrarySource}
                const __storageApi = createStorageApi((method, args) => method.startsWith("library.")
                    ? __libraryCall({method:method.slice("library.".length), args}) : __filesCall({method,args}));
                const __library = __storageApi.library;
                let __executionSignal;
                function __makeExecutionSignal(id) {
                    const listeners = new Map();
                    let handler = null;
                    let reason;
                    const signal = Object.freeze({
                        $minirpExecutionResource: "AbortSignal",
                        get aborted() { return __signalState(id) !== null; },
                        get reason() {
                            const message = __signalState(id);
                            if (message === null) return undefined;
                            return reason ??= Object.assign(new Error(message), {name:"AbortError"});
                        },
                        get onabort() { return handler; },
                        set onabort(value) { handler = typeof value === "function" ? value : null; },
                        throwIfAborted() { if (signal.aborted) throw signal.reason; },
                        addEventListener(type, listener, options) {
                            if (type !== "abort" || !listener || options?.signal?.aborted || listeners.has(listener)) return;
                            listeners.set(listener, options);
                        },
                        removeEventListener(type, listener) { if (type === "abort") listeners.delete(listener); },
                        dispatchEvent(event) {
                            if (event?.type !== "abort") return true;
                            for (const [listener, options] of [...listeners]) {
                                if (!listeners.has(listener) || options?.signal?.aborted) continue;
                                if (options?.once) listeners.delete(listener);
                                try {
                                    if (typeof listener === "function") listener.call(signal, event);
                                    else listener.handleEvent?.(event);
                                } catch {}
                            }
                            try { handler?.call(signal, event); } catch {}
                            return !event.defaultPrevented;
                        }
                    });
                    return {id, signal, release(notify) {
                        if (notify && signal.aborted)
                            signal.dispatchEvent(Object.freeze({type:"abort", target:signal, currentTarget:signal}));
                        listeners.clear();
                        handler = null;
                    }};
                }
                function __releaseExecutionSignal(notify) {
                    __executionSignal?.release(notify);
                    __executionSignal = undefined;
                }
                const __assets = Object.freeze({
                    write: __storageApi.assets.write,
                    watch: __flows.watchAsset,
                    async open(url) {
                        const {handle, ...info} = await __filesCall({method:"assets.open",args:{url}});
                        const close = () => __filesCall({method:"assets.close",args:{handle}});
                        async function* chunks() {
                            try {
                                for (;;) {
                                    const data = await __filesCall({method:"assets.pull",args:{handle}});
                                    if (data == null) return;
                                    yield Uint8Array.fromBase64(data);
                                }
                            } finally { await close(); }
                        }
                        const iterator = chunks();
                        const stream = typeof ReadableStream === "function" ? new ReadableStream({
                            type:"bytes",
                            async pull(controller) {
                                const next = await iterator.next();
                                if (next.done) controller.close(); else controller.enqueue(next.value);
                            },
                            cancel: close
                        }) : iterator;
                        return Object.freeze({...info,body:stream,close});
                    }
                });
                function __bindSkills() {
                    const result = Object.create(null);
                    for (const [binding, methods] of Object.entries(__skills)) {
                        const id = __publicId(binding);
                        if (id === null) continue;
                        const client = Object.create(null);
                        const streams = __skillStreams(id);
                        for (const [name, call] of Object.entries(methods)) client[name] = streams.includes(name)
                            ? input => __actionStreams.open({skill:id, method:name}, input) : __wire.wrap(call);
                        if (id === "Communications" && client.subscribeFlow) client.subscribeFlow = __flows.subscribe;
                        if (id === "Workspace" && client.watchShell) client.watchShell = __flows.watchShell;
                        result[id] = Object.freeze(client);
                    }
                    return Object.freeze(result);
                }
                let __clients = __bindSkills();
                const api = Object.freeze({
                    Actions: Object.freeze(__flows.actions),
                    /* native skill bindings */
                    Hooks: Object.freeze(__flows.hooks),
                    Skills: createSkillClient(() => __listSkills(false), __inspect, info => {
                        if (info.name === "Skills") return api.Skills;
                        if (info.name === "Library") {
                            const client = {};
                            for (const name of Object.keys(info.actions)) client[name] = api.Library[name];
                            return Object.freeze(client);
                        }
                        if (info.service) {
                            const client = __flows.actions.stub(info.service);
                            if (info.name === "Assets" && info.actions.watch) return Object.freeze({...client, watch: __assets.watch});
                            return client;
                        }
                        if (!Object.hasOwn(__clients, info.name)) throw new Error("No callable methods.");
                        return __clients[info.name];
                    }, () => __listSkills(true)),
                    Harness: Object.freeze({
                    get selfUUID() { return __identity(false).uuid; },
                    get execution() { return __identity(false).execution; },
                    get callerUUID() { return __identity(true).uuid; },
                    get callerExecution() { return __identity(true).execution; },
                    get signal() {
                        const id = __identity(false).execution;
                        if (!__executionSignal || __executionSignal.id !== id) __executionSignal = __makeExecutionSignal(id);
                        return __executionSignal.signal;
                    },
                    async getCaller() { return __identity(true); },
                    async getExecution(id = __identity(false).execution) {
                        const self = __identity(false), caller = __identity(true);
                        if (id === self.execution) return self;
                        if (id === caller.execution) return caller;
                        throw new Error("Execution unavailable.");
                    }
                }), Storage: Object.freeze({
                    listLibraries: () => __storageCall({method:"listLibraries"}),
                    getContainer: (kind, scope) => __storageCall({method:"getContainer", args:{kind, scope}}),
                    getLibrary: (kind, scope) => __storageCall({method:"getLibrary", args:{kind, scope}})
                }), ContainerFS: __storageApi.containerFS, Assets: __assets, Library: Object.freeze({
                    read: __library.read,
                    transform: __library.transform,
                    watch: __flows.watchLibrary,
                    embed: __library.embed
                }),
                    Text: Object.freeze({
                        async encode(text, { encoding } = {}) {
                            if (typeof text !== "string") throw new TypeError("Expected text.");
                            return Uint8Array.fromBase64(await __filesCall({method:"text.encode",args:{text,encoding}}));
                        },
                        decode(bytes, { encoding } = {}) {
                            if (!(bytes instanceof Uint8Array) || bytes.byteLength > 65536) throw new TypeError("Expected up to 64 KiB.");
                            return __filesCall({method:"text.decode",args:{base64:bytes.toBase64(),encoding}});
                        }
                    }),
                    Ripgrep: createRipgrep((method, args) =>
                    __wire.wrap(method === "search" ? __ripgrepSearch : __ripgrepReplace)(args))});
            `;
            const vm = previous ? runtime.experimental.restore(__minirpDecodeSession(previous.data))
                : runtime.experimental.session({ runId: key });
            const setupCode = previous ? `__clients = __bindSkills();` : __minirpProgram(prelude);
            const setup = await vm.eval(setupCode + '\n__flows.bindSubscriptionProof(' + stringify(flowProof ?? null) + ');',
                { runId: key + "-setup", signal: lifecycle.signal });
            if (!setup.ok) throw new Error(setup.error.message);
            const outcome = await vm.eval(code, { runId: key, signal: lifecycle.signal });
            if (lifecycle.signal.aborted)
                await vm.eval("__releaseExecutionSignal(true)", { runId: key + "-cancel-handlers" });
            if (!outcome.ok) {
                // PsychoScript flattens unhandled exceptions to text. Only forward diagnostics
                // previously returned by this run's host, never a script-supplied object.
                error = outcome.error.message;
                const name = error.split(":", 1)[0];
                const diagnostic = diagnostics.get(name);
                if (diagnostic && error.startsWith(name + ": " + diagnostic.message)) failure = diagnostic.result;
                return;
            }
            result = outcome.value;
            if (pending.size || reads.size)
                throw new Error("Await all tool calls before returning from the script.");
            const idle = await vm.eval("__releaseExecutionSignal(false); __actionStreams.assertIdle(); __storageApi.assertIdle()",
                { runId: key + "-idle", signal: lifecycle.signal });
            if (!idle.ok) throw new Error(idle.error.message);
            if (persist) snapshot = { bindings, data: __minirpEncodeSession(vm.save({maxBytes: 4 * 1024 * 1024})) };
        } catch (problem) {
            error = String(problem?.message ?? problem);
        } finally { done = true; }
    }

    function requireRun(run) {
        if (run !== key) throw new Error("The program is unavailable.");
    }

    Object.defineProperty(globalThis, "__minirp", { value: freeze({
        start(run, payload) {
            if (key !== undefined) throw new Error("The program was already started.");
            key = run;
            void main(payload);
        },
        finish(run, abort) {
            requireRun(run);
            if (!abort || done) return;
            lifecycle.abort();
            const reason = new Error("Execution cancelled.");
            reason.name = "AbortError";
            for (const item of pending.values()) item.reject(reason);
            for (const item of reads.values()) item.reject(reason);
            pending.clear();
            reads.clear();
            requests.length = flowRequests.length = 0;
        },
        reply(run, payload) {
            requireRun(run);
            const reply = parse(payload);
            if (reply.flow) {
                const reader = reads.get(reply.flow);
                if (!reader) throw new Error("Unknown flow read.");
                reads.delete(reply.flow);
                if (reply.error) reader.reject(new Error(reply.error));
                else reader.resolve(reply);
                return;
            }
            const resume = pending.get(reply.id);
            if (!resume) throw new Error("Unknown tool call result.");
            pending.delete(reply.id);
            if (reply.failed) {
                const issue = new Error(reply.result.error || reply.result.diagnostic?.code || "Skill failed");
                issue.name = "SkillError" + reply.id;
                diagnostics.set(issue.name, { message: issue.message, result: reply.result });
                issue.toolResult = reply.result;
                resume.reject(issue);
            } else resume.resolve(reply.result);
        },
        poll(run) {
            requireRun(run);
            if (requests.length || flowRequests.length) return stringify({ requests: requests.splice(0), flows: flowRequests.splice(0) });
            return stringify(done ? { done, result, error, failure, snapshot } : { requests: requests.splice(0), flows: flowRequests.splice(0) });
        }
    }) });
})();
