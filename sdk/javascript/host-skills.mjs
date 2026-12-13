import { readFileSync, writeFileSync } from "node:fs"
import ts from "typescript"

const groups = {
    skills: ["Discover and open Skills available to the calling plugin."],
    storage: ["Locate private and session storage containers."],
    containerFS: ["Manage files and open scoped Asset handles."],
    assets: ["Stream granted resources and manage explicit access rights."],
    library: ["Open a SQLite Library and use its transactional object stores."],
    workspace: ["Run commands in the active Linux workspace.", "workspace.execute"],
    media: ["Process and inspect media using host FFmpeg and ffprobe."],
    network: ["Transfer data using host cURL and declared HTTP origins.", "http"],
    text: ["Encode, decode and read text."],
    pdf: ["Inspect, render and create PDF pages."],
    hooks: ["Emit local state and consume authorized service streams."],
    actions: ["Create RPC stubs for exported Skill services and publish results."],
    attachments: ["Read attachments supplied to this invocation."],
    picker: ["Ask the user to choose files or media.", "picker"],
    secrets: ["Use credentials without receiving their plaintext.", "secrets"],
    harness: ["Interact with the current session under its declared permissions.", "harness.read", "harness.write", "model"]
}
const file = name => new URL(name, import.meta.url)
const sdk = ts.createSourceFile("index.d.ts", readFileSync(file("index.d.ts"), "utf8").replaceAll("\r\n", "\n"), ts.ScriptTarget.Latest, true)
const api = name => sdk.statements.find(item => ts.isInterfaceDeclaration(item) && item.name.text === name)
// Include transitive SDK declarations so readers can resolve input and result
// types without opening a second manual. Standard JS types come from the runtime.
const types = new Map(sdk.statements
    .filter(node => ts.isInterfaceDeclaration(node) || ts.isTypeAliasDeclaration(node))
    .map(node => [node.name.text, node]))
function collectTypes(node, references) {
    if (ts.isTypeReferenceNode(node) || ts.isExpressionWithTypeArguments(node)) {
        const name = (node.typeName ?? node.expression).getText(sdk)
        const declaration = types.get(name)
        if (declaration && name !== "MiniRPApi" && !Object.hasOwn(references, name)) {
            references[name] = declaration.getText(sdk)
            collectTypes(declaration, references)
        }
    }
    ts.forEachChild(node, child => collectTypes(child, references))
}

const catalog = {}
for (const group of api("MiniRPApi").members) {
    const name = group.name.text
    if (name === "environment") continue
    if (!Object.hasOwn(groups, name)) throw new Error("Missing Skill declaration for " + name)
    const [description, ...permissions] = groups[name]
    const methods = {}
    const references = {}
    for (const method of group.type.members ?? api(group.type.typeName.text).members) {
        collectTypes(method, references)
        const id = method.name.text
        const entry = methods[id] ??= { name: id, signature: "", description: method.jsDoc?.[0]?.comment ?? "" }
        if (!entry.description.trim()) throw new Error("Missing method documentation for " + name + "." + id)
        if (entry.signature) entry.signature += "\n"
        entry.signature += method.getText(sdk).replace(/\s+/g, " ")
    }
    catalog[name] = { name, description, permissions, methods, types: references }
}
if (Object.keys(groups).length !== Object.keys(catalog).length) throw new Error("Stale host Skill declaration")
// Lifecycle callbacks are exported by the hooks Skill. The same declarations
// drive subscription validation, delivery and the generated reference Library.
const lifecycle = {
    "app.ready": "The host is ready.",
    "plugin.enabled": "This plugin became active.",
    "plugin.command": "The user invoked this plugin's command.",
    "chat.loaded": "A chat was loaded.",
    "chat.changed": "The active chat changed.",
    "chat.title": "The chat title changed.",
    "room.loaded": "A room was loaded.",
    "room.title": "The room title changed.",
    "preset.created": "A preset was created.",
    "preset.changed": "The preset configuration changed.",
    "library.changed": "A Library changed.",
    "message.user": "A user message was added.",
    "message.system": "A system message was added.",
    "message.completed": "An assistant message completed.",
    "turn.started": "An Agent turn started.",
    "turn.delta": "An Agent produced a streaming update.",
    "turn.finished": "An Agent turn finished.",
    "turn.cancelled": "An Agent turn was cancelled.",
    "tool.started": "An Agent started a call.",
    "tool.finished": "An Agent finished a call.",
    "context.compacted": "The session compacted its context.",
    "world.changed": "World state changed.",
    "attachment.process": "Process a supplied attachment.",
    "attachment.thumbnail": "Provide a thumbnail for a supplied attachment.",
    "skill.activated": "An Agent activated a Skill.",
    "settings.changed": "A plugin setting changed."
}
catalog.hooks.events = Object.entries(lifecycle).map(([event, description]) => {
    const id = event.replaceAll(".", "-")
    return { event, name: "event:" + id, kind: "event", url: "minirp://hooks/minirp.app/" + id, description }
})
const output = JSON.stringify(catalog, null, 2) + "\n"
const destination = file("host-skills.json")
if (process.argv.includes("--check")) {
    if (readFileSync(destination, "utf8").replaceAll("\r\n", "\n") !== output) throw new Error("Run node sdk/javascript/host-skills.mjs")
} else writeFileSync(destination, output)
