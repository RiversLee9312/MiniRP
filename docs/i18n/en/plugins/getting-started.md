<a id="topic-1"></a>

# Getting started with plugin development

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · **English** · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## A PluginAgent’s first draft

Suppose PresetAgent asks you to let a character report duty status. Start with an observable check: a call with “ Handover complete ” should return “Handover complete”. Look up the contract, edit the source and test that call. If unsure about a field, read the relevant passage and try one input.

1. **Inspect the contract.** Activate `Library`, then use `api.Storage.getLibrary("manual")` in the next `exec`. Read the required records from the `topics` store, such as `schema`, `state`, or `development`.
2. **Open the assigned source.** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainer("pluginDraft")
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: await db.get("manifest", "root")}
   } finally { await fs.close(url) }
   ```

3. **Write the service.** Declare the interface in `index.ts`, document each method with JSDoc, and register the implementation. See [Writing a Skill description](skills-settings.md#skill-description) for the manifest summary.

   ```ts
   interface Reports {
       /** Trim the status line and reject a blank report. */
       report(input: {line: string}): Promise<{line: string}>
   }
   const reports: Reports = {
       async report({line}) {
           line = line.trim()
           if (!line) throw new Error("Enter the duty status.")
           return {line}
       }
   }
   globalThis.services = {reports}
   ```

4. **Write the guide.** Create `guide.library` with `api.ContainerFS.getFile(container,"guide.library",{create:true})`. Open the file and pass its AssetURL to the transaction below. Create the store only for a new file. For an existing guide, use `readwrite` with `put`. Close the handle when finished.

   ```js
   const file = await fs.getFile(container, "guide.library", {create:true})
   const url = await fs.open(file, ["read", "write"])
   try {
     await using edit = await api.Library.transform(url)
     if (edit.version === 0) await (await edit.upgrade(1)).createStore("documentation")
     await edit.put("documentation", {body: "Use report to submit a status line."}, "root")
     await edit.finish()
   } finally { await fs.close(url) }
   ```

5. **Declare the export and access rules.** Merge these fields into `manifest/root` without changing identity or entry point. Replace `example.duty` with the draft package name. This example permits plugins in the same trusted group: callers must declare the same `groupId` in their signed manifests and use the same signing certificate. To allow ChatAgent, add `"agents":["chat"]` to `access`.

   ```json
   {
     "groupId": "example.duty",
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"Reports", "description":"Report duty status.",
       "service":{ "type": "action", "href": "minirp://actions/example.duty/reports" },
       "documentation":{ "type": "asset", "href": "minirp://assets/example.duty/guide" },
       "access":{"plugins":["protected"]}
     }]
   }
   ```

6. **Verify the installed flow.** Close project handles with `api.ContainerFS.close(url)`. Run `await (await api.Skills.open("PluginDev")).pluginDebug({})` to check compilation, manifest, documentation and entry point loading. After publishing, open `api.Skills.open<Reports>({ type: "skill", href: "minirp://skills/example.duty/Reports" })` from an authorized plugin. Call `report` on the returned Stub with valid and blank input. Check from a plugin signed with a different certificate that the Skill cannot be discovered or called. See [packaging and deployment](packaging.md).

<a id="topic-3"></a>

## Find the bundled reference by task

Open `skills` in `api.Storage.getLibrary("manual")` for [exports and access rules](foundations.md) and the [built-in Skill index](host-skills.md). Use `schema` for the manifest schema, `sdk-types` for TypeScript declarations and `sdk` for the bundled helpers. Method signatures and types are in each Skill’s documentation Library.

<a id="topic-5"></a>

## Develop and publish with TypeScript

New drafts default to `index.ts`. Use `.ts` for scripts and `.mts` for modules. Debugging and publishing compile them to `.js` or `.mjs` and only rewrite the packaged manifest. Relative imports use the final extension. Use `import type` for type-only imports. Plugins run JavaScript in their own V8 isolate. Agent `exec` uses PsychoScript. From the repository root, install the SDK dependencies and type-check separately.

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### Start from an example

The [minimal TypeScript example](../../../../examples/typed-actions/plugin/) defines a typed service, a Hook and a documentation Library. The [stream example](../../../../examples/stream-assets/plugin/) exercises a dynamic resource and a static subscription.

<a id="topic-4"></a>

## Multi-file JavaScript

In an `index.mts` entry, import `format.ts` as `import {format} from "./format.js"`. The signed package contains `index.mjs` and the compiled module. Imports are case-sensitive. Register service implementations on `globalThis.services` and private Hook handlers on `globalThis.handlers`. To export a Hook, declare a readonly event field in the service interface and configure Skill `access`. See [Plugins and Skills](foundations.md).

<a id="topic-7"></a>

## Delegate plugin development in a preset

In a preset conversation, PresetAgent uses `subagentSpawn` from `Subagents`. The required `template` is an Asset URL for a SQLite Library template. Built-in agents use the same template records. The role determines available access. Changing the name or instructions cannot widen it. Copilot uses the `copilot` role. In `agentTemplates`, declare public Assets from the package with MIME type `application/vnd.sqlite3`. Each template provides `role`, `name` and `instructions` in the `template` store’s `root` record. The built-in PluginAgent template is `minirp://assets/minirp.base/agent-plugin`.

