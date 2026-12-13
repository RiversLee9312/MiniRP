import { transform } from "sucrase"
import { parse } from "acorn"
import { contract } from "./contracts.mjs"

// Both the SDK and in-app publication submit source files as data. Compilation never
// runs the plugin or resolves imports against the author's filesystem.
let response
globalThis.__minirp = {
    start(_run, payload) {
        const { files, module, services = {} } = JSON.parse(payload)
        const contracts = Object.create(null)
        try {
            for (const [id, spec] of Object.entries(services)) {
                if (!Object.hasOwn(files, spec.source)) throw new TypeError("Missing RPC source for " + id)
                contracts[id] = contract(files[spec.source], spec.interface)
            }
        } catch (error) {
            response = JSON.stringify({ done: true, error: error.message })
            return
        }
        const result = Object.create(null)
        for (const [path, source] of Object.entries(files)) {
            try {
                const { code } = transform(source, {
                    transforms: ["typescript"], disableESTransforms: true, preserveDynamicImport: true
                })
                parse(code, { ecmaVersion: "latest", sourceType: module ? "module" : "script" })
                result[path] = code
            } catch (error) {
                response = JSON.stringify({ done: true, error: path + ": " + error.message })
                return
            }
        }
        response = JSON.stringify({ done: true, result, contracts })
    },
    poll() { return response }
}
