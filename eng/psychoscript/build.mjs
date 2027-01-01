import { build } from "esbuild"
import rewritePattern from "regexpu-core"
import { execFileSync } from "node:child_process"
import { fileURLToPath } from "node:url"
import { mkdir, readFile, writeFile } from "node:fs/promises"
import { brotliCompressSync, constants } from "node:zlib"
import { createContext, runInContext } from "node:vm"
import { deepStrictEqual } from "node:assert"
import { resourceCompiler, resourcePrelude } from "./resource-management.mjs"
import { codecOutputSource, consoleOutputSource, executeOutputSource, interpreterOutputSource, optionsOutputSource, sessionOutputSource } from "./output-runtime.mjs"
import { asyncErrorOutputSource, errorOutputSource, vmErrorOutputSource } from "./output-runtime.mjs"
import { mutableRecordGlobals, mutableRecordObjects, mutableRecordObjectMethods, mutableRecordVm } from "./mutable-record.mjs"

process.chdir(fileURLToPath(new URL(".", import.meta.url)))
const output = "../../src/MiniRP.Core/Vendor"
await mkdir(output, { recursive: true })

function replaceOnce(source, search, replacement) {
    const parts = source.split(search)
    if (parts.length !== 2) throw new Error("PsychoScript source adapter needs to be updated: " + search)
    return parts.join(replacement)
}

