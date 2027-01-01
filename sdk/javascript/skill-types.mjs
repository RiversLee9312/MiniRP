import ts from "typescript"

// Each SDK declaration has one owner, even if the declaration is only used in
// authoring tools. Assign new declarations here when adding a type to declarations/.
const owners = {
    CodeMode: [
        "Json", "JsonObject", "URLType", "TypedURL", "WebURL", "PluginUrlScheme", "UUID",
        "Selector", "SelectorPlan", "SelectorStage", "Transform", "TransformStep", "Selection", "ExpressionNode", "Expression", "ProjectedItem", "Template", "IItem", "IMutableItem", "ISelectable", "IMutableSelectable",
        "TaskController", "Task", "TaskHistory", "ValueTask", "TextLineStream",
        "CodeModeFiles", "CodeModeSkillMap", "CodeModeApi", "CheckpointCodeModeApi", "GeneratedAgentSkills",
        "MiniRPApi", "MinichatApi", "Environment", "AgentClientContracts",
        "PluginManifestIdentity", "PluginManifestI18n", "ManifestTextPointer", "RuntimeTranslationCatalog",
        "RuntimeI18n", "I18nArgument", "Translate", "SettingDeclaration", "BackgroundVariants", "RoomLoadingDeclaration",
        "AgentTemplate", "Scope", "ConversationAgent", "SessionAgent", "Page", "StructuredState",
        "NativeCommand", "CommandResult", "ImageViewport", "RenderedImage", "PluginEvent", "StateChangedEvent",
        "ActionEvent", "Handler", "ActionHandler", "LocalHandlerBinding"
    ],
    Skills: [
        "SkillToolPresentationDeclaration", "SkillURL", "HostSkillURL", "Visibility", "PluginCaller", "Callers",
        "SkillAccess", "SkillSummary", "SkillMetadata", "SkillGuideEntry", "SkillExample", "SkillEnvironment",
        "SkillTypeId", "SkillTypeParameter", "SkillArgument", "SkillMethod", "SkillField", "SkillExportedType", "SkillImportedType",
        "SkillAction", "SkillHook", "SkillLibraryRows", "SkillSubscription", "CardDeclaration",
        "AvailableSkill", "ActionInfo", "HookInfo", "SkillInfo", "HostSkillMap", "PluginSkills",
        "CodeModeSkillSummary", "CodeModeSkillInfo", "AgentSkills", "BaseAgentSkill", "AgentSkillURL",
        "VariantKeys", "ActionVariant", "StubResult", "StubMember", "SkillClient"
    ],
    Hooks: ["HookField", "StateSource", "StateSources", "SharedFlow", "StateFlow", "HookURL", "HookUrl", "EventUrl"],
    Assets: [
        "AssetURL", "WorkspaceAssetURL", "AssetToolResult", "AssetChange", "AssetChangedEvent", "AssetBody",
        "AssetWriter", "AssetBytes", "AssetMetadata", "AssetRight", "AssetRequest", "AssetHandler",
        "PluginAssetDeclaration", "AgentAssetIO"
    ],
    Attachments: ["SelectedFile", "AttachmentEvent", "AttachmentHandler"],
    Storage: ["ContainerURL", "FixedAgentLibraryKind", "ContextAgentLibraryKind", "CodeModeLibraryKind",
        "PluginOnlyLibraryKind", "AgentContainerKind", "EmptyStorageScope", "ContextLibraryScope",
        "LibraryAvailability", "LibraryDirectory", "ContainerDirectoryEntry", "ChatLibraryScope", "AgentStorage"],
    ContainerFS: ["PathURL", "ContainerFS", "AgentContainerOverrides"],
    Library: [
        "EmbedMedia", "LibraryKey", "LibraryChange",
        "LibraryRead", "LibrarySchema", "LibraryEdit", "LibraryUpgrade", "LibraryAgent",
        "LibraryAccessActor", "LibraryAgentRole", "LibraryAccessScope", "LibraryAccessContext", "LibraryRow",
        "TableAccessContext", "LibraryFieldValue", "FieldAccessContext", "Access", "LibraryAccess", "TableAccess", "FieldAccess",
        "LibraryFieldType", "LibraryFieldSchema", "LibraryIndexSchema", "LibraryTableSchema",
        "MutableAccess", "MutableLibraryAccess", "MutableTableAccess", "MutableFieldAccess", "MutableLibraryIndexSchema",
        "MutableLibraryFieldSchema", "MutableLibraryTableSchema", "MutableLibrarySchema",
        "PluginLibraryDeclaration", "AgentLibrary"
    ],
    Sessions: ["RoomTarget", "ReadTarget", "ChatTarget", "Message", "Queued", "Accepted", "WorkspaceCommandUpdate"],
    Subagents: ["SubagentController", "SubagentOutput", "SubagentRunUpdate"],
    Workspace: ["ShellInput", "ShellController", "ShellOutput", "ShellResult"],
    Ripgrep: ["RipgrepBytes", "RipgrepRangeEdit", "RipgrepSource", "RipgrepMatch", "RipgrepEdit", "RipgrepReplaceOptions", "Ripgrep", "CheckpointRipgrep"],
    Text: ["TextEncoding", "TextPage"],
    Harness: ["ExecutionInfo"],
    Development: ["ProtectedHostSkills", "PluginCheck"],
    Communications: ["CodeModeCommunications", "InboxFlowSubscription"],
    ChatAgentLifecycle: ["ChatAgentLifecycleRequest"]
}
const text = node => node?.getText()
const comment = node => ts.getTextOfJSDocComment(node.jsDoc?.[0]?.comment)?.trim()
const isStatic = node => !!node.modifiers?.some(m => m.kind === ts.SyntaxKind.StaticKeyword)
const label = name => name.replace(/([a-z])([A-Z])/g, "$1 $2")
// The aggregate interfaces name Skills. Their actual member lists come from
// the authorized per-Skill projection, including changes to an active grant.
const aggregates = new Set(["MiniRPApi", "GeneratedAgentSkills", "ProtectedHostSkills", "CodeModeFiles",
    "CodeModeSkillMap", "CheckpointCodeModeApi", "AgentClientContracts"])
