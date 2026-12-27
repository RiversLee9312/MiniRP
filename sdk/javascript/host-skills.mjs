import { readFileSync, writeFileSync } from "node:fs"
import ts from "typescript"

const groups = {
    development: ["Manage the active plugin development project."],
    subagents: ["Manage workers for the active editor."],
    search: ["Use the current search and fetch context."],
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
        const name = (node.typeName ?? node.expression).getText()
        const declaration = types.get(name)
        if (declaration && name !== "MiniRPApi" && !Object.hasOwn(references, name)) {
            references[name] = declaration.getText()
            collectTypes(declaration, references)
        }
    }
    ts.forEachChild(node, child => collectTypes(child, references))
}

function emptyObjectSchema() {
    return { type: "object", properties: {}, required: [], additionalProperties: false }
}
function taskControllerSchema(type) {
    if (!type || !ts.isTypeReferenceNode(type)) throw new Error("Missing task controller type")
    const declaration = api(type.typeName.getText(sdk))
    if (!declaration) throw new Error("Unsupported task controller type " + type.getText(sdk))
    const controller = {
        cancel: {
            parameters: emptyObjectSchema(),
            returns: { type: "object", properties: { requested: { type: "boolean" } },
                required: ["requested"], additionalProperties: false }
        }
    }
    for (const member of declaration.members ?? []) {
        if (!ts.isMethodSignature(member)) continue
        const name = member.name.text
        if (name === "cancel") continue
        if (member.parameters.length !== 1 || !ts.isTypeReferenceNode(member.type) ||
            member.type.typeName.getText(sdk) !== "Promise")
            throw new Error("Unsupported task controller member " + name)
        const result = member.type.typeArguments?.[0]
        controller[name] = {
            parameters: wireType(member.parameters[0].type),
            returns: result ? wireType(result) : { type: "null" }
        }
    }
    return controller
}

// Only the closed object payloads of invocation-scoped host methods cross this
// bridge. AssetBody is a reader capability obtained from the isolate's WeakMap.
function wireType(type) {
    if (ts.isTypeLiteralNode(type) || ts.isInterfaceDeclaration(type)) {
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
        if (choices.every(item => Object.hasOwn(item, "const") && item.type === choices[0].type))
            return { type: choices[0].type, enum: choices.map(item => item.const) }
        if (choices.every(item => item.required)) return { oneOf: choices }
        if (choices.every(item => Object.keys(item).length === 1 && item.type)) return { type: choices.map(item => item.type) }
    }
    if (ts.isTypeReferenceNode(type)) {
        const reference = type.typeName.getText(sdk)
        if (reference === "AssetBody") return { type: "string" }
        if (reference === "Task" || reference === "ValueTask") {
            const valueTask = reference === "ValueTask"
            if (!type.typeArguments?.length || valueTask && type.typeArguments.length !== 2)
                throw new Error("Missing task type arguments")
            const schema = { type: "object", format: "action-task", version: 1 }
            if (valueTask) {
                schema.valueTask = true
                schema.state = wireType(type.typeArguments[1])
            }
            schema.controller = taskControllerSchema(type.typeArguments[0])
            return schema
        }
        if (reference === "StateFlow" || reference === "SharedFlow") {
            if (!type.typeArguments?.[0]) throw new Error("Missing Flow item type")
            return { type: "object", format: "action-flow",
                flow: reference === "StateFlow" ? "state" : "shared", item: wireType(type.typeArguments[0]) }
        }
        if (type.typeName.getText(sdk) === "Readonly") return wireType(type.typeArguments[0])
        const declaration = api(type.typeName.getText(sdk))
        if (declaration) return wireType(declaration)
        const alias = sdk.statements.find(item => ts.isTypeAliasDeclaration(item) && item.name.text === type.typeName.text)
        if (alias && ts.isTypeLiteralNode(alias.type) && alias.type.members.every(ts.isPropertySignature)) return wireType(alias.type)
        if (type.typeName.getText(sdk) === "Array") return { type: "array", items: wireType(type.typeArguments[0]) }
    }
    switch (type.getText(sdk)) {
        case "AssetURL": return { type: "object", format: "typed-url", kind: "asset" }
        case "WebURL": return { type: "object", format: "typed-url", kind: "web" }
        case "HookURL": return { type: "object", format: "typed-url", kind: "hook" }
        case "HookUrl": case "EventUrl": return { type: "object", format: "typed-url", kind: "hook" }
        case "ActionURL": return { type: "object", format: "typed-url", kind: "action" }
        case "SkillURL": return { type: "object", format: "typed-url", kind: "skill" }
        case "PathURL": return { type: "object", format: "typed-url", kind: "path" }
        case "ContainerURL": return { type: "object", format: "typed-url", kind: "container" }
        case "AssetBody": return { type: "string" }
        case "JsonObject": return { type: "object" }
        case "Json": return {}
        case "UUID": return { type: "string" }
        case "string": case "number": case "boolean": case "null": return { type: type.getText(sdk) }
        default: throw new Error("Unsupported host wire type " + type.getText(sdk))
    }
}

