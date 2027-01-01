// PsychoScript adapters for the ordered Code Mode exec output runtime.
// The guest console keeps its Web console formatting while reporting the
// explicit stdout/stderr channel immediately instead of inferring it from text.
// Code Mode snapshots never re-enable the old output truncation limit.

function replaceOnce(source, search, replacement) {
    const parts = source.split(search)
    if (parts.length !== 2) throw new Error("PsychoScript output adapter needs an update: " + search)
    return parts.join(replacement)
}

// Intercept failures inside the interpreter, before a catch handler receives
// them. Promise propagation and await keep the same failure wrapper. A finally
// continuation is the exception: the VM constructs another Throw for it.
export function errorOutputSource(source) {
    return replaceOnce(source,
        'export const traceFailure = (error, trace) => {',
        `const reported = new WeakSet();
export const continuedThrow = value => {
    const continuation = new Throw(value);
    reported.add(continuation);
    return continuation;
};
export const reportThrow = error => {
    const sink = globalThis.__minirpThrowSink;
    if (!sink || reported.has(error)) return;
    if (!(error instanceof Throw || error instanceof PendingThrow || error instanceof HostFailure)) return;
    reported.add(error);
    // Only inspect primitive data slots. Never evaluate a program accessor,
    // format an object, export a stack or give the observer the thrown value.
    if (error instanceof HostFailure) return sink("Error", "Host operation failed.");
    if (error instanceof PendingThrow) return sink(error.type, error.message);
    const value = error.value;
    if (value instanceof ErrorObj) {
        const name = peek(value, "name");
        const message = peek(value, "message");
        return sink(typeof name === "string" ? name : "Error", typeof message === "string" ? message : "");
    }
    if (value === null || ["string", "number", "boolean", "undefined"].includes(typeof value))
        return sink("ThrownValue", String(value));
    sink("ThrownValue", "Non-primitive value.");
};
export const traceFailure = (error, trace) => {
    reportThrow(error);`)
}

export function asyncErrorOutputSource(source) {
    return replaceOnce(
        'import {reportThrow} from "./runtime/errors.js";\n' + source,
        '        promise.state = completion.ok ? "fulfilled" : "rejected";',
        `        if (!completion.ok) reportThrow(completion.error);
        promise.state = completion.ok ? "fulfilled" : "rejected";`)
}

export function vmErrorOutputSource(source) {
    source = replaceOnce(
        'import {continuedThrow} from "./runtime/errors.js";\n' + source,
        'throw new Throw(frame.regs[fin[offset + 1]]);',
        'throw continuedThrow(frame.regs[fin[offset + 1]]);')
    // disposeResources drains the entire stack before propagating its last
    // failure. Each disposal that failed has already reported its throw.
    return replaceOnce(source, '        throw new Throw(val);',
        `        if ((frame.code.flags & CodeFlags.INTERNAL) && frame.code.name === "drain")
            throw continuedThrow(val);
        throw new Throw(val);`)
}