const disposableSymbols = {
    "model.js": source => replaceOnce(replaceOnce(source, 'export const AsyncIteratorSymbol',
        'export const AsyncDisposeSymbol = Symbol("Symbol.asyncDispose");\nexport const DisposeSymbol = Symbol("Symbol.dispose");\nexport const AsyncIteratorSymbol'),
        '    AsyncIteratorSymbol,', '    AsyncIteratorSymbol,\n    AsyncDisposeSymbol,\n    DisposeSymbol,'),
    "globals.js": source => replaceOnce(replaceOnce(source,
        'import { AsyncIteratorSymbol, IteratorSymbol', 'import { AsyncDisposeSymbol, DisposeSymbol, AsyncIteratorSymbol, IteratorSymbol'),
        '        asyncIterator: AsyncIteratorSymbol,', '        asyncIterator: AsyncIteratorSymbol,\n        asyncDispose: AsyncDisposeSymbol,\n        dispose: DisposeSymbol,'),
    "codec.js": source => replaceOnce(replaceOnce(source,
        'import { AsyncIteratorSymbol, HostFailure', 'import { AsyncDisposeSymbol, DisposeSymbol, AsyncIteratorSymbol, HostFailure'),
        '    ["asyncIterator", AsyncIteratorSymbol],', '    ["asyncIterator", AsyncIteratorSymbol],\n    ["asyncDispose", AsyncDisposeSymbol],\n    ["dispose", DisposeSymbol],'),
}
const suppressedError = {
    "intrinsics.js": source => replaceOnce(replaceOnce(source,
        '    "AggregateError",', '    "AggregateError",\n    "SuppressedError",'),
        '        AggregateError: derived("AggregateError"),', '        AggregateError: derived("AggregateError"),\n        SuppressedError: derived("SuppressedError"),'),
    "errors.js": source => replaceOnce(replaceOnce(replaceOnce(source, '        if (type === "AggregateError") {', `        if (type === "SuppressedError") {
            const message = args[2];
            return withPrimitives("string", message === undefined ? [] : [message], ([text]) => withReads(() => {
                const error = createErrorValue(proto, message === undefined ? undefined : coerceToString(text), ctx.vm.stackTrace());
                define(error, "error", args[0], hidden);
                define(error, "suppressed", args[1], hidden);
                return error;
            }), true);
        }
        if (type === "AggregateError") {`),
        '        length: type === "AggregateError" ? 2 : 1,', '        length: type === "SuppressedError" ? 3 : type === "AggregateError" ? 2 : 1,'),
        '        const value = error.value;\n        if (value instanceof ErrorObj) {', `        let value = error.value;
        // Reawaiting one failed terminal Promise can suppress the same error on disposal.
        if (value instanceof ErrorObj && peek(value, "name") === "SuppressedError") {
            const cause = peek(value, "error");
            if (cause instanceof ErrorObj && cause === peek(value, "suppressed")) value = cause;
        }
        if (value instanceof ErrorObj) {`),
}
function guestSymbols(source, name) {
    if (name === "model.js") return source + `
const guestSymbolRegistry = new Map();
const guestSymbolKeys = new Map();
export const registeredSymbol = key => {
    if (!guestSymbolRegistry.has(key)) {
        const symbol = Symbol(key);
        guestSymbolRegistry.set(key, symbol);
        guestSymbolKeys.set(symbol, key);
    }
    return guestSymbolRegistry.get(key);
};
export const registeredSymbolKey = symbol => guestSymbolKeys.get(symbol);
`;
    if (name === "globals.js") {
        source = replaceOnce(source, "import { AsyncDisposeSymbol, DisposeSymbol, AsyncIteratorSymbol", "import { registeredSymbol, registeredSymbolKey, AsyncDisposeSymbol, DisposeSymbol, AsyncIteratorSymbol");
        source = replaceOnce(source, `        call: () => {
            throw typeError("Symbol is not callable; only Symbol.asyncIterator, Symbol.iterator, Symbol.toPrimitive and Symbol.toStringTag are available.");
        },
        callback: false,`, `        length: 0,
        call: (_, args) => withReads(() => Symbol(args[0] === undefined ? undefined : getSymbolDescription(args[0]))),`);
        source = replaceOnce(source, "const symbolGlobal = (ctx) => {", `const getSymbolDescription = value => {
    if (typeof value === "symbol") throw typeError("Cannot convert a Symbol value to a string.");
    return coerceToString(value);
};
const symbolGlobal = (ctx) => {`);
        source = replaceOnce(source, "const self = (thisValue, name) => {\n        if (typeof thisValue === \"symbol\")", `methods(builtins, symbol, [
        ["for", 1, (_, args) => withReads(() => registeredSymbol(getSymbolDescription(args[0])))],
        ["keyFor", 1, (_, args) => {
            if (typeof args[0] !== "symbol") throw typeError("Expected a Symbol.");
            return registeredSymbolKey(args[0]);
        }],
    ]);
    const self = (thisValue, name) => {\n        if (typeof thisValue === "symbol")`);
        return replaceOnce(source, "coerceToInteger, define,", "coerceToInteger, coerceToString, define,");
    }
    source = replaceOnce(source, "import { AsyncDisposeSymbol, DisposeSymbol, AsyncIteratorSymbol", "import { registeredSymbol, registeredSymbolKey, AsyncDisposeSymbol, DisposeSymbol, AsyncIteratorSymbol");
    source = replaceOnce(source, "class Encoder {", "class Encoder {\n    guestSymbols = new Map();");
    source = replaceOnce(source, `                if (name === undefined)
                    throw new SnapshotError(\`Codec gap: the symbol \${String(value)} has no name.\`);
                return ["s", name];`, `                if (name !== undefined) return ["s", name];
                const registered = registeredSymbolKey(value);
                if (registered !== undefined) return ["R", registered];
                let id = this.guestSymbols.get(value);
                if (id === undefined) { id = this.guestSymbols.size; this.guestSymbols.set(value, id); }
                return ["S", id, value.description ?? null];`);
    source = replaceOnce(source, "class Decoder {", "class Decoder {\n    guestSymbols = new Map();");
    return replaceOnce(source, '            case "s":\n                return symbols.get', `            case "R":
                return registeredSymbol(text(value[1], "a registered symbol key"));
            case "S": {
                const id = count(value[1], "a guest symbol id");
                if (!this.guestSymbols.has(id)) this.guestSymbols.set(id, Symbol(value[2] === null ? undefined : text(value[2], "a symbol description")));
                return this.guestSymbols.get(id);
            }
            case "s":
                return symbols.get`);
}
function adaptGuestGlobals(path, source) {
    const name = path.split(/[\\/]/).pop();
    const adapted = guestSymbols(disposableSymbols[name](source), name);
    return name === "globals.js" ? mutableRecordGlobals(adapted, replaceOnce) : adapted;
}
function executionBoundaryCodec(source) {
    source = 'import { isLiveStreamResource } from "../runtime/references.js";\n' + source;
    source = replaceOnce(source, '    record(object, id) {', `    record(object, id) {
        if (object instanceof PromiseObj && object.state === "pending" ||
            object instanceof GeneratorObj && object.state !== "completed" ||
            object instanceof Obj && (object.props.has("$minirpExecutionResource") || isLiveStreamResource(object))) {
            throw new SnapshotError("Execution-bound resources cannot be saved. Keep ordinary data from the completed operation.");
        }`)
    // Recreate zero-length views first, then detach their shared buffer. This
    // preserves the transferred buffer's identity and detached state on restore.
    source = replaceOnce(source, 'return { t: "DataView", b: this.ref(object.buffer), o: object.byteOffset, l: object.byteLength };',
        'return { t: "DataView", b: this.ref(object.buffer), o: object.buffer.detached ? 0 : object.byteOffset, l: object.buffer.detached ? 0 : object.byteLength };')
    source = replaceOnce(source, 'return { t: "ArrayBuffer", d: base64(new Uint8Array(object)) };',
        'return object.detached ? { t: "ArrayBuffer", d: "", detached: true } : { t: "ArrayBuffer", d: base64(new Uint8Array(object)) };')
    source = replaceOnce(source, '    resets = [];', '    resets = [];\n    detachedBuffers = [];')
    source = replaceOnce(source, '            case "ArrayBuffer":\n                return fromBase64(text(record.d, "bytes")).buffer;', `            case "ArrayBuffer": {
                const buffer = fromBase64(text(record.d, "bytes")).buffer;
                if (record.detached === true) {
                    if (buffer.byteLength !== 0) invalid("a detached buffer contains data.");
                    this.detachedBuffers.push(buffer);
                }
                return buffer;
            }`)
    return replaceOnce(source, '        this.checkMemory();\n        if (this.hostFunctions.length === 0)',
        '        this.checkMemory();\n        for (const buffer of this.detachedBuffers) buffer.transfer(0);\n        if (this.hostFunctions.length === 0)')
}
function sessionAdapter(source) {
    source = replaceOnce(source,
        "    save(options) {",
        "    save(options, includeBytes = false) {")
    source = replaceOnce(source, `        if (options?.maxBytes !== undefined) {
            const size = toBytes(snapshot).byteLength;
            if (size > options.maxBytes) {`, `        let bytes;
        if (includeBytes || options?.maxBytes !== undefined) {
            bytes = toBytes(snapshot);
            const size = bytes.byteLength;
            if (options?.maxBytes !== undefined && size > options.maxBytes) {`)
    source = replaceOnce(source,
        "        return snapshot;\n    }\n    /** Bounded summary",
        "        return includeBytes ? { snapshot, bytes } : snapshot;\n    }\n    /** Bounded summary")
    return source
}
// Javet's compact Android V8 lacks ICU property escapes. Expand the diagnostic
// tokenizer at build time so non-Latin identifiers retain their original meaning.
const portablePatterns = {
    name: "portable-unicode",
    setup(builder) {
        builder.onLoad({ filter: /MiniRP\.Core[\\/]Flows\.js$/ }, async ({ path }) => ({
            contents: await readFile(path, "utf8"), loader: "text"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/](?:runtime[\\/](?:model|globals)|snapshot[\\/]codec)\.js$/ }, async ({ path }) => ({
            contents: path.endsWith("codec.js")
                ? codecOutputSource(executionBoundaryCodec(guestSymbols(disposableSymbols["codec.js"](await readFile(path, "utf8")), "codec.js")))
                : adaptGuestGlobals(path, await readFile(path, "utf8")), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]stdlib[\\/]object\.js$/ }, async ({ path }) => ({
            contents: mutableRecordObjectMethods(replaceOnce(await readFile(path, "utf8"),
                'typeof value === "symbol" && wellKnownSymbols.has(value) ? value : coerceToString(value)',
                'typeof value === "symbol" ? value : coerceToString(value)'), replaceOnce), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/]objects\.js$/ }, async ({ path }) => ({
            contents: mutableRecordObjects(replaceOnce(await readFile(path, "utf8"),
                '(typeof key === "string" || wellKnownSymbols.has(key)) && enumerable(target, key)',
                'enumerable(target, key)'), replaceOnce), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/]references\.js$/ }, async ({ path }) => ({
            contents: replaceOnce(replaceOnce(await readFile(path, "utf8"), 'export const hasCircularReference = (container, value, seen) => {', `// Stream controllers and their streams have bidirectional references by design.
export const isStreamResource = value => {
    if (!(value instanceof Obj)) return false;
    const constructor = value.props.get("constructor")?.value;
    if (constructor instanceof Callable && constructor.props.get("prototype")?.value === value) return false;
    for (let proto = value.proto; proto instanceof Obj; proto = proto.proto) {
        if (proto.props.has("$minirpStreamPrototype")) return true;
    }
    return false;
};
export const isLiveStreamResource = value => {
    if (!isStreamResource(value)) return false;
    const state = value.props.get("_state")?.value;
    if (state !== undefined) return state !== "closed" && state !== "errored";
    for (const key of ["_ownerReadableStream", "_ownerWritableStream", "_controlledReadableStream", "_controlledReadableByteStream", "_controlledWritableStream", "_controlledTransformStream", "_associatedReadableByteStreamController"]) {
        if (value.props.has(key)) {
            const owner = value.props.get(key)?.value;
            return owner !== undefined && isLiveStreamResource(owner);
        }
    }
    if (value.props.has("_readable") && value.props.has("_writable"))
        return isLiveStreamResource(value.props.get("_readable")?.value) || isLiveStreamResource(value.props.get("_writable")?.value);
    if (value.props.has("readable") && value.props.has("writable"))
        return isLiveStreamResource(value.props.get("readable")?.value) || isLiveStreamResource(value.props.get("writable")?.value);
    return true;
};
export const hasCircularReference = (container, value, seen) => {
    if (isStreamResource(container) || isStreamResource(value)) return false;`),
            '        if (seen.has(current))\n            continue;', '        if (seen.has(current) || isStreamResource(current))\n            continue;'), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]stdlib[\\/]typed-array\.js$/ }, async ({ path }) => ({
            contents: replaceOnce(await readFile(path, "utf8"), 'defineAccessor(proto, "detached", (thisValue) => (self(thisValue, "detached"), false));', `defineAccessor(proto, "detached", (thisValue) => Boolean(self(thisValue, "detached").data.detached));
    methods(builtins, proto, [["transfer", 0, (thisValue, args) => {
        const data = self(thisValue, "transfer").data;
        if (typeof data.transfer !== "function") throw typeError("ArrayBuffer transfer is unavailable.");
        return numbers([args[0]], ([length]) => {
            const size = args[0] === undefined ? data.byteLength : toIndex(length, "array buffer length");
            if (size > MAX_ARRAY_LENGTH) throw rangeError("Array buffer allocation failed");
            return new ArrayBufferObj(builtins.ArrayBuffer, data.transfer(size));
        });
    }]]);`), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/](?:intrinsics|errors)\.js$/ }, async ({ path }) => {
            const source = suppressedError[path.split(/[\\/]/).pop()](await readFile(path, "utf8"))
            return { contents: path.endsWith("errors.js") ? errorOutputSource(source) : source, loader: "js" }
        })
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/](?:async|vm)\.js$/ }, async ({ path }) => ({
            contents: path.endsWith("async.js") ? asyncErrorOutputSource(await readFile(path, "utf8")) :
                mutableRecordVm(vmErrorOutputSource(await readFile(path, "utf8")), replaceOnce), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]compiler[\\/]compile\.js$/ }, async ({ path }) => ({
            contents: resourceCompiler((await readFile(path, "utf8")).replaceAll("\r\n", "\n"), replaceOnce), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]prelude[\\/]source\.js$/ }, async ({ path }) => ({
            contents: replaceOnce(await readFile(path, "utf8"), "export const code = String.raw `", "export const code = String.raw `" + resourcePrelude), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]stdlib[\\/]console\.js$/ }, async ({ path }) => ({
            contents: consoleOutputSource(await readFile(path, "utf8")), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/]options\.js$/ }, async ({ path }) => ({
            contents: optionsOutputSource(await readFile(path, "utf8")), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/]interpreter\.js$/ }, async ({ path }) => ({
            contents: interpreterOutputSource(await readFile(path, "utf8")), loader: "js"
        }))
        // A Run-scoped Code Mode session can skip restore only when the trusted
        // runtime can establish that its host globals and saved graph are reusable.
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/]session\.js$/ }, async ({ path }) => ({
            contents: replaceOnce(replaceOnce(sessionOutputSource(sessionAdapter(await readFile(path, "utf8"))),
                "        this.hostNames = hostNames;", `        this.hostNames = hostNames;
        if (globalThis.__minirpRunVmGuard === true)
            this.minirpHostBindings = new Map([...hostNames].map(name => [name, ctx.globalScope.get(name)?.value]));`),
                "    get busy() {", `    minirpCanReuse(snapshot) {
        if (!this.minirpHostBindings || this.busy || this.appliedPrev.length || this.suspended) return false;
        for (const [name, value] of this.minirpHostBindings)
            if (!Object.is(this.ctx.globalScope.get(name)?.value, value)) return false;
        if (this.ctx.intrinsics.changed().length) return false;
        return !snapshot.records.some(record =>
            record.t === "LostNative" || record.t === "HostFunction" || record.t === "HostValue");
    }
    get busy() {`), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime\.js$/ }, async ({ path }) => ({
            contents: replaceOnce(await readFile(path, "utf8"),
                "    save: (suspendOptions) => session.save(suspendOptions),",
                "    save: (suspendOptions) => session.save(suspendOptions),\n    minirpSave: (suspendOptions) => session.save(suspendOptions, true),\n    minirpCanReuse: (snapshot) => session.minirpCanReuse(snapshot),"), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/]execute\.js$/ }, async ({ path }) => {
            const source = await readFile(path, "utf8")
            const pattern = /[\p{Alphabetic}$_][\p{Alphabetic}\p{N}$_]*/uy
            const ranges = rewritePattern(pattern.source, pattern.flags, { unicodePropertyEscapes: "transform" })
            const portable = source.replace(pattern.source, () => ranges)
            // Code Mode treats the top-level cell as an async body. Keep
            // Acorn's existing restrictions inside switch clauses.
            return { contents: executeOutputSource(replaceOnce(portable, 'const Limited = class extends Base {', `const Limited = class extends Base {
        get allowUsing() {
            return super.allowUsing || this.scopeStack.length === 1;
        }`)), loader: "js" }
        })
    }
}
const bundleOptions = {
    absWorkingDir: process.cwd(),
    bundle: true, minify: true, legalComments: "none",
    // A bare V8 context has no browser-native UTF-8 codecs.
    platform: "neutral", mainFields: ["module", "main"],
    format: "iife", target: "es2023", charset: "ascii", write: false, metafile: true
}

