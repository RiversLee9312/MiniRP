import { parse } from "@babel/parser"
import eventTypes from "../../sdk/javascript/skill-event-types.json"

const invalid = message => { throw new TypeError(message) }
const reserved = new Set(["__proto__", "prototype", "constructor", "then", "$minirpBinary"])
const urlTypes = new Map([["AssetURL", "asset"], ["PathURL", "path"], ["ContainerURL", "container"],
    ["SkillURL", "skill"], ["ActionURL", "action"], ["HookURL", "hook"], ["WebURL", "web"]])
const typedUrlKinds = new Set(["asset", "path", "container", "skill", "action", "hook", "web"])

function variants(branches) {
    if (branches.length >= 2 && branches.length <= 32 && branches.every(branch =>
        branch.type === branches[0].type && Object.hasOwn(branch, "const"))) {
        const values = branches.map(branch => branch.const)
        if (new Set(values).size !== values.length) invalid("Duplicate RPC literal")
        return { type: branches[0].type, enum: values }
    }
    if (branches.length < 2 || branches.length > 32 ||
        branches.some(b => b.type !== "object" || b.oneOf || b.format)) invalid("Expected 2 to 32 object variants")
    const tagged = branches[0].required.some(field =>
        branches.every(b => b.required.includes(field) && Object.hasOwn(b.properties[field], "const")) &&
        new Set(branches.map(b => b.properties[field].const)).size === branches.length)
    const exclusive = branches.every(b => b.required.some(field =>
        branches.every(peer => peer === b || !Object.hasOwn(peer.properties, field))))
    if (!tagged && !exclusive) invalid("RPC variants require distinct literal tags or mutually exclusive required fields")
    return { type: "object", oneOf: branches }
}
function camelCase(id) {
    return typeof id === "string" && /^[a-z][a-zA-Z0-9]{0,63}$/.test(id) && !reserved.has(id)
}
function name(member) {
    const id = member.key?.name
    if (member.computed || !camelCase(id)) invalid("Expected a camelCase RPC member name")
    return id
}

