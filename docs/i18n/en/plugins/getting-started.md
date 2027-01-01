<a id="topic-1"></a>

# Getting started with plugin development

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · **English** · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Develop in a preset plugin project

In the preset conversation, tell PresetAgent which plugin to create, repair, update, or uninstall. It uses `PluginDev.projectList()` to find the preset’s projects, `projectOpen({id})` to open an existing or migrated draft, and `projectCreate({name})` to start a separate draft. Only PresetAgent can use `PluginDev`.

Suppose you want a character in the preset to report duty status. Start with an observable check: a call with “ Handover complete ” should return “Handover complete”. Look up the contract, edit the source and test that call. If unsure about a field, read the relevant passage and try one input.

1. **Inspect the contract.** In PresetAgent’s `exec`, run `return (await api.Skills.list()).map(({url,name,active}) => ({url,name,active}))`. Check `PluginDev`, `Assets` and `Library`, and activate missing items with `activateSkill`, for example `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`. Close all draft files before using `projectOpen` to switch projects.
2. **Open the current plugin project’s source.** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainerAssetURL("pluginDraft", {})
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: (await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result())[0]}
   } finally { await fs.close(url) }
   ```

3. **Write the implementation.** Save this as `index.ts` in the draft. Register the implementation by Skill name. The first parameter receives the input object.

   ```ts
   globalThis.skills = {
     Reports: {
       async report({line}: {line: string}) {
         if (!line.trim()) throw new Error("A report needs text.")
         return {line: line.trim()}
       }
     }
   }
   ```

4. **Create the Skill Library.** Run this in `exec`. It creates the six stores on first use. This Skill allows plugins in the same trusted group.

   ```js
   const file = await fs.getFile(container, "guide.library", {create:true})
   const guideUrl = await fs.open(file, ["read","write"])
   try {
     const allow = {status:"allowed"}
     const access = {read:allow, modify:allow, upgrade:allow, watch:allow}
     const table = {
       access:{read:allow, insert:allow, update:allow, remove:allow, removeAll:allow, rows:Selector.all()},
       fields:{}, indexes:{}
     }
     const tables = Object.fromEntries(
       ["metadata","exportedTypes","importedTypes","actions","hooks","cards"].map(name => [name, table]))
     await using edit = await api.Library.init(guideUrl, {version:1, access, tables})
     await Transform.insert({
       name:"Reports", version:1, title:"Reports", summary:"Validate a shift report.",
       access:{plugins:["protected"]}
     }, "root").apply(edit.tables.metadata)
     await Transform.insert({
       name:"report", title:"Check report", desc:"Trim the report and reject blank lines.",
       arguments:[{name:"line",type:"string",optional:false,desc:"The report text."}],
       result:{type:"{line: string}",desc:"The trimmed report."},
       availableIn:["plugin"],
       example:{plugin:'const reports = await api.Skills.open("Reports"); await reports.report({line:"Ready"})'}
     }, "report").apply(edit.tables.actions)
     await edit.finish()
   } finally { await fs.close(guideUrl) }
   ```

5. **Declare the export.** Merge the entries below into `manifest/root`, preserving the draft identity, entry point and other entries. Replace `example.duty` with the draft’s actual `packageName`.

   ```json
   {
     "assets":[{"id":"guide","type":"file","path":"guide.library",
                "accessibility":"public","mimeType":"application/vnd.sqlite3"}],
     "skills":[{"type":"asset","href":"minirp://assets/example.duty/guide"}]
   }
   ```

6. **Verify the installed flow.** Close project handles with `api.ContainerFS.close(url)`. Run `await (await api.Skills.open("PluginDev")).pluginDebug({})` to check compilation, manifest, documentation and entry point loading. After the user explicitly authorizes publication, call `pluginPublish`; it returns the deployment descriptor and `verification`. `verification.ok:false` means installation succeeded but the post-install check failed; retest the current installed version with `pluginVerify`. Then open `api.Skills.open({ type: "skill", href: "minirp://skills/example.duty/Reports" })` from an authorized plugin. Call `report` on the returned Skill client with valid and blank input. Check from a plugin signed with a different certificate that the Skill cannot be discovered or called. See [packaging and deployment](packaging.md).

<a id="topic-3"></a>

## Find the bundled reference by task

Open `skills` in `api.Storage.getLibraryAssetURL("manual", {})` for [exports and access rules](foundations.md) and the [built-in Skill index](host-skills.md). Use `schema` for the manifest schema and `sdk` for the bundled helpers. Method signatures and types are in each Skill’s documentation Library.

<a id="topic-5"></a>

## Develop and publish with TypeScript

New drafts default to `index.ts`. Use `.ts` for scripts and `.mts` for modules. Debugging and publishing compile them to `.js` or `.mjs` and only rewrite the packaged manifest. Relative imports use the final extension. Use `import type` for type-only imports. Plugins run JavaScript in their own V8 isolate. Agent `exec` uses PsychoScript. From the repository root, install the SDK dependencies and type-check separately.

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### Start from an example

The [minimal TypeScript example](../../../../examples/typed-actions/plugin/) defines a typed Skill with its own Library. The [stream example](../../../../examples/stream-assets/plugin/) exercises a dynamic resource and a static subscription.

<a id="topic-4"></a>

## Multi-file JavaScript

An `index.mts` entry can import `format.ts` using `import {format} from "./format.js"`. Packages contain `index.mjs` and the compiled dependency. Imports are case-sensitive. Register Skill implementations in `globalThis.skills` and local handlers in `globalThis.handlers`. Export Hooks through the Skill Library’s `hooks` table and declare `access` on `metadata/root`.

<a id="topic-7"></a>

## Use subagents for independent tasks

Plugin development happens directly in PresetAgent’s active plugin project and does not use subagents. For independent work that can run in parallel, PresetAgent can use `subagentSpawn` from `Subagents`. The required `template` is an authorized Asset URL for a SQLite Library template; the built-in temporary agent template is `minirp://assets/minirp.base/agent-temporary`. Templates supply instructions only; subagents always run with `temporary` permissions and cannot obtain the preset role, plugin projects or `PluginDev`. Copilot uses the separate `copilot` role. In `agentTemplates`, plugins declare public Assets from the package with MIME type `application/vnd.sqlite3`. Each template provides `role`, `name` and `instructions` in the `template` store’s `root` record. The old `agent-plugin` template and legacy plugin workers remain read-only history and cannot spawn subagents.

