// PsychoScript adapters for the ordered Code Mode exec output runtime.
// The guest console keeps its Web console formatting while reporting the
// explicit stdout/stderr channel immediately instead of inferring it from text.
// Code Mode snapshots never re-enable the old output truncation limit.

function replaceOnce(source, search, replacement) {
    const parts = source.split(search)
    if (parts.length !== 2) throw new Error("PsychoScript output adapter needs an update: " + search)
    return parts.join(replacement)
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