export function contract(source, id) {
    const ast = parse(source, { sourceType: "module", plugins: ["typescript"] })
    const interfaces = new Map()
    const aliases = new Map()
    for (const statement of ast.program.body) {
        const node = statement.type === "ExportNamedDeclaration" ? statement.declaration : statement
        if (node?.type !== "TSInterfaceDeclaration" && node?.type !== "TSTypeAliasDeclaration") continue
        if (interfaces.has(node.id.name) || aliases.has(node.id.name)) invalid("Interface merging is unsupported")
        if (node.type === "TSTypeAliasDeclaration") aliases.set(node.id.name, node)
        else interfaces.set(node.id.name, node)
    }
    function resolve(typeName) {
        const node = interfaces.get(typeName)
        if (!node || node.extends?.length || node.typeParameters) invalid("Expected a local, non-generic interface: " + typeName)
        return node.body.body
    }

    let remaining = 1024
    function schema(type, depth = 0, taskResults = false) {
        if (--remaining < 0 || depth > 12) invalid("Recursive or oversized RPC contract")
        const nested = child => schema(child, depth + 1, taskResults)
        switch (type?.type) {
            case "TSStringKeyword": return { type: "string" }
            case "TSBooleanKeyword": return { type: "boolean" }
            case "TSNumberKeyword": return { type: "number" }
            case "TSNullKeyword": return { type: "null" }
            case "TSParenthesizedType": return nested(type.typeAnnotation)
            case "TSUnionType": return variants(type.types.map(nested))
            case "TSLiteralType": {
                const literal = type.literal
                const value = literal.type === "UnaryExpression" && literal.operator === "-" && typeof literal.argument.value === "number"
                    ? -literal.argument.value : literal.value
                if (typeof value !== "string" && typeof value !== "boolean" && !Number.isFinite(value))
                    invalid("Expected a string, boolean or finite numeric literal")
                return { type: typeof value, const: value }
            }
            case "TSArrayType": return { type: "array", items: nested(type.elementType) }
            case "TSTypeReference":
                if (taskResults && ["Task", "ValueTask"].includes(type.typeName.name))
                    return taskSchema(type, depth)
                if (type.typeName.name === "TypedURL" && type.typeParameters?.params.length === 1) {
                    const kind = type.typeParameters.params[0].literal?.value
                    if (!typedUrlKinds.has(kind)) invalid("Expected one URL discriminator")
                    return { type: "object", format: "typed-url", kind }
                }
                if (type.typeName.name === "Array" && type.typeParameters?.params.length === 1)
                    return { type: "array", items: nested(type.typeParameters.params[0]) }
                if (type.typeParameters) invalid("Unsupported generic RPC type")
                if (Object.hasOwn(eventTypes, type.typeName.name)) return JSON.parse(JSON.stringify(eventTypes[type.typeName.name]))
                if (["Blob", "ArrayBuffer", "Uint8Array"].includes(type.typeName.name))
                    return { type: "object", format: { Blob: "blob", ArrayBuffer: "buffer", Uint8Array: "bytes" }[type.typeName.name] }
                if (aliases.has(type.typeName.name)) {
                    const alias = aliases.get(type.typeName.name)
                    if (alias.typeParameters) invalid("Unsupported generic RPC alias")
                    return nested(alias.typeAnnotation)
                }
                if (urlTypes.has(type.typeName.name) && !interfaces.has(type.typeName.name))
                    return { type: "object", format: "typed-url", kind: urlTypes.get(type.typeName.name) }
                return object(resolve(type.typeName.name), nested)
            case "TSTypeLiteral": return object(type.members, nested)
            default: invalid("Use JSON primitives, arrays and local data interfaces in RPC contracts")
        }
    }
    function object(members, nested) {
        const properties = Object.create(null)
        const required = []
        for (const field of members) {
            if (field.type !== "TSPropertySignature") invalid("Expected a data field")
            const key = name(field)
            if (Object.hasOwn(properties, key)) invalid("Duplicate field: " + key)
            properties[key] = nested(field.typeAnnotation?.typeAnnotation)
            if (!field.optional) required.push(key)
        }
        return { type: "object", properties, required, additionalProperties: false }
    }

    const methods = Object.create(null)
    const hooks = Object.create(null)
    const cancelParameters = { type: "object", properties: {}, required: [], additionalProperties: false }
    const cancelReturns = {
        type: "object",
        properties: { requested: { type: "boolean" } },
        required: ["requested"],
        additionalProperties: false
    }
    function controller(type, depth) {
        let members
        if (type?.type === "TSTypeLiteral") {
            members = type.members
        } else if (type?.type === "TSTypeReference" && !type.typeParameters) {
            if (type.typeName.name === "TaskController" && !interfaces.has("TaskController"))
                return { cancel: { parameters: cancelParameters, returns: cancelReturns } }
            const node = interfaces.get(type.typeName.name)
            if (!node || node.typeParameters) invalid("Expected a local, non-generic Task controller interface")
            if (node.extends?.some(extension => extension.expression?.name !== "TaskController"))
                invalid("Unsupported Task controller inheritance")
            members = node.body.body
        } else invalid("Expected a declared Task controller interface or type literal")
        const result = { cancel: { parameters: cancelParameters, returns: cancelReturns } }
        const names = new Set()
        for (const member of members) {
            if (member.type !== "TSMethodSignature" || member.kind !== "method" || member.optional ||
                member.typeParameters || member.parameters.length > 1 ||
                member.parameters.some(parameter => parameter.type !== "Identifier" || parameter.optional))
                invalid("Expected a Task controller method with optional object arguments")
            const key = name(member)
            if (key.length > 48 || ["hooks", "activate", "activateSkill", "watch", "readHistory"].includes(key) || names.has(key))
                invalid("Invalid or duplicate Task controller method: " + key)
            names.add(key)
            if (member.parameters.some(parameter => !camelCase(parameter.name))) invalid("Expected a camelCase RPC parameter name")
            const answer = member.typeAnnotation?.typeAnnotation
            if (answer?.type !== "TSTypeReference" || answer.typeName.name !== "Promise" ||
                answer.typeParameters?.params.length !== 1)
                invalid("Task controller methods must return Promise<Result>")
            const returned = answer.typeParameters.params[0]
            const returns = returned.type === "TSVoidKeyword" ? { type: "null" } : schema(returned, depth + 2)
            if (key === "cancel") {
                if (member.parameters.length || JSON.stringify(returns) !== JSON.stringify(cancelReturns))
                    invalid("Task cancel must return Promise<{requested: boolean}> and take no arguments")
                continue
            }
            const parameters = member.parameters.length
                ? schema(member.parameters[0].typeAnnotation?.typeAnnotation, depth + 2)
                : cancelParameters
            if (parameters.type !== "object" || parameters.format) invalid("Task controller arguments must be an object")
            result[key] = { parameters, returns }
        }
        if (Object.keys(result).length > 64) invalid("A task controller may have at most 64 members")
        return result
    }
    function taskSchema(type, depth) {
        const valueTask = type.typeName.name === "ValueTask"
        const parameters = type.typeParameters?.params ?? []
        const result = { type: "object", format: "action-task", version: 1 }
        if (!valueTask && !parameters.length) return result
        if (parameters.length !== (valueTask ? 2 : 1))
            invalid("Expected Task<Controller> or ValueTask<Controller, State>")
        result.controller = controller(parameters[0], depth)
        if (valueTask) {
            result.valueTask = true
            result.state = schema(parameters[1], depth + 1)
        }
        return result
    }
    function description(member) {
        const comment = member.leadingComments?.at(-1)
        return comment?.type === "CommentBlock" && comment.value.startsWith("*")
            ? comment.value.replace(/^\s*\*\s?/gm, "").trim() : ""
    }
    for (const method of resolve(id)) {
        const key = name(method)
        if (key.length > 48 || key === "hooks" || key === "activate" || key === "activateSkill") invalid("Invalid RPC member name")
        const result = method.typeAnnotation?.typeAnnotation
        if (Object.hasOwn(hooks, key) || Object.hasOwn(methods, key)) invalid("Duplicate service member: " + key)
        if (method.type === "TSPropertySignature") {
            if (!method.readonly || method.optional ||
                result?.type !== "TSTypeReference" || result.typeName.name !== "HookField" ||
                result.typeParameters?.params.length !== 1) invalid("Expected readonly field: HookField<T>")
            if (key.replace(/[A-Z]/g, "-x").length > 48) invalid("Hook URL exceeds the endpoint length limit")
            const type = result.typeParameters.params[0]
            const data = schema(type)
            hooks[key] = { data, signature: source.slice(method.start, method.end), description: description(method) }
            continue
        }
        const stream = result?.typeName?.name === "AsyncIterable" ||
            result?.typeName?.type === "TSQualifiedName" && result.typeName.left.name === "globalThis" &&
            result.typeName.right.name === "AsyncIterable"
        if (method.type !== "TSMethodSignature" || method.kind !== "method" || method.optional ||
            method.typeParameters || method.parameters.length > 1 || method.parameters.some(p => p.type !== "Identifier" || p.optional) ||
            result?.type !== "TSTypeReference" || (!stream && result.typeName.name !== "Promise") ||
            result.typeParameters?.params.length !== 1)
            invalid("Expected an Action returning Promise<Result> or AsyncIterable<Item>")
        if (method.parameters.some(parameter => !camelCase(parameter.name))) invalid("Expected a camelCase RPC parameter name")
        const parameters = method.parameters.length ? schema(method.parameters[0].typeAnnotation?.typeAnnotation) : object([])
        if (parameters.type !== "object" || parameters.format) invalid("RPC arguments must be an object")
        const output = result.typeParameters.params[0]
        const returns = output.type === "TSVoidKeyword" ? { type: "null" } : schema(output, 0, !stream)
        methods[key] = { parameters, returns, signature: source.slice(method.start, method.end), description: description(method),
            ...(stream && {kind: "stream"}) }
    }
    if (!Object.keys(methods).length && !Object.keys(hooks).length) invalid("Empty RPC interface")
    return { methods, hooks }
}
