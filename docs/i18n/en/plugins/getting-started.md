<a id="topic-1"></a>

# Getting started with plugin development

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · **English** · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## A PluginAgent’s first draft

Suppose PresetAgent asks you to let a character report duty status. Start with an observable check: a call with “ Handover complete ” should return “Handover complete”. Look up the contract, edit the source and test that call. If unsure about a field, read the relevant passage and try one input.

1. **Look up the contract.** Activate `library`. On the next request, use `exec` to call `skills.library.read_manual`. For example, use `{"topic":"schema","query":"stateEntries","length":1000}` for manifest fields and `{"topic":"state","query":"state.library","length":1000}` for state updates. Pass the returned `next_offset` as the next `offset`. To continue reading retain `topic` and omit `query`. `found:false` means the text was not found. Try another field name or topic.
2. **Open the assigned source.** `plugin-dev` + `assets` + `library`

   ```js
   const container = await skills["plugin-dev"].getContainer({})
   const fs = skills.containerFS
   const { files } = await fs.entries({container})
   const file = await fs.getFile({container, path:"manifest.library"})
   const url = await fs.open({file})
   const {results:[manifest]} = await skills.library.transaction({url, store:"manifest", operations:[{op:"get",key:"root"}]})
   await fs.close({url})
   return {files,manifest}
   ```

3. **Write the service.** Declare the interface in `index.ts`, document each method with JSDoc, and register the implementation.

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

4. **Write the guide.** Create `guide.library` with `containerFS.getFile({container,path:"guide.library",create:true})`. Open the file and pass its AssetURL to the transaction below. Create the store only for a new file. For an existing guide, use `readwrite` with `put`. Close the handle when finished.

   ```js
   await skills.library.transaction({
       url, store:"documentation", mode:"versionchange", version:1,
       operations:[{op:"createStore"}, {op:"put", key:"root", value:{
           body:"Use report to submit one status line. For example, {line:' Handover complete '} returns {line:'Handover complete'}."
       }}]
   })
   ```

5. **Declare the export and access rules.** Merge these fields into `manifest/root` without changing the identity or entry point. Replace `example.duty` with the draft’s `packageName`. The example allows plugins with the same signing certificate. To allow ChatAgent, add `"agents":["chat"]` to `access`.

   ```json
   {
     "actions": {"services":{"reports":{"source":"index.ts","interface":"Reports"}}},
     "assets": [{"id":"guide","type":"file","path":"guide.library",
                 "mimeType":"application/vnd.sqlite3","accessibility":"public"}],
     "skills": [{
       "name":"duty", "description":"Report duty status.",
       "service":"minirp://actions/example.duty/reports",
       "documentation":"minirp://assets/example.duty/guide",
       "access":{"plugins":["same-signer"]}
     }]
   }
   ```

6. **Verify the installed flow.** Close project handles with `skills.containerFS.close({container,path:"."})`. Run `plugin_debug({})` to check compilation, manifest, documentation and entry point loading. After publishing, open `api.skills.open<Reports>("minirp://skills/example.duty/duty")` from an authorized plugin. Call `report` on the returned Stub with valid and blank input. Check from a plugin signed with a different certificate that the Skill cannot be discovered or called. See [packaging and deployment](packaging.md).

<a id="topic-3"></a>

## Find the bundled reference by task

Open `skills` in `read_manual` for [exports and access rules](foundations.md) and the [built-in Skill index](host-skills.md). Use `schema` for the manifest schema, `sdk-types` for TypeScript declarations and `sdk` for the bundled helpers. Method signatures and types are in each Skill’s documentation Library.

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

In a preset conversation, PresetAgent uses `subagent_spawn` from `subagents`. The required `template` is an Asset URL for a SQLite Library template. Built-in agents use the same template records. The role determines available access. Changing the name or instructions cannot widen it. Copilot uses the `copilot` role. In `agentTemplates`, declare public Assets from the package with MIME type `application/vnd.sqlite3`. Each template provides `role`, `name` and `instructions` in the `template` store’s `root` record. The built-in PluginAgent template is `minirp://assets/minirp.base/agent-plugin`.

PresetAgent calls `skills["preset-editing"].getContainer({})` to obtain the preset container. Read `catalog/root` in `catalog.library` for available templates. Write the selected URL in `agentTemplates[role]` in the `preset/root` record of `preset.library`. When editing `template/root` in `templates/<role>.library`, the host saves a copy in the current preset. Both agents use `read_manual` from `library`. The completed run sends a report to the parent Inbox.

Send follow-up instructions with `send_message` and the subagent ID as `to`. Use `chat_send` to publish a chat message. Both accept authorized Asset URLs as `attachments` and give recipients read access.

To add a file, use `create_asset`, then call `skills.containerFS.getFile({container,path,create:true,source})` for a FileURL. Open it with `open({file})` to get an AssetURL and close it after use with `close({url})`. `remove({file})` removes the draft file and keeps the source Asset.

PresetAgent and PluginAgent in the same preset can pass Asset URLs and share `/workspace`. PresetAgent can read received draft Assets and suggest changes based on actual use. The original PluginAgent edits and retests the source in that project. PluginAgent can save downloads with `curl` or use the `search` Skill’s `search` and `open_url` with the configured search and fetching services and local browser fallback.

The first install is scoped to the current preset. Updates keep the configured scope. `plugin_uninstall` removes the installed copy and keeps the draft editable.
