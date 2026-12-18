import { readFileSync, writeFileSync } from "node:fs"
import ts from "typescript"

const groups = {
    development: ["Manage the active plugin development project."],
    subagents: ["Manage workers for the active editor."],
    research: ["Use the current search and fetch context."],
    assetView: ["Present an authorized resource to an Agent."],
    image: ["Inspect images and render previews."],
    viewer: ["Inspect video and decode media samples."],
    Harness: ["Inspect this execution and its immediate caller."],
    Ripgrep: ["Search and edit text, bytes and authorized files or Library records."],
    skills: ["Discover and open Skills available to the calling plugin."],
    storage: ["Locate private and session storage containers."],
    containerFS: ["Manage files and open scoped Asset handles."],
    assets: ["Stream granted resources and manage explicit access rights."],
    Library: ["Use read for authorized records and transform for edits. Finish the edit scope to commit its changes."],
    workspace: ["Run commands in the active Linux workspace.", "workspace.execute"],
    ffmpeg: ["Convert, trim and combine media with host FFmpeg."],
    ffprobe: ["Inspect media streams, codecs and duration with host ffprobe."],
    curl: ["Transfer data using host cURL and declared HTTP origins.", "http"],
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

// Only the closed object payloads of invocation-scoped host methods cross this
// bridge. AssetBody is a reader capability obtained from the isolate's WeakMap.
function wireType(type) {
    if (ts.isTypeLiteralNode(type)) {
        const properties = {}, required = []
        for (const field of type.members) {
            if (!ts.isPropertySignature(field)) throw new Error("Expected a data field")
            properties[field.name.text] = wireType(field.type)
            if (!field.questionToken) required.push(field.name.text)
        }
        return { type: "object", properties, required, additionalProperties: false }
    }
    if (ts.isLiteralTypeNode(type) && ts.isStringLiteral(type.literal))
        return { type: "string", const: type.literal.text }
    if (ts.isArrayTypeNode(type)) return { type: "array", items: wireType(type.elementType) }
    if (ts.isUnionTypeNode(type)) {
        const choices = type.types.map(wireType)
        if (choices.every(item => item.required)) return { oneOf: choices }
        if (choices.every(item => Object.keys(item).length === 1 && item.type)) return { type: choices.map(item => item.type) }
    }
    if (ts.isTypeReferenceNode(type)) {
        const alias = sdk.statements.find(item => ts.isTypeAliasDeclaration(item) && item.name.text === type.typeName.text)
        if (alias && ts.isTypeLiteralNode(alias.type) && alias.type.members.every(ts.isPropertySignature)) return wireType(alias.type)
    }
    switch (type.getText(sdk)) {
        case "AssetURL": return { type: "object", format: "typed-url", kind: "asset" }
        case "WebURL": return { type: "object", format: "typed-url", kind: "web" }
        case "HookURL": return { type: "object", format: "typed-url", kind: "hook" }
        case "ActionURL": return { type: "object", format: "typed-url", kind: "action" }
        case "SkillURL": return { type: "object", format: "typed-url", kind: "skill" }
        case "PathURL": return { type: "object", format: "typed-url", kind: "path" }
        case "ContainerURL": return { type: "object", format: "typed-url", kind: "container" }
        case "AssetBody": return { type: "string" }
        case "JsonObject": return { type: "object" }
        case "Json": return {}
        case "string": case "number": case "boolean": case "null": return { type: type.getText(sdk) }
        default: throw new Error("Unsupported host wire type " + type.getText(sdk))
    }
}

const handlers = [], routes = [], harnessActions = []
const catalog = {}
const lifecycleFields = new Set()
const protectedSkills = api("ProtectedHostSkills").members
for (const group of [...api("MiniRPApi").members, ...protectedSkills]) {
    const symbol = group.name.text
    if (symbol === "environment") continue
    const name = symbol === "Sessions" ? "harness" : Object.hasOwn(groups, symbol) ? symbol :
        Object.hasOwn(groups, symbol.toLowerCase()) ? symbol.toLowerCase() : symbol[0].toLowerCase() + symbol.slice(1)
    if (!Object.hasOwn(groups, name)) throw new Error("Missing Skill declaration for " + name)
    const [description, ...permissions] = groups[name]
    const agentSkill = ts.getJSDocTags(group).find(tag => tag.tagName.text === "agentSkill")?.comment
    const harness = ts.getJSDocTags(group).some(tag => tag.tagName.text === "harnessActions")
    if (harness && !agentSkill) throw new Error("Harness actions require a protected Agent Skill")
    if (agentSkill && !protectedSkills.includes(group)) throw new Error("Agent-bound methods must be protected")
    const methods = {}
    const references = {}
    for (const method of group.type.members ?? api(group.type.typeName.text).members) {
        collectTypes(method, references)
        const id = method.name.text
        if (name === "hooks" && ts.isPropertySignature(method) && method.type.typeName?.text === "HookField") {
            if (!method.modifiers?.some(modifier => modifier.kind === ts.SyntaxKind.ReadonlyKeyword) || lifecycleFields.has(id))
                throw new Error("Invalid lifecycle Hook field " + id)
            lifecycleFields.add(id)
            continue
        }
        const entry = methods[id] ??= { name: id, signature: "", description: method.jsDoc?.[0]?.comment ?? "" }
        const permission = ts.getJSDocTags(method).find(tag => tag.tagName.text === "permission")?.comment?.trim()
        if (permissions.length > 1 && !permissions.includes(permission) ||
            permission && !Object.values(groups).some(([, ...values]) => values.includes(permission)))
            throw new Error("Missing or invalid permission for " + name + "." + id)
        if (entry.signature && entry.permission !== permission)
            throw new Error("Inconsistent overload permissions for " + name + "." + id)
        if (permission) entry.permission = permission
        if (!entry.description.trim()) throw new Error("Missing method documentation for " + name + "." + id)
        if (agentSkill) {
            if (entry.signature || method.parameters.length > 1 || method.type.typeName.text !== "Promise")
                throw new Error("Expected one asynchronous host action per name")
            entry.parameters = method.parameters.length ? wireType(method.parameters[0].type) : wireType(ts.factory.createTypeLiteralNode([]))
            entry.returns = wireType(method.type.typeArguments[0])
            const handler = symbol + id[0].toUpperCase() + id.slice(1)
            routes.push('        internal const string ' + handler + ' = "' + name + '.' + id + '";')
            if (harness) harnessActions.push('            [HostRoute.' + handler + '] = "' + agentSkill + '",')
            else handlers.push('            [HostRoute.' + handler + '] = static (host, args, ct) => host.' + handler + '(args, ct),')
        }
        if (ts.isMethodSignature(method)) {
            const overloads = entry.overloads ??= []
            const returnType = ts.isTypeReferenceNode(method.type) ? method.type.typeName.getText(sdk) : null
            const streaming = ["AsyncIterable", "globalThis.AsyncIterable", "StateFlow", "SharedFlow"].includes(returnType)
            if (entry.signature && (entry.kind === "stream") !== streaming)
                throw new Error("Inconsistent overload return shape for " + name + "." + id)
            if (streaming) entry.kind = "stream"
            const output = returnType === "Promise" || streaming
                ? method.type.typeArguments?.[0] ?? method.type : method.type
            overloads.push({
                args: method.parameters.map(parameter => ({
                    name: parameter.name.getText(sdk),
                    type: parameter.type.getText(sdk),
                    ...(parameter.questionToken && { optional: true }),
                    ...(parameter.dotDotDotToken && { rest: true })
                })),
                result: output.getText(sdk)
            })
        } else entry.property = true
        if (entry.signature) entry.signature += "\n"
        entry.signature += method.getText(sdk).replace(/\s+/g, " ")
    }
    catalog[name] = { name: symbol, description, permissions, agentSkill,
        visibility: protectedSkills.includes(group) ? "protected" : "public", methods, types: references }
}
// Multi-step transports share the public action's visibility and permissions.
// Resolve these names during contract generation, never by prefix at dispatch.
const transports = {
    "storage.getContainer": ["storage.plugin", "storage.workspace"],
    "storage.getLibrary": ["storage.sessions", "storage.state"],
    "actions.stub": ["actions.call", "actions.streamNext", "actions.streamClose"],
    "assets.open": ["assets.pull", "assets.close"],
    "assets.write": ["assets.writeStart", "assets.writeChunk", "assets.writeCommit", "assets.writeAbort"],
    "containerFS.getFile": ["containerFS.file"],
    "containerFS.getDirectory": ["containerFS.directory"],
    "containerFS.entries": ["containerFS.list"],
    "image.metadata": ["codecs.image_metadata"],
    "image.preview": ["codecs.image_preview"],
    "viewer.videoMetadata": ["codecs.video_metadata"],
    "viewer.decodeFrame": ["codecs.video_frame"],
    "viewer.decodeAudio": ["codecs.audio_clip"],
    "pdf.metadata": ["codecs.pdf_metadata"],
    "pdf.renderPage": ["codecs.pdf_page"],
    "pdf.createPage": ["codecs.pdf_create_page"],
    "Library.embed": ["library.embed"],
    "Library.transform": ["upgrade", "createStore", "deleteStore", "createIndex", "deleteIndex", "put", "add", "delete", "clear"]
        .map(id => "library." + id),
    "Library.read": ["open", "close", "begin", "commit", "abort", "get", "scan", "count", "nearest"]
        .map(id => "library." + id)
}
const operations = new Map()
for (const [key, skill] of Object.entries(catalog)) {
    for (const method of Object.keys(skill.methods)) operations.set(key + "." + method, [key, method])
}
for (const [target, names] of Object.entries(transports)) {
    if (!operations.has(target)) throw new Error("Unknown host method " + target)
    for (const name of names) {
        if (operations.has(name)) throw new Error("Ambiguous host operation " + name)
        operations.set(name, operations.get(target))
    }
}
catalog.secrets.requiredPermissions = ["http"]
catalog.assets.methods.watch.kind = "stream"
catalog.assets.methods.watch.source = "registered"
catalog.Library.methods.watch.kind = "stream"
catalog.Library.methods.watch.source = "registered"
catalog.harness.methods.watchCommand.source = "registered"
if (Object.keys(groups).length !== Object.keys(catalog).length) throw new Error("Stale host Skill declaration")
// Lifecycle Hooks retain their signed addresses. The same declarations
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
    "skill.activated": "An Agent activated a Skill.",
    "settings.changed": "A plugin setting changed."
}
catalog.hooks.events = Object.entries(lifecycle).map(([event, description]) => {
    const id = event.replaceAll(".", "-")
    const field = "on" + event.split(".").map(part => part[0].toUpperCase() + part.slice(1)).join("")
    if (!lifecycleFields.delete(field)) throw new Error("Missing SDK lifecycle Hook field " + field)
    return { event, name: "event:" + field, kind: "event", url: "minirp://hooks/minirp.app/" + id, description }
})
if (lifecycleFields.size) throw new Error("Unknown SDK lifecycle Hook fields")
const output = JSON.stringify(catalog, null, 2) + "\n"
function emit(path, content) {
    const destination = file(path)
    if (process.argv.includes("--check")) {
        if (readFileSync(destination, "utf8").replaceAll("\r\n", "\n") !== content)
            throw new Error("Run node sdk/javascript/host-skills.mjs")
    } else writeFileSync(destination, content)
}
emit("host-skills.json", output)
emit("../../src/MiniRP.Core/PluginRuntime.HostActions.g.cs", `// <auto-generated by sdk/javascript/host-skills.mjs />
#nullable enable
using System.Text.Json.Nodes;

namespace MiniRP.Core;

internal sealed partial class PluginRuntime
{
    internal static class HostRoute
    {
${routes.join("\n")}
    }

    private static readonly IReadOnlyDictionary<string, (string Skill, string Method)> HostOperations =
        new Dictionary<string, (string, string)>(StringComparer.Ordinal)
        {
${Array.from(operations, ([op, [key, method]]) => '            { "' + op + '", ("' + key + '", "' + method + '") },').join("\n")}
        };

    internal static readonly IReadOnlyDictionary<string, string> HarnessActions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
${harnessActions.join("\n")}
        };

    private delegate Task<JsonNode?> HostHandler(HostActions host, JsonObject args, CancellationToken ct);
    private static readonly IReadOnlyDictionary<string, HostHandler> HostHandlers =
        new Dictionary<string, HostHandler>(StringComparer.Ordinal)
        {
${handlers.join("\n")}
        };
}
`)