Every operation that takes time must expose a Promise for its final result. By default, resolve on completion and reject on failure or cancellation. Background and long-running work uses the unified Skill Action Task contract: return `Task<Controller>` or `ValueTask<Controller, State>`, with `task.controller.cancel()`, `task.watch()` returning a `SharedFlow`, and `task.readHistory({cursor?,limit?})`. `api.Outbox.listTasks()` returns the complete `Task[]` and `api.Outbox.getTask({id})` returns the same reference; States are `ShellOutput`, `ExecOutput` or `SubagentOutput`. Inbox only delivers notifications, not task tracking. `kind` is an open registered task type. The public Outbox operations are only `api.Outbox.listTasks()` and `api.Outbox.getTask({id})`; `getTask({id})` returns the complete callable Task (same reference) without embedding state or history arrays. Only stateful tasks provide `task.watch()` and `task.readHistory({cursor?,limit?})`, and history `items` and the `SharedFlow` expose the same State type. Document cancellation, repeated waits and already completed tasks. Progress Hooks are for updates only. Never require an agent to poll for completion.

Await promises within the same `exec`. Use `Promise.all` for independent work. Skill Actions use the unified Task contract: `Task<Controller>` or `ValueTask<Controller, State>`. After activating `Subagents`, `subagentSpawn` returns `ValueTask<SubagentController,SubagentOutput>`. Use `task.watch()` for a `SharedFlow`, `task.readHistory({cursor?,limit?})` for history, and `task.controller.cancel()` to request cancellation. `api.Outbox.listTasks()` returns the complete `Task[]` including extension-registered tasks, and `api.Outbox.getTask({id})` returns the same reference. Inbox delivers notifications, not parallel task tracking. Only stateful tasks provide `task.watch()` and `task.readHistory({cursor?,limit?})`; history `items` and the `SharedFlow` expose the same State type. Ordinary messages may still arrive separately.

