import assert from "node:assert/strict"
import { readFileSync } from "node:fs"
import test from "node:test"
import ts from "typescript"
import { sdkDeclarations } from "./declarations.mjs"
import * as runtime from "./index.js"
import { createSkillCatalog } from "./skill-types.mjs"

const declarations = sdkDeclarations()
const generate = (source = declarations) => createSkillCatalog(ts.createSourceFile(
    "index.d.ts", source, ts.ScriptTarget.Latest, true))
const project = (extra = "") => generate(declarations + extra).catalog

test("each runtime export has a structured SDK entry in its environment", () => {
    const { exportedTypes } = project().CodeMode
    const module = exportedTypes.find(type => type.id === "minirp.api.CodeMode.SdkModule")
    const globals = exportedTypes.find(type => type.id === "minirp.api.CodeMode.ScriptGlobals")
    const agentTemplate = exportedTypes.find(type => type.id === "minirp.api.CodeMode.AgentTemplate")
    const expressionTemplate = exportedTypes.find(type => type.id === "minirp.api.CodeMode.Template")
    assert.deepEqual(module.availableIn, ["plugin"])
    assert.deepEqual([...Object.keys(module.methods), ...Object.keys(module.fields)].sort(), Object.keys(runtime).sort())
    for (const name of ["handlers", "skills"])
        assert.deepEqual(globals.fields[name].availableIn, ["plugin"])
    assert.deepEqual(globals.methods.parseURL[0].availableIn, ["codemode"])
    assert.equal(globals.methods.toJson[0].availableIn, undefined)
    assert.equal(globals.fields.Selector.type, "typeof minirp.api.CodeMode.Selector")
    assert.deepEqual(Object.keys(agentTemplate.fields).sort(), ["instructions", "name", "role"])
    assert.deepEqual(expressionTemplate.typeParameters.map(parameter => parameter.name), ["T"])
})

test("unsupported declaration forms and missing owners fail generation", () => {
    assert.throws(() => project("export enum Unknown { X }"), /Unsupported SDK declaration/)
    assert.throws(() => project("export interface Unassigned {}"), /Assign an owner Skill/)
    assert.throws(() => project("declare global { var missingType; }"), /Expected a typed SDK variable/)
})

test("SDK generation enforces the naming rules for declarations and nested members", () => {
    for (const declaration of ["export interface roomReport {}", "export type Room_Report = string",
        "export type Report<t> = t"])
        assert.throws(() => project(declaration), /PascalCase SDK type name/)
    for (const declaration of ["export interface Report { Read(): string }",
        "export type Report = { record: { wrong_field: string } }", "export interface Report { read(Arg: string): string }",
        "export interface Report { [Symbol.toStringTag]: string }"])
        assert.throws(() => project(declaration), /Invalid SDK member or parameter name/)
    const types = project()
    assert.ok(types.Hooks.exportedTypes.find(t => t.id === "minirp.api.Hooks.SharedFlow").methods["[Symbol.asyncIterator]"])
    assert.ok(types.CodeMode.exportedTypes.find(t => t.id === "minirp.api.CodeMode.PluginEvent").fields["[key: string]"])
})

test("package and URL validation agree on ASCII characters, boundaries and length", () => {
    const schema = JSON.parse(readFileSync(new URL("./manifest.schema.json", import.meta.url), "utf8"))
    assert.equal(schema.properties.skillContractVersion.const, 5)
    const packagePattern = new RegExp(schema.$defs.packageName.pattern, "u")
    const reserved = new RegExp(schema.properties.packageName.not.pattern, "u")
    const urls = [["skill", "skills", "Reports2", "skillURL"], ["hook", "hooks", "report-ready", "event"],
        ["asset", "assets", "report", "assetURL"]]
    for (const [valid, names] of [[true, ["a", "7", "7.tools", "example..reports2", "a".repeat(150)]],
        [false, ["", ".", ".report", "report.", "Report", "rep_ort", "rep-ort", "réport", "report\n", "a".repeat(151)]]]) {
        for (const name of names) {
            assert.equal(packagePattern.test(name), valid, JSON.stringify(name))
            for (const [type, route, endpoint, definition] of urls) {
                const href = `minirp://${route}/${name}/${endpoint}`
                assert.equal(new RegExp(schema.$defs[definition].properties.href.pattern, "u").test(href), valid, href)
                if (valid) assert.deepEqual(runtime.parseURL(href, type), { type, href })
                else assert.throws(() => runtime.parseURL(href, type), TypeError)
            }
        }
    }
    for (const name of ["base", "minirp", "minichat", "minirp.base", "minichat.legacy"]) {
        assert.ok(packagePattern.test(name))
        assert.ok(reserved.test(name))
    }
    assert.equal(runtime.assetUrl("minirp.base", "report").href, "minirp://assets/minirp.base/report")
})

test("only imports needed by a client in its own environment are projected", () => {
    const types = project()
    const check = types.Development.exportedTypes.find(type => type.id === "minirp.api.Development.PluginCheck")
    assert.deepEqual(check.availableIn, ["plugin"])
    assert.ok(!types.Development.importedTypes.some(type => type.id === check.id))
    for (const [owner, type] of [["CodeMode", "minirp.api.Sessions.Sessions"], ["Assets", "minirp.api.Attachments.SelectedFile"],
        ["Storage", "minirp.api.Sessions.ReadTarget"], ["Text", "minirp.api.Assets.AssetURL"]]) {
        assert.ok(types[owner].importNames.plugin.includes(type))
        assert.ok(!types[owner].importNames.codemode.includes(type))
    }
    assert.ok(types.CodeMode.importNames.codemode.includes("minirp.base.PluginDev.PluginDev"))
    assert.ok(!types.CodeMode.importNames.plugin.includes("minirp.base.PluginDev.PluginDev"))
    for (const env of ["plugin", "codemode"])
        assert.ok(types.Library.importNames[env].includes("minirp.api.Assets.AssetURL"))
    for (const { importedTypes, importNames } of Object.values(types)) {
        const referenced = new Set([...importNames.plugin, ...importNames.codemode])
        assert.deepEqual([...referenced].sort().map(id => ({ id })), importedTypes)
    }
})

test("type expressions qualify declaration references and preserve generic parameters and literals", () => {
    const modified = declarations.replace("interface LibraryRead extends AsyncDisposable {", `interface LibraryRead extends AsyncDisposable {
        probe<Json>(url: AssetURL, body: Json): Promise<{ id: AssetURL; kind: "AssetURL"; json: Json }>;
    `)
    assert.ok(modified !== declarations)
    const { Library, Hooks, CodeMode } = generate(modified).catalog
    const read = Library.exportedTypes.find(row => row.id === "minirp.api.Library.LibraryRead")
    const [{ arguments: [url, body], result }] = read.methods.probe
    assert.equal(url.type, "minirp.api.Assets.AssetURL")
    assert.equal(body.type, "Json")
    assert.equal(result.type, 'Promise<{ id: minirp.api.Assets.AssetURL; kind: "AssetURL"; json: Json }>')
    const state = Hooks.exportedTypes.find(row => row.id === "minirp.api.Hooks.StateFlow")
    assert.deepEqual(state.extends, ["minirp.api.Hooks.SharedFlow<T>"])
    const typedUrl = CodeMode.exportedTypes.find(row => row.id === "minirp.api.CodeMode.TypedURL")
    assert.equal(typedUrl.typeParameters[0].constraint, "minirp.api.CodeMode.URLType")
})