const typeName = /^[A-Z][a-zA-Z0-9]{0,127}$(?![\s\S])/u
const skillName = /^[A-Z][a-zA-Z0-9]{0,47}$(?![\s\S])/u
const fieldName = /^[a-z][a-zA-Z0-9]{0,63}$(?![\s\S])/u

function validateNames(node) {
    if (node.modifiers?.some(m => m.kind === ts.SyntaxKind.PrivateKeyword)) return
    const name = node.name?.text
    if (ts.isInterfaceDeclaration(node) || ts.isClassDeclaration(node) || ts.isTypeAliasDeclaration(node) ||
        ts.isTypeParameterDeclaration(node)) {
        if (!typeName.test(name ?? "")) throw new Error("Expected a PascalCase SDK type name: " + text(node.name))
    }
    if (ts.isPropertySignature(node) || ts.isPropertyDeclaration(node) || ts.isMethodSignature(node) ||
        ts.isMethodDeclaration(node) || ts.isFunctionDeclaration(node) || ts.isParameter(node) ||
        ts.isVariableDeclaration(node)) {
        const skill = ts.isPropertySignature(node) && aggregates.has(node.parent.name?.text) && name !== "environment"
        const iterator = ts.isMethodSignature(node) && text(node.name) === "[Symbol.asyncIterator]"
        if (skill ? !skillName.test(name ?? "") : !iterator &&
            (!fieldName.test(name ?? "") || ["then", "constructor", "prototype"].includes(name)))
            throw new Error("Invalid SDK member or parameter name: " + text(node.name))
    }
    ts.forEachChild(node, validateNames)
}
const pluginTypes = new Set(["MiniRPApi", "MinichatApi", "ProtectedHostSkills", "PluginCheck", "HostSkillMap", "HostSkillURL",
    "AssetRequest", "AttachmentEvent", "SelectedFile",
    "PluginSkills", "AssetHandler", "ActionHandler", "AttachmentHandler", "Handler", "StateSource", "StateSources",
    "PluginOnlyLibraryKind"])
