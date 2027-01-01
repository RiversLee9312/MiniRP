import type { MiniRPApi } from "../../../sdk/javascript/index.js"
import { format } from "./format.js"

interface Report {
    line: string
}

type Draft = Report | { attachment: Blob }
type Preview = { kind: "text", line: string } | { kind: "file", bytes: number }

globalThis.skills = {
    Reports: {
        async preview({ draft: input }: { draft: Draft }): Promise<Preview> {
            return "attachment" in input
                ? { kind: "file", bytes: input.attachment.size }
                : { kind: "text", line: format(input.line) }
        },
        async report(input: Report, api: MiniRPApi): Promise<Report> {
            const line = format(input.line)
            const container = await api.Storage.getContainerAssetURL("plugin", {})
            const file = await api.ContainerFS.getFile(container, "reports.library", { create: true })
            const asset = await api.ContainerFS.open(file, ["read", "write"])
            try {
                const view = await api.Library.read(asset)
                const version = view.schema().version
                await view.finish()
                const allowed = { status: "allowed" } as const
                await using edit = version === 0
                    ? await api.Library.init(asset, {
                        version: 1,
                        access: { read: allowed, modify: allowed, upgrade: allowed, watch: allowed },
                        tables: { reports: {
                            access: { read: allowed, insert: allowed, update: allowed, remove: allowed,
                                removeAll: allowed, rows: Selector.all() },
                            fields: { line: { type: "string", optional: false, unique: false, constraints: null,
                                access: { read: allowed, insert: allowed, update: allowed } } },
                            indexes: {}
                        } }
                    })
                    : await api.Library.modify(asset)
                await Transform.insert({ line }).apply(edit.tables.reports)
                await edit.finish()
            } finally { await api.ContainerFS.close(asset) }
            return { line }
        }
    }
}