// The resource-management adapter changes both the compiler and the prelude
// source. Generate the corresponding bytecode with that exact compiler and
// verify that decoding the generated table reproduces the fallback instructions.
async function buildPrelude(plugins) {
    const result = await build({
        ...bundleOptions, plugins,
        stdin: {
            resolveDir: process.cwd(), sourcefile: "prelude-generation.js",
            contents: `
                import "./runtime.mjs";
                import { code } from "./node_modules/psychoscript/dist/prelude/source.js";
                import { builtinCodes, saveCodes } from "./node_modules/psychoscript/dist/prelude/bytecode.js";
                import saved from "./node_modules/psychoscript/dist/prelude/bytecode.json";
                globalThis.table = JSON.stringify({
                    generated: saveCodes(code, builtinCodes("@prelude", code).codes),
                    storedFingerprint: saved["@prelude"]?.text
                });
            `
        }
    })
    const context = createContext({}, { codeGeneration: { strings: false, wasm: false } })
    runInContext(result.outputFiles[0].text, context, { timeout: 10000 })
    return JSON.parse(context.table)
}
const {generated: preludeTable} = await buildPrelude([portablePatterns])
const compiledPrelude = {
    name: "compiled-prelude",
    setup(builder) {
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]prelude[\\/]bytecode\.json$/ }, async ({ path }) => {
            const table = JSON.parse(await readFile(path, "utf8"))
            table["@prelude"] = preludeTable
            return { contents: JSON.stringify(table), loader: "json" }
        })
    }
}
const reconstructed = await buildPrelude([portablePatterns, compiledPrelude])
deepStrictEqual(reconstructed, {generated: preludeTable, storedFingerprint: preludeTable.text})

