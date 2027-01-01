// Loaded in both the plugin isolate and the PsychoScript guest. A cursor is
// specific to one iterator, so a slow collector never consumes a peer's values.
function createFlows(read, decode = value => value) {
    const urls = new WeakMap();
    const descriptors = new WeakMap();
    const setUrl = urls.set.bind(urls);
    const getUrl = urls.get.bind(urls);
    const setDescriptor = descriptors.set.bind(descriptors);
    const getDescriptor = descriptors.get.bind(descriptors);
    const freeze = Object.freeze;
    let execution = {};
    let sequence = 0;
    const gapError = result => {
        const skipped = result?.gap?.skipped;
        const error = new Error(typeof skipped === "number"
            ? "SharedFlow missed " + skipped + " value(s). Resynchronize the Flow."
            : "SharedFlow missed values. Resynchronize the Flow.");
        error.name = "FlowGapError";
        error.code = "flow_gap";
        error.needsResync = true;
        if (typeof skipped === "number") error.skipped = skipped;
        return error;
    };
    const rejectGap = result => {
        if (result?.needsResync === true || result?.gap != null) throw gapError(result);
        return result;
    };
    const unwrap = result => {
        rejectGap(result);
        return result.present ? decode(result.value) : undefined;
    };
    function field(url) { return bind(freeze({type: "hook", href: url})); }
    function bind(target) {
        const owner = execution;
        const source = freeze({
            current: async () => unwrap(await read(locate(source), "current", ++sequence)),
            next: async () => unwrap(await read(locate(source), "next", ++sequence))
        });
        setUrl(source, {target, owner});
        return source;
    }
    function locate(field) {
        const source = getUrl(field);
        if (!source || source.owner !== execution) throw new TypeError("Expected a flow field from this execution.");
        return source.target;
    }
    function collect(field, mode, exposeCurrent = mode === "state") {
        const source = locate(field);
        const flow = {
            [Symbol.asyncIterator]() {
                describe(flow);
                const reader = ++sequence;
                let done = false;
                return freeze({
                    $minirpExecutionResource: "Flow reader",
                    async next() {
                        if (done) return {done: true};
                        describe(flow);
                        const item = await read(source, mode, reader);
                        if (item?.needsResync === true || item?.gap != null) {
                            done = true;
                            throw gapError(item);
                        }
                        if (item.closed) done = true;
                        if (done) return {done: true};
                        return {done: false, value: decode(item.value)};
                    },
                    async return() {
                        if (!done) {
                            done = true;
                            await read(source, "close", reader);
                        }
                        return {done: true};
                    },
                    [Symbol.asyncIterator]() { return this; }
                });
            }
        };
        if (exposeCurrent) flow.current = field.current;
        setDescriptor(flow, freeze({source, mode, execution}));
        return freeze(flow);
    }
    function describe(flow) {
        const source = getDescriptor(flow);
        if (!source || source.execution !== execution) throw new TypeError("Expected a StateFlow or SharedFlow from this execution.");
        return source;
    }
    function observe(url, source) {
        if (url?.type !== "asset" || typeof url.href !== "string" || Object.keys(url).length !== 2)
            throw new TypeError("Expected an Asset URL object.");
        const asset = freeze({type: "asset", href: url.href});
        return collect(bind(source === "asset" ? asset : freeze({type: "library", url: asset})), "shared");
    }
    function result(handle, mode = "state") {
        if (handle?.type !== "actionFlow" || typeof handle.id !== "string" || Object.keys(handle).length !== 2 ||
            !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/.test(handle.id))
            throw new TypeError("Expected a Flow result from this execution.");
        if (mode !== "state" && mode !== "shared") throw new TypeError("Expected a Flow result mode.");
        return collect(bind(freeze({type: "actionFlow", id: handle.id})), mode);
    }
    function watchRun(input) {
        if (typeof input?.run !== "string" || Object.keys(input).length !== 1)
            throw new TypeError("Expected a subagent run ID.");
        return collect(bind(freeze({type: "subagentRun", id: input.run})), "state");
    }
    function watchRequest(input, type) {
        if (typeof input?.request !== "string" || Object.keys(input).length !== 1)
            throw new TypeError("Expected a request ID.");
        return collect(bind(freeze({type, id: input.request})), "state");
    }
    const watchAsset = url => observe(url, "asset");
    const watchLibrary = url => observe(url, "library");
    const watchCommand = input => watchRequest(input, "sessionCommand");
    const watchLifecycle = input => watchRequest(input, "roomLifecycle");
    // Registered Action streams are bound through the same adapters in both
    // guests. The owning Skill and its authorized projection select them.
    const registered = {
        "minirp://skills/minirp.api/Sessions": {watchCommand},
        "minirp://skills/minirp.base/Subagents": {watchRun},
        "minirp://skills/minirp.api/EnsembleManagement": {watchLifecycle},
        "minirp://skills/minirp.api/Assets": {watch: watchAsset},
        "minirp://skills/minirp.base/Assets": {watch: watchAsset},
        "minirp://skills/minirp.api/Library": {watch: watchLibrary},
        "minirp://skills/minirp.base/Library": {watch: watchLibrary},
    };
    function registeredAction(skill, member) {
        const adapter = registered[skill]?.[member];
        if (!adapter) throw new Error("Missing registered Flow adapter: " + member);
        return adapter;
    }
    return { field, describe, result, renew() { execution = {}; },
        stateFlow: field => collect(field, "state"), sharedFlow: field => collect(field, "shared"),
        watchAsset, watchLibrary, watchRun, watchCommand, watchLifecycle, registeredAction };
}

function createActionStreams(owner, read, close, encode, decode) {
    let sequence = 0;
    const active = new Set();
    return Object.freeze({
        open(address, input = {}) {
            const execution = owner();
            return (async function* () {
                if (execution !== owner()) throw new Error("This streaming Action belonged to an earlier execution.");
                const id = ++sequence;
                active.add(id);
                let finished = false;
                try {
                    let args = {id, ...address, input: await encode(input)};
                    while (execution === owner()) {
                        const result = await read(args);
                        if (result.done) { finished = true; return; }
                        yield decode(result.value);
                        args = {id};
                    }
                    throw new Error("This streaming Action belonged to an earlier execution.");
                } finally {
                    active.delete(id);
                    if (!finished && execution === owner()) await close({id});
                }
            })();
        },
        assertIdle() {
            if (active.size) throw new Error("Release every streaming Action iterator before returning from this execution.");
        }
    });
}