const handlers = [], routes = [], harnessActions = []
const catalog = {}
const lifecycleFields = new Map()
function addMember(method, entry, context) {
    const references = {}
    collectTypes(method, references)
    entry.typeNames = [...new Set([...(entry.typeNames ?? []), ...Object.keys(references)])].sort()
    if (ts.isMethodSignature(method)) {
        const overloads = entry.overloads ??= []
        const returnType = ts.isTypeReferenceNode(method.type) ? method.type.typeName.getText(sdk) : null
        const streaming = ["AsyncIterable", "globalThis.AsyncIterable", "StateFlow", "SharedFlow"].includes(returnType)
        const kind = streaming ? "stream" : returnType === "Promise" ? "promise" : "sync"
        const flow = returnType === "StateFlow" ? "state" : returnType === "SharedFlow" ? "shared" : undefined
        const resultType = returnType === "Promise" && ts.isTypeReferenceNode(method.type.typeArguments?.[0])
            ? method.type.typeArguments[0].typeName?.getText(sdk) : undefined
        const resultFlow = resultType === "StateFlow" ? "state" : resultType === "SharedFlow" ? "shared" : undefined
        if (entry.signature && (entry.kind !== kind || entry.flow !== flow || entry.resultFlow !== resultFlow))
            throw new Error("Inconsistent overload return shape for " + context)
        entry.kind = kind
        if (flow) entry.flow = flow
        if (resultFlow) entry.resultFlow = resultFlow
        const output = returnType === "Promise" || streaming ? method.type.typeArguments?.[0] ?? method.type : method.type
        overloads.push({
            args: method.parameters.map(parameter => ({
                name: parameter.name.getText(sdk), type: parameter.type.getText(sdk),
                ...(parameter.questionToken && { optional: true }), ...(parameter.dotDotDotToken && { rest: true })
            })), result: output.getText(sdk)
        })
    } else entry.property = true
    if (entry.signature) entry.signature += "\n"
    entry.signature += method.getText(sdk).replace(/\s+/g, " ").replace(/^(\w+)\?\(/, "$1(")
}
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
    const nativeContract = ts.getJSDocTags(group).some(tag => tag.tagName.text === "nativeContract")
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
            lifecycleFields.set(id, { data: wireType(method.type.typeArguments[0]), description: method.jsDoc?.[0]?.comment ?? "" })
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
        addMember(method, entry, name + "." + id)
        if (nativeContract) {
            if (method.parameters.length !== 1 || !method.type.typeArguments?.length) throw new Error("Invalid native contract " + name + "." + id)
            entry.parameters = wireType(method.parameters[0].type)
            entry.returns = wireType(method.type.typeArguments[0])
        }
    }
    catalog[name] = { name: symbol, description, permissions, agentSkill, ...(nativeContract && {nativeContract: true}),
        visibility: protectedSkills.includes(group) ? "protected" : "public", methods, types: references }
}
// Multi-step transports share the public action's visibility and permissions.
// Resolve these names during contract generation, never by prefix at dispatch.
const transports = {
    "storage.getContainer": ["storage.plugin", "storage.workspace"],
    "storage.getLibrary": ["storage.sessions", "storage.state"],
    "actions.stub": ["actions.call", "actions.streamNext", "actions.streamClose"],
    "assets.openRead": ["assets.pull", "assets.close"],
    "assets.openWrite": ["assets.writeStart", "assets.writeChunk", "assets.writeCommit", "assets.writeAbort"],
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
catalog.hooks.events = [...lifecycleFields].map(([field, {data, description}]) => {
    if (!/^on[A-Z][a-z]+(?:[A-Z][a-z]+)+$/.test(field) || !description.trim())
        throw new Error("Invalid lifecycle Hook " + field)
    const event = field.slice(2).replace(/([a-z])([A-Z])/g, "$1.$2").toLowerCase()
    const id = event.replaceAll(".", "-")
    return { event, name: "event:" + field, kind: "event", url: "minirp://hooks/minirp.app/" + id, description, data }
})
const output = JSON.stringify(catalog, null, 2) + "\n"
function emit(path, content) {
    const destination = file(path)
    if (process.argv.includes("--check")) {
        if (readFileSync(destination, "utf8").replaceAll("\r\n", "\n") !== content)
            throw new Error("Run node sdk/javascript/host-skills.mjs")
    } else writeFileSync(destination, content)
}
emit("host-skills.json", output)
emit("skill-event-types.json", JSON.stringify({ AssetChangedEvent: wireType(api("AssetChangedEvent")) }, null, 2) + "\n")
// Agent-specific client member signatures are declared in the SDK projection.
// Shared members use the host declaration; an override is emitted only where
// the actual Agent capability differs, including its argument and result types.
const agentCatalog = {}
for (const group of api("AgentClientContracts").members) {
    const symbol = group.name.text
    const methods = {}, references = {}
    for (const method of api(group.type.typeName.text).members) {
        collectTypes(method, references)
        const name = method.name.text
        const entry = methods[name] ??= { name, signature: "", description: method.jsDoc?.[0]?.comment ?? "" }
        if (!entry.description.trim()) throw new Error("Missing Agent member description: " + symbol + "." + name)
        addMember(method, entry, symbol + "." + name)
    }
    agentCatalog[symbol] = { methods, types: references }
}
const localReplace = agentCatalog.CheckpointRipgrep.methods.replace.overloads
const allReplace = catalog.Ripgrep.methods.replace.overloads
if (localReplace.length !== 2 || localReplace.some(overload => !allReplace.some(original => JSON.stringify(original) === JSON.stringify(overload))))
    throw new Error("Checkpoint Ripgrep must use the registered local replacement overloads")
emit("agent-client-skills.json", JSON.stringify(agentCatalog, null, 2) + "\n")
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
