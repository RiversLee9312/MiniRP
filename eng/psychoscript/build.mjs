import { build } from "esbuild"
import rewritePattern from "regexpu-core"
import { execFileSync } from "node:child_process"
import { fileURLToPath } from "node:url"
import { mkdir, readFile, writeFile } from "node:fs/promises"
import { brotliCompressSync, constants } from "node:zlib"

process.chdir(fileURLToPath(new URL(".", import.meta.url)))
const output = "../../src/MiniRP.Core/Vendor"
await mkdir(output, { recursive: true })
// Javet's compact Android V8 lacks ICU property escapes. Expand the diagnostic
// tokenizer at build time so non-Latin identifiers retain their original meaning.
const portablePatterns = {
    name: "portable-unicode",
    setup(builder) {
        builder.onLoad({ filter: /MiniRP\.Core[\\/]Flows\.js$/ }, async ({ path }) => ({
            contents: await readFile(path, "utf8"), loader: "text"
        }))
        builder.onLoad({ filter: /psychoscript[\\/]dist[\\/]runtime[\\/]execute\.js$/ }, async ({ path }) => {
            const source = await readFile(path, "utf8")
            const pattern = /[\p{Alphabetic}$_][\p{Alphabetic}\p{N}$_]*/uy
            const ranges = rewritePattern(pattern.source, pattern.flags, { unicodePropertyEscapes: "transform" })
            return { contents: source.replace(pattern.source, () => ranges), loader: "js" }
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
