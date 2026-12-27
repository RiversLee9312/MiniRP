function hasTaskResult(schema) {
    return !!schema && (schema.format === "action-task" || hasTaskResult(schema.items) ||
        Object.values(schema.properties ?? {}).some(hasTaskResult) || schema.oneOf?.some(hasTaskResult));
}

// Only Action results selected by the declared schema reach this binding.
function createTaskClient(call, wire, flows, remember) {
    let references = new Map();
    function bind(value) {
        const {id, kind} = value;
        const existing = references.get(id);
        if (existing) {
            existing.status = value.status;
            return existing.task;
        }
        const entry = {status: value.status};
        const controller = Object.create(null);
        controller.cancel = () => call("taskCancel", {id});
        for (const method of Object.keys(value.controller)) {
            if (method === "cancel") continue;
            controller[method] = async (input = {}) => {
                if (!input || typeof input !== "object" || Array.isArray(input))
                    throw new TypeError("Expected task controller arguments as an object.");
                return wire.decode(await call("taskCall", {id, method, input: await wire.encode(input)}));
            };
        }
        const task = {id, kind, get status() { return entry.status; }, controller: Object.freeze(controller)};
        if (value.valueTask) {
            task.watch = async () => flows.result(await call("taskWatch", {id}), "shared");
            task.readHistory = async (options = {}) => {
                if (!options || typeof options !== "object" || Array.isArray(options) ||
                    Object.keys(options).some(key => key !== "cursor" && key !== "limit"))
                    throw new TypeError("Expected readHistory({cursor?, limit?}).");
                const {cursor, limit} = options;
                if (cursor !== undefined && typeof cursor !== "string")
                    throw new TypeError("Expected a string cursor.");
                if (limit !== undefined && (!Number.isSafeInteger(limit) || limit < 0))
                    throw new TypeError("Expected a non-negative integer limit.");
                const request = {id};
                if (cursor !== undefined) request.cursor = cursor;
                if (limit !== undefined) request.limit = limit;
                return wire.decode(await call("taskHistory", request));
            };
        }
        entry.task = Object.freeze(task);
        references.set(id, entry);
        if (remember) remember(entry.task, id);
        return entry.task;
    }

    function hydrate(value, schema, depth = 0) {
        if (value === null || value === undefined || !schema || depth > 12) return value;
        if (schema.format === "action-task") return bind(value);
        if (Array.isArray(value))
            return schema.items ? value.map(item => hydrate(item, schema.items, depth + 1)) : value;
        if (typeof value !== "object") return value;
        if (Array.isArray(schema.oneOf)) {
            const matches = schema.oneOf.filter(variant => variant.required.every(key => Object.hasOwn(value, key) &&
                (!Object.hasOwn(variant.properties[key], "const") || variant.properties[key].const === value[key])));
            if (matches.length !== 1) throw new TypeError("Expected exactly one declared result variant.");
            return hydrate(value, matches[0], depth + 1);
        }
        for (const [key, child] of Object.entries(schema.properties ?? {}))
            if (Object.hasOwn(value, key)) value[key] = hydrate(value[key], child, depth + 1);
        return value;
    }
    return Object.freeze({hydrate, clear() { references = new Map(); }});
}