```js
const workers = await api.Skills.open("Subagents")
const task = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-temporary"},
  name: "Calendar", message: "Read the notes and report three open questions. Do not modify any files."
})
const page = await task.readHistory()
const initial = page.items[0]
if (!initial) throw new Error("Subagent initial state is unavailable")
await api.Communications.sendMessage({to: initial.id, text: "Please include your sources."})
for await (const update of await task.watch()) {
  if (update.status !== "running") return update
}
```

`task.id` is the run ID. The initial `SubagentOutput.id` is the worker ID used for messages; `SubagentOutput.run` is the run ID. You can also obtain the worker ID from `subagentList`.

PresetAgent calls `api.Storage.getContainerAssetURL("preset", {})` to obtain the preset container. Read `catalog/root` in the read-only `catalog.library` for available templates. Write the selected URL in `agentTemplates[role]` in the `preset/root` record of `preset.library`. The `preset` store in `preset.library` and the `template` store in `templates/<role>.library` are host-managed real working versions committed with standard `api.Library.modify`; when editing a template, the host saves a preset-owned copy in the current preset, validated commits take effect in the next turn, and unpublished diagnostics remain in `db.diagnostic` for continued repair. PresetAgent reads the bundled documentation through `api.Storage.getLibraryAssetURL("manual", {})` with `Library`. `api.Outbox.getTask({id})` returns the same task reference and `api.Outbox.listTasks()` returns the complete list. Read progress and reports with `task.watch()` or `task.readHistory({cursor?,limit?})`; Inbox only delivers notifications, not parallel task tracking.

Send follow-up instructions with `api.Communications.sendMessage` using the subagent ID as `to`. Publish chat messages with the currently authorized `chatSend`. The optional `attachments` parameter for `chatSend` and `sendMessage` is an authorized `AssetURL[]`, for example `[assetUrl]`, where each entry is a `{type:"asset",href:...}` object and grants recipients read access. The message body `text` stays textual. Use `assetUrl.href` for a Markdown link in that body.

Create new files directly in the open draft. Get the project container with `const container = await api.Storage.getContainerAssetURL("pluginDraft", {})` and the PathURL with `const file = await api.ContainerFS.getFile(container, path, {create:true})`. Use `const url = await api.ContainerFS.open(file, ["read","write"])` to get an AssetURL. After writing, close it in `finally` with `await api.ContainerFS.close(url)`. To delete the file, pass its PathURL to `await api.ContainerFS.remove(file)`.

PresetAgent uses the preset’s shared workspace (`/workspace`) and authorized Assets, and can read or create draft files in the active plugin project. It can save downloads as Assets with the host `Curl` Skill, or use the `Search` Skill’s `search` and `openUrl` with the configured search and fetching services and local browser fallback.

The first install is scoped to the current preset. Updates keep the configured scope. When the user requests removal, `pluginUninstall` removes the installed plugin and keeps the project draft editable.

## Take over legacy projects

Legacy `PluginAgent` workers and their records remain read-only history, and the `agent-plugin` template is retired. The host registers recognizable drafts as copies, preserving their source, package name, signing material, and deployment record. PresetAgent finds the intended draft with `projectList()` and opens it with `projectOpen({id})` before making changes.

The upgrade path must work while the target plugin is completely disabled. Inspect the original project’s source, package name, signature and preset scope first; keep the old package disabled and never run its old entry point to migrate itself. Preserve the original package identity and signer; report missing signing material instead of re-signing or widening grants. Debug with isolated data first, then verify referenced assets and entry points; after an interruption, check which operations already took effect before continuing. See [upgrading old plugins](packaging.md#upgrading-old-plugins).
