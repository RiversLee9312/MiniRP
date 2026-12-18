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
    const unwrap = result => result.present ? decode(result.value) : undefined;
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
    function collect(field, mode) {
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
        if (mode === "state") flow.current = field.current;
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
    function watchShell(input) {
        if (typeof input?.id !== "string" || Object.keys(input).length !== 1)
            throw new TypeError("Expected a Shell job ID.");
        return collect(bind(freeze({type: "shellJob", id: input.id})), "state");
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
    return { field, describe, renew() { execution = {}; },
        stateFlow: field => collect(field, "state"), sharedFlow: field => collect(field, "shared"),
        watchAsset: url => observe(url, "asset"), watchLibrary: url => observe(url, "library"), watchShell, watchRun,
        watchCommand: input => watchRequest(input, "sessionCommand"),
        watchLifecycle: input => watchRequest(input, "roomLifecycle") };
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