const agentTypes = new Set(["CodeModeFiles", "CodeModeSkillMap", "CodeModeApi", "CheckpointCodeModeApi",
    "GeneratedAgentSkills", "AgentClientContracts", "AgentLibrary", "CheckpointRipgrep", "CodeModeSkillInfo",
    "CodeModeSkillSummary", "AgentStorage", "AgentContainerOverrides", "AgentAssetIO", "AgentSkills",
    "BaseAgentSkill", "AgentSkillURL", "CodeModeCommunications", "InboxFlowSubscription", "ChatAgentLifecycleRequest",
    "CodeModeLibraryKind", "FixedAgentLibraryKind", "ContextAgentLibraryKind", "ContextLibraryScope", "ChatLibraryScope", "AgentContainerKind"])
function availability(name) {
    return pluginTypes.has(name) ? { availableIn: ["plugin"] } :
        agentTypes.has(name) ? { availableIn: ["codemode"] } : {}
}

function visitTypeReferences(node, reference) {
    if (!node) return
    function visit(child) {
        const name = ts.isTypeReferenceNode(child) ? child.typeName :
            ts.isExpressionWithTypeArguments(child) ? child.expression :
            ts.isTypeQueryNode(child) ? child.exprName : undefined
        if (name && ts.isIdentifier(name)) {
            let scope = child
            while (scope && !scope.typeParameters?.some(p => p.name.text === name.text) &&
                !(ts.isMappedTypeNode(scope) && scope.typeParameter.name.text === name.text)) scope = scope.parent
            if (!scope) reference(name)
        }
        ts.forEachChild(child, visit)
    }
    visit(node)
}

function parameters(node, expression) {
    if (!node.typeParameters?.length) return {}
    return { typeParameters: node.typeParameters.map(p => ({
        name: p.name.text, desc: comment(p) || "Type parameter " + p.name.text + ".",
        constraint: expression(p.constraint), default: expression(p.default)
    })) }
}

export function methodDoc(node, expression, typeId) {
    const name = text(node.name) ?? "constructor"
    const tags = ts.getJSDocTags(node)
    const output = text(node.type) ?? node.parent.name.text
    const owner = node.parent.name?.text
    const example = {}
    if (owner) {
        const subject = isStatic(node) ? owner : owner[0].toLowerCase() + owner.slice(1)
        const args = node.parameters.map(p => text(p.name)).join(", ")
        const call = subject + (name.startsWith("[") ? "" : ".") + name + "(" + args + ")"
        const code = name === "constructor" ? "new " + owner + "(" + args + ")" :
            /^(?:globalThis\.)?(AsyncIterable|SharedFlow|StateFlow)</.test(output) ?
                "for await (const item of " + call + ") { console.log(item); break }" :
                (output.startsWith("Promise<") ? "await " : "") + call
        for (const env of availability(owner).availableIn ?? ["codemode", "plugin"]) example[env] = code
    }
    return {
        static: isStatic(node), ...parameters(node, expression),
        arguments: node.parameters.map(p => {
            const arg = text(p.name)
            const tag = tags.find(t => ts.isJSDocParameterTag(t) && text(t.name) === arg)
            return { name: arg, type: expression(p.type), desc: ts.getTextOfJSDocComment(tag?.comment) || label(arg) + ".",
                optional: !!p.questionToken, ...(p.dotDotDotToken && { rest: true }) }
        }),
        result: { type: expression(node.type) ?? typeId(owner),
            desc: ts.getTextOfJSDocComment(tags.find(ts.isJSDocReturnTag)?.comment) || output },
        desc: comment(node) || label(name) + ".", example
    }
}

export function fieldDoc(node, expression) {
    return {
        static: isStatic(node), type: expression(node.type), optional: !!node.questionToken,
        readonly: !!node.modifiers?.some(m => m.kind === ts.SyntaxKind.ReadonlyKeyword),
        desc: comment(node) || label(text(node.name) ?? "Dictionary entry") + "."
    }
}

