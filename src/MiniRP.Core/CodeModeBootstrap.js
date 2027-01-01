(() => {
    "use strict";
    const parse = JSON.parse;
    const stringify = JSON.stringify;
    const freeze = Object.freeze;
    const makeObject = () => Object.create(null);
    const requests = [];
    const pending = new Map();
    let lifecycle;
    const diagnostics = new Map();
    const thrown = [];
    const flowRequests = [];
    const reads = new Map();
    const read = __minirpAsync(([source, mode, reader]) => new Promise((resolve, reject) => {
        if (key === undefined || done) throw new Error("This execution has ended.");
        const serial = ++id;
        reads.set(serial, {resolve, reject});
        flowRequests.push({id: serial, source, mode, reader});
    }));
    let key;
    let id = 0;
    let done = false;
    let result;
    let resultUndefined = false;
    let snapshot;
    let error;
    let errorCode;
    let failure;
    let runVm = false;
    let savedVm;
    let preparedVm;
    let reusable = false;
    let handlers;
    const outputInlineChars = 16 * 1024;
    const maxChunkChars = 16 * 1024;
    let pendingInput = null;
    let inputKind;
    let inputRun;
    let pendingOutput;
    let outputOffset = 0;

    // The host functions installed in a hot guest remain stable by name, but
    // their implementation always delegates to the current execution table.
    function hostForward(name) {
        return args => {
            if (!handlers || key === undefined || done) throw new Error("This execution has ended.");
            return handlers[name](args);
        };
    }

    function bindHost(name, handler, asynchronous = false) {
        handlers[name] = handler;
        return asynchronous ? __minirpAsync(hostForward(name)) : __minirpSync(hostForward(name));
    }

    function skillFunction(skill, name) {
        return __minirpAsync(([args = {}]) => call(skill, name, args));
    }

    function clearExecution() {
        requests.length = flowRequests.length = 0;
        thrown.length = 0;
        pending.clear();
        reads.clear();
        diagnostics.clear();
        handlers = undefined;
        lifecycle = undefined;
        pendingInput = null;
        inputKind = inputRun = undefined;
        pendingOutput = undefined;
        outputOffset = 0;
        key = result = snapshot = error = errorCode = failure = undefined;
        resultUndefined = false;
        done = reusable = false;
        id = 0;
    }

    function errorHeader(message) {
        const text = message.split(/[\r\n\u2028\u2029]/, 1)[0];
        const sensitive = /\b(?:authorization|bearer|password|secret|token|api[_-]?key|access[_-]?token|refresh[_-]?token|cookie|private key)\b|\bsk-[A-Za-z0-9_-]{12,}|:\/\/[^/\s]*@/i;
        return sensitive.test(text) ? "[redacted]" : text;
    }

    function recordThrow(name, message) {
        // Host diagnostics can carry private details. Only the public error
        // code belongs in a caught failure, never the tool result or stack.
        const host = diagnostics.get(name);
        if (host) {
            const code = host.result.diagnostic?.code ?? host.result.code;
            thrown.push({ name: "SkillError", message: typeof code === "string" && /^[a-z][a-z0-9_]{0,63}$/.test(code)
                ? code : "Skill invocation failed." });
            return;
        }
        if (!/^(?:[A-Za-z]{0,32}Error|ThrownValue)$/.test(name)) name = "Error";
        thrown.push({ name, message: errorHeader(message) });
    }

    async function call(skill, name, args) {
        if (key === undefined || done) throw new Error("This program has already finished.");
        const request = parse(stringify({ id: ++id, skill, name, args }));
        return await new Promise((resolve, reject) => {
            pending.set(request.id, { resolve, reject });
            requests.push(request);
        });
    }

    function createEnvironment({skills: docs, liveSkills, previous, executionInfo, callerInfo, flowProof}) {
        handlers = makeObject();
        const skills = makeObject();
        const clientInfo = [];
        const skillStreams = new Map();
        for (const [id, skill] of Object.entries(docs)) {
            clientInfo.push({id, name:skill.name ?? id, url:skill.url?.href ?? id,
                binding:skill.binding ?? id, local:skill.clientMethods ?? [],
                contracts:skill.methods ?? skill.tools ?? [], hooks:skill.hooks ?? {},
                hasHooks:Object.keys(skill.hooks ?? {}).length !== 0,
                shape:stringify([skill.binding ?? id, skill.methods ?? skill.tools, skill.hooks ?? {}, skill.clientMethods ?? []])});
            if (id === "CodeMode") continue;
            const functions = makeObject();
            const streams = [];
            for (const { name, kind } of id === "Skills" ? [] : skill.methods ?? skill.tools ?? []) {
                functions[name] = id === "Communications" && name === "subscribeFlow"
                    ? __minirpAsync(() => { throw new TypeError("Use a Flow from the current execution."); })
                    : skillFunction(id, name);
                if (kind === "stream") streams.push(name);
            }
            const binding = skill.binding ?? id;
            skills[binding] = freeze(functions);
            skillStreams.set(id, streams);
        }
        const describe = id => {
            const info = parse(stringify(docs[id]));
            info.name ??= id;
            info.callable = !!info.methods?.length || !!Object.keys(info.hooks ?? {}).length;
            delete info.binding;
            delete info.methods;
            delete info.hooks;
            return info;
        };
        const inspect = bindHost("__inspect", ([url]) => {
            if (liveSkills) return call("Skills", "inspect", {url});
            const byName = typeof url === "string";
            if (!byName && (url?.type !== "skill" || typeof url.href !== "string" || Object.keys(url).length !== 2))
                throw new TypeError("Choose a Skill name or URL from list().");
            const matches = clientInfo.filter(item => byName ? item.name === url : item.url === url.href);
            if (matches.length > 1) throw new Error("Several Skills have this name. Use a Skill URL from api.Skills.list().");
            if (!matches.length) throw new Error("Activate the skill before inspecting it.");
            return describe(matches[0].id);
        }, true);
        const list = bindHost("__listSkills", async ([onlyActive]) => {
            if (liveSkills) return call("Skills", "list", {active: onlyActive});
            return Object.keys(docs).map(id => ({...describe(id), active: true}));
        }, true);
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
        const surface = { __skills: freeze(skills), __inspect: inspect, require: undefined,
            __parseURL: bindHost("__parseURL", ([text, type]) => __minirpParseURL(text, type)),
            __listSkills: list,
            __clientInfo: bindHost("__clientInfo", () => ({clients:clientInfo, live:!!liveSkills})),
            __skillStreams: bindHost("__skillStreams", ([id]) => skillStreams.get(id) ?? []),
            __actionStreamNext: bindHost("__actionStreamNext", ([args]) => call("ActionStreams", "next", args), true),
            __actionStreamClose: bindHost("__actionStreamClose", ([args]) => call("ActionStreams", "close", args), true),
            __taskRequest: bindHost("__taskRequest", ([op, args]) => {
                if (!["taskCancel", "taskCall", "taskWatch", "taskHistory"].includes(op))
                    throw new Error("Unknown task operation.");
                return call("Outbox", op, args);
            }, true),
            __identity: bindHost("__identity", ([caller]) => caller ? callerInfo : executionInfo),
            __signalState: bindHost("__signalState", ([execution]) => execution !== executionInfo?.execution
                ? "Execution ended." : lifecycle.signal.aborted ? "Execution cancelled." : null),
            __ripgrepSearch: bindHost("__ripgrepSearch", ([args]) => call("Ripgrep", "search", args), true),
            __ripgrepReplace: bindHost("__ripgrepReplace", ([args]) => call("Ripgrep", "replace", args), true),
            __filesCall: bindHost("__filesCall", ([args]) => call("HostClient", args.method, args.args ?? {}), true),
            __libraryCall: bindHost("__libraryCall", ([args]) => call("Library", args.method, args.args ?? {}), true),
            __storageCall: bindHost("__storageCall", ([args]) => call("Storage", args.method, args.args ?? {}), true),
            __subscribeFlow: bindHost("__subscribeFlow", ([proof, source, mode]) => {
                if (!flowProof || proof !== flowProof || !skills.Communications?.subscribeFlow)
                    throw new Error("Flow subscriptions are unavailable for this execution.");
                return call("Communications", "subscribeFlow", {proof, source, mode});
            }, true),
            __read: read };
        return {surface, bindings};
    }

    // Construct or restore the interpreter without running any cell, binding
    // an execution identity, or allowing a host call. The actual start rebuilds
    // the forwarding handlers after the core verifies the saved state and catalog.
    function prepare(run, payload) {
        if (key !== undefined || savedVm || preparedVm) throw new Error("The Run context is unavailable.");
        const input = parse(payload);
        if (["code", "executionInfo", "callerInfo", "flowProof", "reuse", "prepared"].some(name => Object.hasOwn(input, name)))
            throw new Error("Preparation cannot start an execution.");
        globalThis.__minirpRunVmGuard = true;
        try {
            const {surface} = createEnvironment(input);
            const runtime = __minirpRuntime(surface);
            const vm = input.previous ? runtime.experimental.restore(__minirpDecodeSession(input.previous.data))
                : runtime.experimental.session({runId: run});
            preparedVm = {run, vm, hadPrevious: !!input.previous};
            return true;
        } finally {
            handlers = undefined;
        }
    }

    async function main(encoded) {
        try {
            const input = parse(encoded);
            const { code, persist, previous, flowProof, runVm: hotMode, reuse, prepared } = input;
            runVm = hotMode === true;
            if (reuse && (!runVm || !savedVm || !previous)) throw new Error("The Run context is unavailable.");
            if (prepared === true) {
                if (!runVm || reuse || preparedVm?.run !== key || preparedVm.hadPrevious !== !!previous)
                    throw new Error("The prepared Run context is unavailable.");
            } else if (preparedVm) throw new Error("The prepared Run context must be consumed explicitly.");
            const {surface, bindings} = createEnvironment(input);
            globalThis.__minirpRunVmGuard = runVm;
            const runtime = reuse || prepared ? null : __minirpRuntime(surface);
            const prelude = previous ? null : __minirpPatchSource + `
                const parseURL = (text, expectedType) => Object.freeze(__parseURL(text, expectedType));
                const Blob = createBinaryBlob();
                const __wire = createBinaryCodec();
                const __actionStreams = createActionStreams(() => __identity(false)?.execution,
                    __actionStreamNext, __actionStreamClose, __wire.encode, __wire.decode);
                ${__minirpLibrarySource}
                const __storageApi = createStorageApi((method, args) => method.startsWith("library.")
                    ? __libraryCall({method:method.slice("library.".length), args}) : __filesCall({method,args}), true);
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
                const __openAssetRead = url => __storageApi.assets.openRead(url);
                const __assets = Object.freeze({
                    openRead: __openAssetRead,
                    openWrite: __storageApi.assets.openWrite,
                    write: __storageApi.assets.write,
                    watch: __flows.watchAsset,
                    open: __openAssetRead,
                });
                const __localSkills = Object.freeze({
                    Hooks: Object.freeze(__flows.hooks),
                    Skills: createSkillClient(() => __listSkills(false), __inspect, info => {
                        const client = __clients[info.url?.href ?? info.name];
                        if (!client) throw new Error("Skill access is no longer available.");
                        return client;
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
                    listContainers: () => __storageCall({method:"listContainers"}),
                    getContainerAssetURL: (kind, scope) => __storageCall({method:"getContainerAssetURL", args:{kind, scope}}),
                    getLibraryAssetURL: (kind, scope) => __storageCall({method:"getLibraryAssetURL", args:{kind, scope}})
                }), ContainerFS: __storageApi.containerFS, Assets: __assets, Library: Object.freeze({
                    read: __library.read,
                    modify: __library.modify, init: __library.init, upgrade: __library.upgrade,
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
                let __clients = Object.create(null);
                let __clientShapes = Object.create(null);
                let api;
                const __bindSkills = (() => {
                    ${__minirpTaskSource}
                    const tasks = createTaskClient(__taskRequest, __wire, __flows);
                    return function bindSkills() {
                    tasks.clear();
                    const {clients, live} = __clientInfo();
                    const byUrl = Object.create(null);
                    const shapes = Object.create(null);
                    const aliases = Object.create(null);
                    const ambiguous = new Set();
                    const management = Object.create(null);
                    for (const info of clients) {
                        const {id, name, url, binding, local, shape, hasHooks, contracts, hooks} = info;
                        const methods = id === "Skills" || id === "CodeMode" ? {} : __skills[binding];
                        const rpc = Object.create(null);
                        const streams = __skillStreams(id);
                        for (const contract of id === "Skills" || id === "CodeMode" ? [] : contracts) {
                            const member = contract.name;
                            const call = methods[member];
                            if (streams.includes(member)) {
                                rpc[member] = input => __actionStreams.open({skill:id, method:member}, input);
                            } else {
                                const action = __wire.wrap(call);
                                const hydrate = hasTaskResult(contract.returns)
                                    ? async input => tasks.hydrate(await action(input), contract.returns)
                                    : action;
                                rpc[member] = contract.resultFlow
                                    ? async input => __flows.result(await action(input), contract.resultFlow)
                                    : hydrate;
                            }
                        }
                        if (id === "Communications" && rpc.subscribeFlow) rpc.subscribeFlow = __flows.subscribe;
                        __flows.bindSkill(rpc, url, contracts);
                        const localClient = __localSkills[id];
                        const names = localClient ? (!live ? Object.keys(localClient) : local) : [];
                        const stub = !hasHooks && __clientShapes[url] === shape ? __clients[url] :
                            createSkillStub([...Object.keys(rpc), ...names], member => Object.getOwnPropertyDescriptor(rpc, member) ??
                                Object.getOwnPropertyDescriptor(localClient, member), hooks, __flows.field);
                        byUrl[url] = stub;
                        shapes[url] = shape;
                        if (id === "Skills") management[id] = stub;
                        if (Object.hasOwn(aliases, name) || ambiguous.has(name)) {
                            delete aliases[name];
                            ambiguous.add(name);
                        } else aliases[name] = stub;
                    }
                    if (!live) for (const [name, client] of Object.entries(__localSkills)) {
                        if (!Object.hasOwn(aliases, name) && !ambiguous.has(name)) aliases[name] = client;
                    }
                    Object.assign(aliases, management);
                    __clients = Object.freeze(byUrl);
                    __clientShapes = Object.freeze(shapes);
                    api = Object.freeze(aliases);
                    };
                })();
            `;
            const vm = prepared ? preparedVm.vm : reuse ? savedVm : previous ? runtime.experimental.restore(__minirpDecodeSession(previous.data))
                : runtime.experimental.session({ runId: key });
            preparedVm = undefined;
            if (runVm) savedVm = vm;
            const setupCode = previous ? "" : __minirpProgram(prelude);
            const setup = await vm.eval(setupCode + '\n__flows.bindSubscriptionProof(' + stringify(flowProof ?? null) + '); __bindSkills();',
                { runId: key + "-setup", signal: lifecycle.signal });
            if (!setup.ok) throw new Error(setup.error.message);
            let outcome;
            globalThis.__minirpThrowSink = recordThrow;
            try {
                outcome = await vm.eval(code, { runId: key, signal: lifecycle.signal });
            } finally {
                delete globalThis.__minirpThrowSink;
            }
            if (lifecycle.signal.aborted)
                await vm.eval("__releaseExecutionSignal(true)", { runId: key + "-cancel-handlers" });
            if (!outcome.ok) {
                // PsychoScript flattens unhandled exceptions to text. Only forward diagnostics
                // previously returned by this run's host, never a script-supplied object.
                error = outcome.error.message;
                if (outcome.error.kind === "SnapshotError") errorCode = "resource_exhausted";
                const name = error.split(":", 1)[0];
                const diagnostic = diagnostics.get(name);
                if (diagnostic && error.startsWith(name + ": " + diagnostic.message)) failure = diagnostic.result;
                else if (thrown.length) {
                    const last = thrown.at(-1);
                    error = last.name === "ThrownValue" && last.message === "Non-primitive value."
                        ? "Uncaught non-primitive value." : errorHeader(error) || "Script error.";
                }
                return;
            }
            result = outcome.value;
            resultUndefined = result === undefined;
            if (pending.size || reads.size)
                throw new Error("Await all tool calls before returning from the script.");
            const idle = await vm.eval("__releaseExecutionSignal(false); __actionStreams.assertIdle(); __storageApi.assertIdle()",
                { runId: key + "-idle", signal: lifecycle.signal });
            if (!idle.ok) throw new Error(idle.error.message);
            if (persist) {
                const {snapshot: saved, bytes} = vm.minirpSave({maxBytes: 4 * 1024 * 1024});
                snapshot = { bindings, data: bytes.toBase64() };
                reusable = runVm && vm.minirpCanReuse(saved);
            }
        } catch (problem) {
            error = String(problem?.message ?? problem);
            result = undefined;
            resultUndefined = false;
            if (problem?.name === "SuspendError" || problem?._tag === "SuspendError" || problem?.name === "SnapshotError")
                errorCode = /limit|larger|too large|exceed|memory/i.test(error) ? "resource_exhausted" : "snapshot_error";
        } finally { done = true; }
    }

    function requireRun(run) {
        if (run !== key) throw new Error("The program is unavailable.");
    }

    function emitOutput(text) {
        if (text.length <= outputInlineChars) return text;
        pendingOutput = text;
        outputOffset = 0;
        return stringify({ __minirpStream: true });
    }

    function startExecution(run, payload) {
        if (key !== undefined) throw new Error("The program was already started.");
        key = run;
        lifecycle = new AbortController();
        void main(payload);
    }

    function replyExecution(run, payload) {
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
    }

    function finishExecution(run, abort) {
        requireRun(run);
        pendingInput = null;
        inputKind = inputRun = undefined;
        pendingOutput = undefined;
        outputOffset = 0;
        if (!abort || done) return;
        lifecycle.abort();
        const reason = new Error("Execution cancelled.");
        reason.name = "AbortError";
        for (const item of pending.values()) item.reject(reason);
        for (const item of reads.values()) item.reject(reason);
        pending.clear();
        reads.clear();
        requests.length = flowRequests.length = 0;
    }

    function pollExecution(run) {
        requireRun(run);
        if (pendingOutput !== undefined) throw new Error("Previous Code Mode output has not been read.");
        let text;
        if (requests.length || flowRequests.length) {
            text = stringify({ requests: requests.splice(0), flows: flowRequests.splice(0) });
        } else if (!done) {
            text = stringify({ requests: requests.splice(0), flows: flowRequests.splice(0) });
        } else {
            try {
                text = stringify({ done, result, error, failure, snapshot,
                    ...(thrown.length ? { thrown } : {}),
                    ...(resultUndefined ? { resultUndefined: true } : {}),
                    ...(errorCode !== undefined ? { errorCode } : {}),
                    ...(runVm ? { hot_eligible: reusable } : {}) });
            } catch (problem) {
                // Never return a shortened value as a completed result. Keep the true
                // resource failure for the host err block and discard hot commit state.
                error = "OutputSerializationError: " + String(problem?.message ?? problem);
                errorCode = "resource_exhausted";
                result = snapshot = failure = undefined;
                resultUndefined = false;
                reusable = false;
                return stringify({ done: true, error, errorCode, ...(thrown.length ? { thrown } : {}) });
            }
        }
        return emitOutput(text);
    }

    function beginInput(run, kind) {
        if (!["prepare", "start", "reply"].includes(kind))
            throw new TypeError("Invalid Code Mode input kind.");
        if (pendingInput !== null) throw new Error("Code Mode input is already in progress.");
        if (kind === "start" && key !== undefined) throw new Error("The program was already started.");
        if (kind === "reply" && run !== key) throw new Error("The program is unavailable.");
        inputRun = run;
        inputKind = kind;
        pendingInput = [];
    }

    function chunkInput(run, chunk) {
        if (pendingInput === null || run !== inputRun || typeof chunk !== "string" || chunk.length > 65536)
            throw new TypeError("Invalid Code Mode input chunk.");
        pendingInput.push(chunk);
    }

    function endInput(run, kind) {
        if (pendingInput === null || run !== inputRun || kind !== inputKind)
            throw new Error("Code Mode input is not active.");
        const payload = pendingInput.join("");
        pendingInput = null;
        inputRun = inputKind = undefined;
        if (kind === "prepare") prepare(run, payload);
        else if (kind === "start") startExecution(run, payload);
        else replyExecution(run, payload);
    }

    function takeOutputChunk(run, maxChars) {
        requireRun(run);
        if (pendingOutput === undefined) throw new Error("No Code Mode output is pending.");
        if (!Number.isSafeInteger(maxChars) || maxChars < 1 || maxChars > maxChunkChars)
            throw new TypeError("Invalid Code Mode output chunk size.");
        let end = Math.min(outputOffset + maxChars, pendingOutput.length);
        if (end < pendingOutput.length) {
            const unit = pendingOutput.charCodeAt(end - 1);
            if (unit >= 0xD800 && unit <= 0xDBFF) end--;
        }
        if (end <= outputOffset) throw new Error("Invalid Code Mode output boundary.");
        const chunk = pendingOutput.slice(outputOffset, end);
        outputOffset = end;
        if (outputOffset >= pendingOutput.length) { pendingOutput = undefined; outputOffset = 0; }
        return (pendingOutput === undefined ? "1" : "0") + chunk;
    }

    Object.defineProperty(globalThis, "__minirp", { value: freeze({
        prepare,
        start: startExecution,
        commit(run) {
            requireRun(run);
            if (!runVm || !done || !reusable || error || failure || pending.size || reads.size ||
                requests.length || flowRequests.length || pendingInput !== null || pendingOutput !== undefined)
                throw new Error("The Run context cannot be reused.");
            clearExecution();
        },
        finish: finishExecution,
        reply: replyExecution,
        poll: pollExecution,
        beginInput,
        chunkInput,
        endInput,
        takeOutputChunk,
    }) });
})();