export function consoleOutputSource(source) {
    source = replaceOnce(source,
        `    const push = (prefix, message) => {
        const indent = state().indent;
        ctx.logs.push(prefix + (indent === "" ? message : message.replace(/^/gm, indent)));
        return undefined;
    };`,
        `    const push = (prefix, message, channel = "verbose") => {
        const indent = state().indent;
        const text = prefix + (indent === "" ? message : message.replace(/^/gm, indent));
        ctx.logs.push(text);
        if (ctx.consoleSink !== undefined) ctx.consoleSink(channel === "error", text);
        return undefined;
    };`)
    source = replaceOnce(source,
        `        if (start === undefined)
            push("[warn] ", \`No such label '\${name}' for console.\${method}()\`);`,
        `        if (start === undefined)
            push("[warn] ", \`No such label '\${name}' for console.\${method}()\`, "error");`)
    source = replaceOnce(source,
        `        ...consoleMethods.map((name) => [name, 0, (_, args) => push(prefixOf(name), formatConsoleMessage(name, args))]),`,
        `        ...consoleMethods.map((name) => [name, 0, (_, args) => push(prefixOf(name), formatConsoleMessage(name, args), name === "warn" || name === "error" ? "error" : "verbose")]),`)
    source = replaceOnce(source,
        `                return push("[error] ", rest.length === 0 ? "Assertion failed" : \`Assertion failed\${separator}\${formatArgs(rest)}\`);`,
        `                return push("[error] ", rest.length === 0 ? "Assertion failed" : \`Assertion failed\${separator}\${formatArgs(rest)}\`, "error");`)
    source = replaceOnce(source,
        `                    return push("[warn] ", \`Count for '\${name}' does not exist\`);`,
        `                    return push("[warn] ", \`Count for '\${name}' does not exist\`, "error");`)
    source = replaceOnce(source,
        `        ["trace", 0, (_, args) => push("[error] ", args.length === 0 ? "Trace" : \`Trace: \${formatArgs(args)}\`)],`,
        `        ["trace", 0, (_, args) => push("[error] ", args.length === 0 ? "Trace" : \`Trace: \${formatArgs(args)}\`, "error")],`)
    return replaceOnce(source,
        `                    return push("[warn] ", \`Label '\${name}' already exists for console.time()\`);`,
        `                    return push("[warn] ", \`Label '\${name}' already exists for console.time()\`, "error");`)
}

export function optionsOutputSource(source) {
    return replaceOnce(source,
        `        globals: options.globals,`,
        `        globals: options.globals,
        consoleSink: options.consoleSink,`)
}

export function interpreterOutputSource(source) {
    source = replaceOnce(source,
        `        this.logs = [];
        this.hosts = undefined;`,
        `        this.logs = [];
        this.consoleSink = undefined;
        this.hosts = undefined;`)
    return replaceOnce(source,
        `        if (options.logs !== undefined)
            this.logs = options.logs;`,
        `        if (options.logs !== undefined)
            this.logs = options.logs;
        if (options.consoleSink !== undefined)
            this.consoleSink = options.consoleSink;`)
}

export function executeOutputSource(source) {
    source = replaceOnce(source,
        `                timeoutMs: saw.limits.timeoutMs ?? undefined,
                maxOutputBytes: saw.limits.maxOutputBytes ?? undefined,`,
        `                timeoutMs: saw.limits.timeoutMs ?? undefined,
                maxOutputBytes: setup.limits.maxOutputBytes,`)
    source = replaceOnce(source,
        `                const result = outcome.value ?? null;`,
        `                const result = outcome.value;`)
    source = replaceOnce(source,
        `const runOptions = (setup, run, bindings, hostNames) => ({
    modules: setup.modules,`,
        `const runOptions = (setup, run, bindings, hostNames) => ({
    modules: setup.modules,
    consoleSink: setup.consoleSink,`)
    return source
}

export function sessionOutputSource(source) {
    source = replaceOnce(source,
        `                timeoutMs: saw.limits.timeoutMs ?? undefined,
                maxOutputBytes: saw.limits.maxOutputBytes ?? undefined,`,
        `                timeoutMs: saw.limits.timeoutMs ?? undefined,
                maxOutputBytes: setup.limits.maxOutputBytes,`)
    return replaceOnce(source,
        `                value: completion.value ?? null,`,
        `                value: completion.value,`)
}

export function codecOutputSource(source) {
    return replaceOnce(source,
        `        skip: ["builtins", "vm", "intrinsics", "hosts", "hostNamespaces", "moduleGlobals", "sources", "prelude", "made", "intrinsicGlobals", "intrinsicScope"],`,
        `        skip: ["builtins", "vm", "intrinsics", "hosts", "hostNamespaces", "moduleGlobals", "sources", "prelude", "made", "intrinsicGlobals", "intrinsicScope", "consoleSink"],`)
}