// Documentation-only Skills have no generated client interface.
function aggregateFieldType(member) {
    if (member.type.kind === ts.SyntaxKind.ObjectKeyword ||
        ts.isTypeLiteralNode(member.type) && !member.type.members.length) return "object"
    const key = member.name.text
    return key === "environment" ? "Environment" : key === "CheckpointRipgrep" ? "Ripgrep" : key
}

function declaration(node, expression, typeId) {
    const name = node.name.text
    const record = { id: typeId(name), desc: comment(node) || label(name) + ".",
        ...parameters(node, expression), ...availability(name) }
    if (name === "AgentLibrary") return { ...record, kind: "alias", type: typeId("Library") }
    if (ts.isTypeAliasDeclaration(node)) return { ...record, kind: "alias", type: expression(node.type) }
    record.kind = ts.isInterfaceDeclaration(node) ? "interface" : "class"
    for (const clause of node.heritageClauses ?? []) {
        const key = clause.token === ts.SyntaxKind.ExtendsKeyword ? "extends" : "implements"
        record[key] = clause.types.map(expression)
    }
    record.methods = Object.create(null)
    record.fields = Object.create(null)
    for (const member of node.members) {
        if (member.modifiers?.some(m => m.kind === ts.SyntaxKind.PrivateKeyword)) continue
        if (ts.isMethodSignature(member) || ts.isMethodDeclaration(member) || ts.isConstructorDeclaration(member)) {
            const key = text(member.name) ?? "constructor"
            ;(record.methods[key] ??= []).push(methodDoc(member, expression, typeId))
        } else if (ts.isPropertySignature(member) || ts.isPropertyDeclaration(member) || ts.isIndexSignatureDeclaration(member)) {
            const key = text(member.name) ?? "[" + member.parameters.map(text).join(", ") + "]"
            const field = fieldDoc(member, expression)
            if (aggregates.has(name) && key !== "environment") {
                const type = aggregateFieldType(member)
                field.type = type === "object" ? type : typeId(type)
                field.optional = true
                field.desc = "Open " + key + " through Skills.open when available."
            }
            record.fields[key] = field
        } else throw new Error("Unsupported SDK declaration in " + name + ": " + text(member))
    }
    return record
}

