(() => {
    "use strict";
    const parse = JSON.parse;
    const stringify = JSON.stringify;
    const freeze = Object.freeze;
    const makeObject = () => Object.create(null);
    const requests = [];
    const pending = new Map();
    const diagnostics = new Map();
    const flowRequests = [];
    const reads = new Map();
    const read = __minirpAsync(([url, mode, reader]) => new Promise((resolve, reject) => {
        const serial = ++id;
        reads.set(serial, {resolve, reject});
        flowRequests.push({id: serial, url, mode, reader});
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
            pending.set(request.id, { resolve, reject, skill });
            requests.push(request);
        });
    }

    async function main(encoded) {
        try {
            const { skills: docs, inactive, code, persist, previous, executionInfo, callerInfo } = parse(encoded);
            const skills = makeObject();
            const services = new Map();
            const publicIds = new Map();
            for (const [id, skill] of Object.entries(docs)) {
                if (id === "codemode" || id === "skill-management") continue;
                const functions = makeObject();
                for (const { name } of skill.methods ?? skill.tools)
                    functions[name] = __minirpAsync(([args = {}]) => call(id, name, args));
                const binding = skill.binding ?? id;
                publicIds.set(binding, id);
                skills[binding] = freeze(functions);
                if (skill.service) services.set(skill.service, skills[binding]);
            }
            const actions = freeze({ stub: __minirpSync(([url]) => {
                if (!services.has(url)) throw new Error("Activate an authorized Skill for this service.");
                return services.get(url);
            }) });
            const subscription = method => __minirpAsync(([source]) =>
                typeof source?.key === "string" ? call("Hooks", method, {key:source.key}) :
                typeof source === "string" && source.startsWith("minirp://assets/") ? call("Hooks", method, {url:source}) :
                call("Communications", method, { hook: typeof source === "string" ? source : source.url }));
            const hooks = freeze({ watch: subscription("watch"), unwatch: subscription("unwatch") });
            const describe = id => {
                if (typeof id !== "string" || !id) throw new TypeError("Pass the exact Skill name to inspect(name). Use list() or listActive() for discovery.");
                if (!Object.hasOwn(docs, id)) throw new Error("Activate the skill before inspecting it: " + id);
                const info = parse(stringify(docs[id]));
                info.callable = !!info.service || !!info.methods?.length;
                delete info.binding;
                delete info.methods;
                delete info.hooks;
                return info;
            };
            const inspect = __minirpAsync(([id]) => describe(id));
            const list = __minirpAsync(async ([onlyActive]) => {
                const entries = Object.keys(docs).map(id => ({...describe(id), active: true}));
                if (!onlyActive) for (const summary of inactive ?? []) entries.push({...summary, active: false});
                return entries;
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
            const fields = new Map(Object.values(docs).filter(s => s.service).map(s => [s.service, s.hooks ?? {}]));
            const surface = { __skills: freeze(skills), __inspect: inspect, require: undefined,
                __listSkills: list,
                __publicId: __minirpSync(([binding]) => publicIds.get(binding) ?? null),
                __identity: __minirpSync(([caller]) => caller ? callerInfo : executionInfo),
                __ripgrepSearch: __minirpAsync(([args]) => call("Ripgrep", "search", args)),
                __ripgrepReplace: __minirpAsync(([args]) => call("Ripgrep", "replace", args)),
                __filesCall: __minirpAsync(([args]) => call("ContainerFS", args.method, args.args ?? {})),
                __libraryCall: __minirpAsync(([args]) => call("Library", args.method, args.args ?? {})),
                __storageCall: __minirpAsync(([args]) => call("Storage", args.method, args.args ?? {})),
                __stub: actions.stub, __fields: __minirpSync(([url]) => fields.get(url) ?? {}),
                __read: read, __watch: hooks.watch, __unwatch: hooks.unwatch };
            const runtime = __minirpRuntime(surface);
            const prelude = __minirpPatchSource + `
                const Blob = createBinaryBlob();
                const __wire = createBinaryCodec();
                ${__minirpLibrarySource}
                const __libraryTransactions = new Set();
                let __libraryPending = 0, __libraryTicking = false;
                function __scheduleLibraryIdle() {
                    if (__libraryTicking || __libraryPending || !__libraryTransactions.size) return;
                    __libraryTicking = true;
                    void __libraryCall({method:"tick", args:{}}).then(() => {
                        __libraryTicking = false;
                        for (const idle of __libraryTransactions) idle();
                        __scheduleLibraryIdle();
                    });
                }
                const __libraryScheduler = {
                    add(idle) { __libraryTransactions.add(idle); __scheduleLibraryIdle(); },
                    delete(idle) { __libraryTransactions.delete(idle); }
                };
                const __storageApi = createStorageApi((method, args) => {
                    if (!method.startsWith("library.")) return __filesCall({method,args});
                    __libraryPending++;
                    return __libraryCall({method:method.slice("library.".length), args}).finally(() => {
                        __libraryPending--; __scheduleLibraryIdle();
                    });
                }, __libraryScheduler);
                const __library = __storageApi.library;
                const __assets = Object.freeze({
                    write: __storageApi.assets.write,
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
                        for (const [name, call] of Object.entries(methods)) client[name] = __wire.wrap(call);
                        result[id] = Object.freeze(client);
                    }
                    return Object.freeze(result);
                }
                let __clients = __bindSkills();
                const api = Object.freeze({
                    Actions: Object.freeze(__flows.actions),
                    /* native skill bindings */
                    OpenUI: Object.freeze({
                        show(input) { return __clients.OpenUI.show(input); },
                        preview(input) { return __clients.OpenUI.preview(input); }
                    }),
                    Hooks: Object.freeze(__flows.hooks),
                    Skills: Object.freeze({
                        inspect: __inspect,
                        list: () => __listSkills(false),
                        listActive: () => __listSkills(true),
                        async open(id) {
                            const info = await __inspect(id);
                            if (info.service) return __flows.actions.stub(info.service);
                            if (!Object.hasOwn(__clients, id)) throw new Error("No callable methods.");
                            return __clients[id];
                        }
                    }),
                    Harness: Object.freeze({
                    get selfUUID() { return __identity(false).uuid; },
                    get execution() { return __identity(false).execution; },
                    get callerUUID() { return __identity(true).uuid; },
                    get callerExecution() { return __identity(true).execution; },
                    async getCaller() { return __identity(true); },
                    async getExecution(id = __identity(false).execution) {
                        const self = __identity(false), caller = __identity(true);
                        if (id === self.execution) return self;
                        if (id === caller.execution) return caller;
                        throw new Error("Execution unavailable.");
                    }
                }), Storage: Object.freeze({
                    getContainer: (kind, scope) => __storageCall({method:"getContainer", args:{kind, scope}}),
                    getLibrary: (kind, scope) => __storageCall({method:"getLibrary", args:{kind, scope}})
                }), ContainerFS: __storageApi.containerFS, Assets: __assets, Library: Object.freeze({
                    openDB: (url, version, options = {}) => __library.open(url, {...options, version}),
                    embed: text => __library.embed(text)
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
            const setup = await vm.eval(previous ? "__clients = __bindSkills();" : __minirpProgram(prelude), { runId: key + "-setup" });
            if (!setup.ok) throw new Error(setup.error.message);
            const outcome = await vm.eval(code, { runId: key });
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
            if ([...pending.values()].some(item => item.skill !== "Library") || reads.size)
                throw new Error("Await all tool calls before returning from the script.");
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
