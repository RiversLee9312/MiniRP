import type { MiniRPApi } from "../../../sdk/javascript/index.js"
import { format } from "./format.js"

interface Report {
    line: string
}

type Draft = Report | { attachment: Blob }
type Preview = { kind: "text", line: string } | { kind: "file", bytes: number }

export interface Reports {
    /** Preview one line or a binary attachment without storing it. */
    preview(input: Draft): Promise<Preview>

    /** Store a formatted line in the private reports Library and return the saved line. */
    report(input: Report): Promise<Report>
}

globalThis.services = {
    reports: {
        async preview(input: Draft): Promise<Preview> {
            return "attachment" in input
                ? { kind: "file", bytes: input.attachment.size }
                : { kind: "text", line: format(input.line) }
        },
        async report(input: Report, api: MiniRPApi): Promise<Report> {
            const line = format(input.line)
            const container = await api.Storage.getContainer("plugin")
            const file = await api.ContainerFS.getFile(container, "reports.library", { create: true })
            const asset = await api.ContainerFS.open(file, ["read", "write"])
            try {
                const db = await api.Library.openDB(asset, 1, {
                    async upgrade(tx) { await tx.createObjectStore("reports", { autoIncrement: true }) }
                })
                try {
                    const tx = db.transaction("reports", "readwrite")
                    await tx.objectStore("reports").add({ line })
                    await tx.done
                } finally { await db.close() }
            } finally { await api.ContainerFS.close(asset) }
            return { line }
        }
    }
}