// Run Web Streams as guest code. The polyfill writes to a lexical global
// object; the guest never receives the interpreter's actual global object.
const webStreams = await readFile(output + "/web-streams-polyfill.js", "utf8")
const encodingSource = await readFile("node_modules/@exodus/bytes/fallback/encoding.js", "utf8")
const encodingApi = await readFile("node_modules/@exodus/bytes/fallback/encoding.api.js", "utf8")
const decoderStreams = encodingSource.slice(encodingSource.indexOf("const E_NO_STREAMS"), encodingSource.indexOf("// https://encoding.spec.whatwg.org/#decode\n"))
    .replaceAll("export class", "class")
const sourceConversion = encodingApi.slice(0, encodingApi.indexOf("// Warning: unlike whatwg-encoding"))
    .replace("export function fromSource", "function fromSource")
if (!decoderStreams.includes("class TextEncoderStream") || !sourceConversion.includes("function fromSource"))
    throw new Error("@exodus/bytes stream source adapter needs to be updated.")
await writeFile(output + "/guest-streams.js", `// Generated by eng/psychoscript/build.mjs from web-streams-polyfill and @exodus/bytes 1.16.0 (MIT).
const __streamPlatform = (() => {
    const globalThis = Object.create(null);
    ${webStreams}
    const TransformStream = globalThis.TransformStream;
    ${sourceConversion}
    const define = (obj, key, value) => Object.defineProperty(obj, key, { value, writable: false });
    const utf8fromStringLoose = text => new TextEncoder().encode(text);
    ${decoderStreams}
    for (const name of Object.getOwnPropertyNames(globalThis)) {
        const constructor = globalThis[name];
        if (typeof constructor === "function" && constructor.prototype && !name.endsWith("QueuingStrategy"))
            Object.defineProperty(constructor.prototype, "$minirpStreamPrototype", {value: true});
    }
    for (const constructor of [TextEncoderStream, TextDecoderStream])
        Object.defineProperty(constructor.prototype, "$minirpStreamPrototype", {value: true});
    return Object.assign(globalThis, {TextEncoderStream, TextDecoderStream});
})();
const {ReadableStream, WritableStream, TransformStream, TextEncoderStream, TextDecoderStream,
    ByteLengthQueuingStrategy, CountQueuingStrategy, ReadableStreamDefaultReader, ReadableStreamBYOBReader,
    ReadableStreamDefaultController, ReadableByteStreamController, ReadableStreamBYOBRequest,
    WritableStreamDefaultWriter, WritableStreamDefaultController, TransformStreamDefaultController} = __streamPlatform;
`)

