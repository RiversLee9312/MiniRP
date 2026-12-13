import type { MiniRPApi } from "../../../sdk/javascript/index.js"
import { format } from "./format.js"

interface Report {
    line: string
}

export interface Reports {
    /** Store a formatted line in the private reports Library and return the saved line. */
    report(input: Report): Promise<Report>
}

globalThis.services = {
    reports: {
        async report(input: Report, api: MiniRPApi): Promise<Report> {
            const line = format(input.line)
            const container = await api.storage.plugin()
            const file = await api.containerFS.getFile(container, "reports.library", { create: true })
            const asset = await api.containerFS.open(file, ["read", "write"])
            try {
                const db = await api.library.open(asset, {
                    version: 1,
                    async upgrade(tx) { await tx.createObjectStore("reports", { autoIncrement: true }) }
                })
                try {
                    await db.transaction("reports", "readwrite", async tx => tx.objectStore("reports").add({ line }))
                } finally { await db.close() }
            } finally { await api.containerFS.close(asset) }
            return { line }
        }
    }
}
