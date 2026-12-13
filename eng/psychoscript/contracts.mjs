import { parse } from "@babel/parser"

const invalid = message => { throw new TypeError(message) }
const reserved = new Set(["__proto__", "prototype", "constructor", "then"])
function name(member) {
    const id = member.key?.name
    if (!id || member.computed || reserved.has(id)) invalid("Expected a plain RPC member name")
    return id
}

export function contract(source, id) {
    const ast = parse(source, { sourceType: "module", plugins: ["typescript"] })
    const interfaces = new Map()
    for (const statement of ast.program.body) {
        const node = statement.type === "ExportNamedDeclaration" ? statement.declaration : statement
        if (node?.type !== "TSInterfaceDeclaration") continue
        if (interfaces.has(node.id.name)) invalid("Interface merging is unsupported")
        interfaces.set(node.id.name, node)
    }
    function resolve(typeName) {
        const node = interfaces.get(typeName)
        if (!node || node.extends?.length || node.typeParameters) invalid("Expected a local, non-generic interface: " + typeName)
        return node.body.body
    }

    let remaining = 1024
    function schema(type, depth = 0) {
        if (--remaining < 0 || depth > 12) invalid("Recursive or oversized RPC contract")
        const nested = child => schema(child, depth + 1)
        switch (type?.type) {
            case "TSStringKeyword": return { type: "string" }
            case "TSBooleanKeyword": return { type: "boolean" }
            case "TSNumberKeyword": return { type: "number" }
            case "TSNullKeyword": return { type: "null" }
            case "TSArrayType": return { type: "array", items: nested(type.elementType) }
            case "TSTypeReference":
                if (type.typeName.name === "Array" && type.typeParameters?.params.length === 1)
                    return { type: "array", items: nested(type.typeParameters.params[0]) }
                if (type.typeParameters) invalid("Unsupported generic RPC type")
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
    function description(member) {
        const comment = member.leadingComments?.at(-1)
        return comment?.type === "CommentBlock" && comment.value.startsWith("*")
            ? comment.value.replace(/^\s*\*\s?/gm, "").trim() : ""
    }
    for (const method of resolve(id)) {
        const key = method.type === "TSPropertySignature" && method.key?.type === "StringLiteral" && !method.computed
            ? method.key.value : name(method)
        const result = method.typeAnnotation?.typeAnnotation
        if (Object.hasOwn(hooks, key) || Object.hasOwn(methods, key)) invalid("Duplicate service member: " + key)
        if (method.type === "TSPropertySignature") {
            if (!/^[a-z][A-Za-z0-9_-]{0,47}$/.test(key) || reserved.has(key) || !method.readonly || method.optional ||
                result?.type !== "TSTypeReference" || result.typeName.name !== "AsyncIterable" ||
                result.typeParameters?.params.length !== 1) invalid("Expected readonly field: AsyncIterable<T>")
            const type = result.typeParameters.params[0]
            const data = type.type === "TSTypeReference" && type.typeName.name === "AssetChangedEvent" && !type.typeParameters
                ? undefined : schema(type)
            hooks[key] = { data, signature: source.slice(method.start, method.end), description: description(method) }
            continue
        }
        if (method.type !== "TSMethodSignature" || method.kind !== "method" || method.optional ||
            method.typeParameters || method.parameters.length > 1 || method.parameters.some(p => p.type !== "Identifier" || p.optional) ||
            result?.type !== "TSTypeReference" || result.typeName.name !== "Promise" || result.typeParameters?.params.length !== 1)
            invalid("Expected method(args: Object): Promise<Result> or method(): Promise<Result>")
        const parameters = method.parameters.length ? schema(method.parameters[0].typeAnnotation?.typeAnnotation) : object([])
        if (parameters.type !== "object") invalid("RPC arguments must be an object")
        const output = result.typeParameters.params[0]
        const returns = output.type === "TSVoidKeyword" ? { type: "null" } : schema(output)
        methods[key] = { parameters, returns, signature: source.slice(method.start, method.end), description: description(method) }
    }
    if (!Object.keys(methods).length && !Object.keys(hooks).length) invalid("Empty RPC interface")
    return { methods, hooks }
}