export function createSkillCatalog(sdk) {
    if (sdk.parseDiagnostics.length)
        throw new Error("Invalid SDK declaration: " + sdk.parseDiagnostics[0].messageText)
    validateNames(sdk)
    const declarations = new Map()
    const module = { id: "minirp.api.CodeMode.SdkModule", kind: "interface", desc: "Exports of the MiniRP plugin SDK.",
        availableIn: ["plugin"], methods: Object.create(null), fields: Object.create(null) }
    const globals = { id: "minirp.api.CodeMode.ScriptGlobals", kind: "interface", desc: "Globals supplied by the script runtime.",
        methods: Object.create(null), fields: Object.create(null) }
    const values = []
    function addFunction(container, node, availableIn) {
        const name = node.name.text
        const method = methodDoc(node, expression, typeId)
        const args = method.arguments.map(a => (a.rest ? "..." : "") + a.name).join(", ")
        const call = (method.result.type.startsWith("Promise<") ? "await " : "") + name + "(" + args + ")"
        for (const env of availableIn ?? ["codemode", "plugin"]) method.example[env] = call
        if (availableIn) method.availableIn = availableIn
        ;(container.methods[name] ??= []).push(method)
    }
    function collect(node, global = false) {
        if (ts.isModuleDeclaration(node) && node.name.text === "global" && !global && ts.isModuleBlock(node.body)) {
            for (const member of node.body.statements) collect(member, true)
            return
        }
        if (ts.isInterfaceDeclaration(node) || ts.isTypeAliasDeclaration(node) || ts.isClassDeclaration(node)) {
            const name = node.name.text
            if (declarations.has(name) || name === "SdkModule" || name === "ScriptGlobals")
                throw new Error("Duplicate SDK declaration: " + name)
            declarations.set(name, node)
            if (global && ts.isClassDeclaration(node)) values.push({ node, classBinding: true })
            return
        }
        const exported = node.modifiers?.some(m => m.kind === ts.SyntaxKind.ExportKeyword)
        if (ts.isFunctionDeclaration(node) && node.name && node.type && (global || exported)) {
            values.push({ node, global, environments: global || node.name.text === "parseURL" ? undefined : ["plugin"] })
            return
        }
        if (ts.isVariableStatement(node) && (global || exported)) {
            for (const variable of node.declarationList.declarations) {
                if (!ts.isIdentifier(variable.name) || !variable.type)
                    throw new Error("Expected a typed SDK variable: " + text(variable))
                const name = variable.name.text
                const plugin = !global || name === "skills" || name === "handlers"
                values.push({ node: variable, global, environments: plugin ? ["plugin"] : undefined })
            }
            return
        }
        throw new Error("Unsupported SDK declaration: " + text(node))
    }
    for (const node of sdk.statements) collect(node)
    const byType = new Map()
    for (const [skill, names] of Object.entries(owners)) for (const name of names) {
        if (!skillName.test(skill)) throw new Error("Expected a PascalCase Skill name: " + skill)
        if (!declarations.has(name)) throw new Error("Unknown SDK declaration: " + name)
        if (byType.has(name)) throw new Error("Duplicate owner for SDK declaration: " + name)
        byType.set(name, skill)
    }
    for (const name of declarations.keys())
        if (!byType.has(name)) throw new Error("Assign an owner Skill to SDK declaration: " + name)

    const skillNames = new Set(Object.keys(owners))
    const clients = { plugin: new Set(["CodeMode"]), codemode: new Set(["CodeMode"]) }
    for (const name of aggregates) for (const member of declarations.get(name).members)
        if (member.name.text !== "environment") {
            const client = member.name.text === "CheckpointRipgrep" ? "Ripgrep" : member.name.text
            skillNames.add(client)
            for (const env of availability(name).availableIn) clients[env].add(client)
        }
    // The runtime creates these interfaces from the current authorization.
    for (const name of skillNames) {
        if (byType.has(name) && byType.get(name) !== name) throw new Error("Ambiguous Skill type: " + name)
        byType.set(name, name)
    }
    function typeId(name) {
        const skill = byType.get(name)
        if (!skill) throw new Error("Missing SDK type owner: " + name)
        const agent = agentTypes.has(name) || !clients.plugin.has(skill)
        return `minirp.${agent ? "base" : "api"}.${skill}.${name}`
    }
    function expression(node) {
        if (!node) return
        let source = text(node)
        const start = node.getStart()
        const edits = []
        visitTypeReferences(node, name => {
            if (byType.has(name.text)) edits.push([name.getStart() - start, name.end - start, typeId(name.text)])
        })
        for (const [from, to, id] of edits.reverse()) source = source.slice(0, from) + id + source.slice(to)
        return source
    }
    function references(node) {
        const refs = new Set()
        visitTypeReferences(node, name => { if (byType.has(name.text)) refs.add(name.text) })
        return refs
    }
    for (const { node, global, environments, classBinding } of values) {
        const name = node.name.text
        if (classBinding) {
            globals.fields[name] = { static: false, type: "typeof " + typeId(name), optional: false,
                readonly: true, desc: comment(node) || label(name) + "." }
        } else if (ts.isFunctionDeclaration(node)) {
            addFunction(global ? globals : module, node, global ? undefined : ["plugin"])
            // Code Mode binds the SDK parser directly in the guest prelude.
            if (!global && name === "parseURL") addFunction(globals, node, ["codemode"])
        } else {
            const fields = global ? globals.fields : module.fields
            if (Object.hasOwn(fields, name)) throw new Error("Duplicate SDK variable: " + name)
            fields[name] = { ...fieldDoc(node, expression), readonly: !!(node.parent.flags & ts.NodeFlags.Const),
                desc: comment(node.parent.parent) || label(name) + ".", ...(environments && { availableIn: environments }) }
        }
    }
    const graph = new Map([...declarations].map(([name, node]) => {
        if (name === "AgentLibrary") return [name, new Set(["Library"])]
        if (!aggregates.has(name)) return [name, references(node)]
        const names = new Set()
        for (const clause of node.heritageClauses ?? []) for (const ref of references(clause)) names.add(ref)
        for (const member of node.members) {
            const type = aggregateFieldType(member)
            if (type !== "object") names.add(type)
        }
        return [name, names]
    }))
    const result = Object.create(null)
    const imports = new Map()
    const both = ["plugin", "codemode"]
    function add(name, refs, environments = both) {
        const row = result[name] ??= { exportedTypes: [], importedTypes: [], importNames: { plugin: [], codemode: [] }, clientIds: {} }
        if (!imports.has(name)) imports.set(name, new Map())
        const dependencies = imports.get(name)
        for (const ref of refs) {
            if (byType.get(ref) === name) continue
            if (!dependencies.has(ref)) dependencies.set(ref, new Set())
            for (const env of environments) dependencies.get(ref).add(env)
        }
        return row
    }
    for (const [name, node] of declarations) {
        const record = declaration(node, expression, typeId)
        const skill = byType.get(name)
        const environments = (record.availableIn ?? both).filter(env => clients[env].has(skill))
        if (!environments.length) throw new Error("No registered environment for SDK type " + record.id)
        if (environments.length < 2) record.availableIn = environments
        add(skill, graph.get(name), environments).exportedTypes.push(record)
    }

    for (const { node, environments, classBinding } of values)
        add("CodeMode", classBinding ? [node.name.text] : references(node), environments)
    result.CodeMode.exportedTypes.push(module, globals)

    // Operation dependencies belong to the environment providing the client.
    // A shared host name alone does not make its plugin members available to agents.
    for (const id of ["MiniRPApi", "ProtectedHostSkills", "AgentClientContracts", "GeneratedAgentSkills", "CodeModeFiles"]) {
        for (const member of declarations.get(id).members) {
            const name = member.name.text
            if (name === "environment") continue
            const owner = name === "CheckpointRipgrep" ? "Ripgrep" : name
            const sources = id === "CodeModeFiles" ? sharedOperations(member, declarations) : [member]
            for (const source of sources) add(owner, references(source), availability(id).availableIn)
        }
    }
    for (const name of new Set([...clients.plugin, ...clients.codemode])) {
        const id = typeId(name)
        const environments = both.filter(env => clients[env].has(name))
        const row = add(name, [])
        for (const env of environments) row.clientIds[env] = id
        if (!declarations.has(name)) row.exportedTypes.push({ id, kind: "interface", desc: label(name) + " Skill client.",
            methods: {}, fields: {}, ...(environments.length < 2 && { availableIn: environments }) })
    }
    for (const [name, refs] of imports) {
        for (const type of [...refs.keys()].sort((a, b) => typeId(a) < typeId(b) ? -1 : 1)) {
            const skill = byType.get(type)
            const id = typeId(type)
            const definition = result[skill]?.exportedTypes.find(r => r.id === id)
            if (!definition)
                throw new Error("Missing type " + type + " imported from " + skill + " by " + name)
            for (const env of refs.get(type)) {
                if (!clients[env].has(name)) continue
                if (!clients[env].has(skill) || definition?.availableIn && !definition.availableIn.includes(env))
                    throw new Error("Unreachable " + env + " type " + skill + "." + type + " imported by " + name)
                result[name].importNames[env].push(id)
            }
            result[name].importedTypes.push({ id })
        }
    }
    return { catalog: result, expression, typeId }
}

// CodeModeFiles reuses some plugin contracts directly and selects individual
// methods from others. Resolve those signatures before collecting named types.
function sharedOperations(member, declarations) {
    const type = member.type
    const pick = ts.isTypeReferenceNode(type) && text(type.typeName) === "Pick"
    const target = pick ? type.typeArguments[0] : type
    const shared = ts.isIndexedAccessTypeNode(target) && text(target.objectType) === "MiniRPApi"
    if (!shared && text(type) !== "AgentLibrary") return [member]
    const host = declarations.get("MiniRPApi").members.find(item => item.name.text === member.name.text)
    if (!pick) return [host]
    const keys = type.typeArguments[1]
    const names = new Set((ts.isUnionTypeNode(keys) ? keys.types : [keys]).map(key => key.literal.text))
    return host.type.members.filter(method => names.has(method.name.text))
}