const streamHelpers = await build({
    entryPoints: ["streams.mjs"], bundle: true, write: false, metafile: true,
    format: "iife", globalName: "__stdStreams", target: "es2020", legalComments: "inline"
})
await writeFile(output + "/stream-helpers.js", streamHelpers.outputFiles[0].text +
    "\nconst { toText, toJson, toArrayBuffer, TextLineStream } = __stdStreams;\n")
const deps = new Set(["regenerate-unicode-properties"])
for (const path of Object.keys(streamHelpers.metafile.inputs)) {
    const match = /^node_modules\/((?:@[^/]+\/)?[^/]+)\//.exec(path)
    if (match) deps.add(match[1])
}
for (const [name, entry] of [["psychoscript", "entry.mjs"], ["plugin-compiler", "compiler.mjs"], ["binary", "binary.mjs"]]) {
    const result = await build({
        ...bundleOptions,
        plugins: name === "psychoscript" ? [portablePatterns, compiledPrelude] : [portablePatterns],
        entryPoints: [entry]
    })
    const data = result.outputFiles[0].contents
    if (/\\[pP]\{/.test(result.outputFiles[0].text)) throw new Error("Unexpanded Unicode property in " + name)
    const compressed = brotliCompressSync(data, { params: { [constants.BROTLI_PARAM_QUALITY]: 11 } })
    await writeFile(output + "/" + name + ".js.br", compressed)
    console.log(name, "bytes", data.length, "compressed", compressed.length)
    for (const path of Object.keys(result.metafile.inputs)) {
        const match = /^node_modules\/((?:@[^/]+\/)?[^/]+)\//.exec(path)
        if (match) deps.add(match[1])
    }
}
for (const name of [...deps].sort()) {
    const { version, license } = JSON.parse(await readFile("node_modules/" + name + "/package.json", "utf8"))
    console.log(name, version, license)
}
execFileSync("python", ["licenses.py", ...[...deps].sort()], { stdio: "inherit" })
