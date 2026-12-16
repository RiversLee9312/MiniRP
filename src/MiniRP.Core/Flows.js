// Loaded in both the plugin isolate and the PsychoScript guest. A cursor is
// specific to one iterator, so a slow collector never consumes a peer's values.
function createFlows(read, decode = value => value) {
    const urls = new WeakMap();
    let sequence = 0;
    const unwrap = result => result.present ? decode(result.value) : undefined;
    function field(url) {
        const source = Object.freeze({
            current: async () => unwrap(await read(url, "current", ++sequence)),
            next: async () => unwrap(await read(url, "next", ++sequence))
        });
        urls.set(source, url);
        return source;
    }
    function address(field) {
        const url = urls.get(field);
        if (!url) throw new TypeError("Expected a flow field from this service stub.");
        return url;
    }
    function collect(field, mode) {
        const url = address(field);
        const flow = {
            [Symbol.asyncIterator]() {
                const reader = ++sequence;
                let done = false;
                return {
                    async next() {
                        if (done) return {done: true};
                        const item = await read(url, mode, reader);
                        if (done || item.closed) return {done: true};
                        return {done: false, value: decode(item.value)};
                    },
                    async return() {
                        if (!done) {
                            done = true;
                            await read(url, "close", reader);
                        }
                        return {done: true};
                    },
                    [Symbol.asyncIterator]() { return this; }
                };
            }
        };
        if (mode === "state") flow.current = field.current;
        return Object.freeze(flow);
    }
    return { field, address, stateFlow: field => collect(field, "state"), sharedFlow: field => collect(field, "shared") };
}