Every operation that takes time must expose a Promise for its final result. By default, resolve on completion and reject on failure or cancellation. If a background operation returns a start receipt, also provide a wait method keyed by task ID. Document cancellation, repeated waits and already completed tasks. Progress Hooks are for updates only. Never require an agent to poll for completion.

Await promises within the same `exec`. Use `Promise.all` for independent work. After activating `Subagents`, pass the `run` from `subagentSpawn` to `watchRun({run})`. The Flow replays a saved terminal report, including after reopening the same session, and ends after emitting it. Ending collection releases the reader. Use `cancelRun({run})` to cancel the work. Ordinary messages may arrive separately.

```js
const workers = await api.Skills.open("Subagents")
const { run } = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-plugin"},
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const update of workers.watchRun({run})) {
  if (update.status !== "running") return update
}
```

PresetAgent calls `api.Storage.getContainer("preset")` to obtain the preset container. Read `catalog/root` in `catalog.library` for available templates. Write the selected URL in `agentTemplates[role]` in the `preset/root` record of `preset.library`. When editing `template/root` in `templates/<role>.library`, the host saves a copy in the current preset. Both agents use `api.Storage.getLibrary("manual")` from `Library`. The parent can receive the terminal report in its Inbox via `api.Communications.subscribeFlow({flow: workers.watchRun({run})})`.

Send follow-up instructions with `api.Communications.sendMessage` using the subagent ID as `to`. Publish chat messages with the currently authorized `chatSend`. The optional `attachments` parameter for `chatSend` and `sendMessage` is an authorized `AssetURL[]`, for example `[assetUrl]`, where each entry is a `{type:"asset",href:...}` object and grants recipients read access. The message body `text` stays textual. Use `assetUrl.href` for a Markdown link in that body.

To add a file, use `api.Storage.getContainer("session") → api.ContainerFS.getFile(root, path, {create:true}) → api.ContainerFS.open(file, ["read","write"])`, then call `api.ContainerFS.getFile(container,path,{create:true}) → api.ContainerFS.open(file,["read","write"]) → (await api.Assets.openRead(source)).body.pipeTo(await api.Assets.openWrite(url))` for a PathURL. Open it with `api.ContainerFS.open(file,["read","write"])` to get an AssetURL and close it after use with `api.ContainerFS.close(url)`. `api.ContainerFS.remove(file)` removes the draft file and keeps the source Asset.

PresetAgent and PluginAgent in the same preset can pass Asset URLs and share `/workspace`. PresetAgent can read received draft Assets and suggest changes based on actual use. The original PluginAgent edits and retests the source in that project. PluginAgent can save downloads with `Curl` or use the `SearchFull` Skill’s `realSearch` and `openUrl` with the configured search and fetching services and local browser fallback.

The first install is scoped to the current preset. Updates keep the configured scope. `pluginUninstall` removes the installed copy and keeps the draft editable.
