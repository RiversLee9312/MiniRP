import { build } from "esbuild"
import rewritePattern from "regexpu-core"
import { execFileSync } from "node:child_process"
import { fileURLToPath } from "node:url"
import { mkdir, readFile, writeFile } from "node:fs/promises"
import { brotliCompressSync, constants } from "node:zlib"
import { resourceCompiler, resourcePrelude } from "./resource-management.mjs"

process.chdir(fileURLToPath(new URL(".", import.meta.url)))
const output = "../../src/MiniRP.Core/Vendor"
await mkdir(output, { recursive: true })

function replaceOnce(source, search, replacement) {
    const parts = source.split(search)
    if (parts.length !== 2) throw new Error("PsychoScript disposable symbol adapter needs to be updated: " + search)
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
    "errors.js": source => replaceOnce(replaceOnce(source, '        if (type === "AggregateError") {', `        if (type === "SuppressedError") {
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
}
function executionBoundaryCodec(source) {
    return replaceOnce(source, '    record(object, id) {', `    record(object, id) {
        if (object instanceof PromiseObj && object.state === "pending" ||
            object instanceof GeneratorObj && object.state !== "completed" ||
            object instanceof Obj && object.props.has("$minirpExecutionResource")) {
            throw new SnapshotError("Execution-bound resources cannot be saved. Keep ordinary data from the completed operation.");
        }`)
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
                ? executionBoundaryCodec(disposableSymbols["codec.js"](await readFile(path, "utf8")))
                : disposableSymbols[path.split(/[\\/]/).pop()](await readFile(path, "utf8")), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/](?:intrinsics|errors)\.js$/ }, async ({ path }) => ({
            contents: suppressedError[path.split(/[\\/]/).pop()](await readFile(path, "utf8")), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]compiler[\\/]compile\.js$/ }, async ({ path }) => ({
            contents: resourceCompiler((await readFile(path, "utf8")).replaceAll("\r\n", "\n"), replaceOnce), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]prelude[\\/]source\.js$/ }, async ({ path }) => ({
            contents: replaceOnce(await readFile(path, "utf8"), "export const code = String.raw `", "export const code = String.raw `" + resourcePrelude), loader: "js"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/]execute\.js$/ }, async ({ path }) => {
            const source = await readFile(path, "utf8")
            const pattern = /[\p{Alphabetic}$_][\p{Alphabetic}\p{N}$_]*/uy
            const ranges = rewritePattern(pattern.source, pattern.flags, { unicodePropertyEscapes: "transform" })
            const portable = source.replace(pattern.source, () => ranges)
            // Code Mode treats the top-level cell as an async body. Keep
            // Acorn's existing restrictions inside switch clauses.
            return { contents: replaceOnce(portable, 'const Limited = class extends Base {', `const Limited = class extends Base {
        get allowUsing() {
            return super.allowUsing || this.scopeStack.length === 1;
        }`), loader: "js" }
        })
    }
}
const deps = new Set(["regenerate-unicode-properties"])
for (const [name, entry] of [["psychoscript", "entry.mjs"], ["plugin-compiler", "compiler.mjs"], ["binary", "binary.mjs"]]) {
    const result = await build({
        absWorkingDir: process.cwd(), plugins: [portablePatterns],
        entryPoints: [entry], bundle: true, minify: true, legalComments: "none",
        // A bare V8 context has no browser-native UTF-8 codecs.
        platform: "neutral", mainFields: ["module", "main"],
        format: "iife", target: "es2023", charset: "ascii", write: false, metafile: true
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
