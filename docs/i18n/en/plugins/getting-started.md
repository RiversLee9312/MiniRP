<a id="topic-1"></a>

# Getting started with plugin development

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · [繁體中文](../../zh-TW/plugins/getting-started.md) · **English** · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## A PluginAgent’s first draft

Suppose the delegation asks you to let a character report duty status. Choose an observable result: entering “handover complete” should show “handover complete” on the state card. Look up documentation, edit the source and test around that operation. If a field or behavior is unclear, read the relevant original passage and try one input.

1. **Look up the contract.** Call `activate_skill({"name":"plugin-docs"})`. Starting with the next model request you can use `plugin_docs`. For example, use `{"topic":"schema","query":"stateEntries","length":1000}` for manifest fields and `{"topic":"state","query":"state.set","length":1000}` for state updates. Pass the returned `next_offset` as the next `offset`. To continue reading retain `topic` and omit `query`. `found:false` means the text was not found. Try another field name or topic.
2. **Open the assigned source.** Activate `plugin-dev` and call `plugin_file_list({})`. New drafts already contain `manifest.json` and `index.js`. The result gives an Asset URL for each package path. Activate `assets` and call `grep` with the unchanged `url`, `pattern:"^"` and a small `limit` to read a file. Then use `text_edit` to replace the exact `old_string` you read with `new_string`. Preserve the host-assigned `id`, `packageName` and `presetId`. Each debug or publish operation reads the latest contents of the associated Assets.
3. **Run one Action first.** An Action is a plugin handler identified by a URL. Below are two manifest fields for the duty example. Merge them into the draft’s `manifest.json` and keep the existing identity and entry point fields. Replace `<packageName>` in the example with this project’s package name. `agents` allows ChatAgent to activate the Skill. `parameters` describes arguments it can pass to the tool.

   ```json
   {
     "actions": { "handlers": { "report": "report" } },
     "skills": [{
       "name": "duty",
       "description": "报告值班状态",
       "agents": ["chat"],
       "tools": [{
         "name": "report",
         "description": "提交一条值班状态",
         "parameters": {
           "type": "object",
           "properties": { "line": { "type": "string" } },
           "required": ["line"]
         },
         "handler": "minirp://actions/<packageName>/hooks/report"
       }]
     }]
   }
   ```

Add the handler after the existing `globalThis.handlers = {};` in the new draft’s `index.js`.

   ```js
   globalThis.handlers.report = function (event) {
       const line = String(event.arguments?.line ?? "").trim();
       if (!line) throw new Error("请填写值班状态");
       return { line };
   };
   ```

Activate `plugin-dev` and call `plugin_debug`. Replace `<packageName>` in the following URL with the package name you just read. `report` corresponds to the manifest mapping key.

   ```json
   {
     "handler": "minirp://actions/<packageName>/hooks/report",
     "event": { "arguments": { "line": " 已交班 " } }
   }
   ```

Expect `{"ok":true,"result":{"line":"已交班"}}`. Changing the input to a single space should produce “请填写值班状态” (“Enter a duty status”). Correct the implementation using the actual result or error and rerun the same input. Supplying only `{}` loads the script without invoking a handler. To look up the tool-call contract for a real chat, use `topic:"api", query:"skill.tool"`.
4. **Connect the actual feature.** Next, save state and display a card. Use `topic:"automation", query:"声明状态和卡片"` for declarations and rendering examples. Look up the required components with `plugin_card_catalog`, then pass the card `id`, test `handler` and `event` to Android’s `plugin_card_preview`. Check that the rendered text contains the value just written. For interactions, replay one step using a returned control name and verify the action arguments and result. See [debug cards in a draft](automation.md#topic-4).
5. **Retest after deployment.** If deployment is requested, pass the verified `handler` and `event` plus `expected_result_json: "{\"line\":\"已交班\"}"` to `plugin_publish`. The host checks the signed draft and installed version with the same input. Inspect the returned `verification`, enabled state and scope, then verify the real entry point. Tell PresetAgent the test role or screen, input and expected result. See [verify a deployed plugin](packaging.md#topic-6).

<a id="topic-3"></a>

### Read built-in documentation by task

- `development` contains this guide and instructions for packaging, installation and debugging. Search `api` by method or event name for permissions, arguments and results. `schema` is the manifest JSON Schema shipped with the host.
- In `assets` use `query:"## Assets"` to look up resource declarations, permissions and read access directly.
- `state` explains state scopes, revisions and cards. `automation` shows how to connect agents with skills, events, state and cards, including the Android card preview steps.
- If structured tool arguments or results lend themselves to visual presentation, use `topic:"api", query:"工具轨迹展示"` to look up read-only card declarations and how to verify the raw-data fallback.
- `preset` covers the division of roles, search and workflows within presets. For ensemble rooms or agent search alone, look up `rooms` or `search` respectively.

<a id="topic-4"></a>

## Multi-file JavaScript

Set `"entry": "index.mjs"` in `manifest.json` and import package files using relative paths. The example declares `"report": "report"` in `actions.handlers`. The entry point registers a function of the same name in `globalThis.handlers`.

`index.mjs`

```javascript
import { formatStatus } from "./lib/status.js";

globalThis.handlers = {
    report(event) {
        return formatStatus(event.arguments?.line);
    },
};
```

`lib/status.js`

```javascript
export function formatStatus(line) {
    return { line: String(line ?? "").trim() };
}
```

PluginAgent creates the two source files using `create_asset`, chooses `text/javascript` and uses `plugin_file_add` to associate them with `index.mjs` and `lib/status.js`. After changing the manifest entry point, call `plugin_debug` with `handler: "minirp://actions/<packageName>/hooks/report"` and `event: {"arguments":{"line":" 已交班 "}}` and check that `line` is `已交班`. When migrating older drafts, verify the new entry point before unlinking the old file. After publishing, check `verification` with the same input.

Resolve imports relative to the file containing `import`. Use `./` or `../`, exact case and a `.js` or `.mjs` extension. Package every module in the same signed archive. For older MiniRP versions, continue publishing a single-file `.js` entry point.

<a id="topic-5"></a>

## Develop a plugin locally

Signing and packaging require the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). See [global.json](../../../../global.json) for the pinned version. Plain JavaScript plugins need only the SDK and an editor. For TypeScript or third-party modules, install [Node.js LTS](https://nodejs.org/) and your bundler of choice. Android plugins require Android 10 or later. The interactive desktop app uses the same V8 API contract.

Enable JavaScript type checking in your editor or add the [JavaScript SDK](../../../../sdk/javascript/) as a workspace dependency. The SDK includes TypeScript declarations, URL helpers, [runtime localization helpers](runtime.md#topic-7) and the manifest schema. Ship the manifest, entry point, package modules and declared resources. Keep TypeScript, npm configuration and dependency directories outside the package.

<a id="topic-6"></a>

## Start from an example

The [Stream assets example](../../../../examples/stream-assets/plugin/) includes a ready-to-package entry point, dynamic resource, event source, subscriber and resource-driven settings page. The entry point registers functions on the global object. The host looks up the declaration by Actions URL and invokes the export name bound there.

    globalThis.handlers = {
        async run(event, api) {
            const resource = await api.assets.open(api.assets.url("sample"));
            let size = 0;
            for await (const chunk of resource.body) size += chunk.byteLength;
            return { size };
        }
    };

For static type checking with the SDK, add the following JSDoc at the top of the source file. Replace the example’s relative path with your project’s actual SDK path.

    /** @typedef {import("../../../sdk/javascript/index.js").MiniRPApi} MiniRPApi */
    /** @type {import("../../../sdk/javascript/index.js").Handler} */
    async function run(event, api) {
        return { chat: api.environment.chat ?? null };
    }
    globalThis.handlers = { run };

To bundle TypeScript or npm dependencies, target ECMAScript 2022, choose IIFE output and assign your entry point to `globalThis.handlers`. For example, run the following in a plugin working directory with esbuild installed.

    npx esbuild src/index.ts --bundle --format=iife --target=es2022 --outfile=plugin/index.js

The host loads only the manifest’s JavaScript entry point. For host-provided models, networking, files or persistence, use the corresponding [plugin API](README.md).

<a id="topic-7"></a>

## Delegate plugin development in a preset

In the preset conversation, describe where users will access the feature, what they should see and whether to deploy it. PresetAgent uses `subagent` to delegate, follow up on existing projects, wait for results and archive them. Each project has its own PluginAgent to read docs, edit source, debug and deploy. Source files, signing identity, chat and memory persist with the preset and can be restored after archiving. For preset roles, search or ensemble rooms, PresetAgent can activate `preset-docs` and call `preset_docs`.

`subagent_wait` returns the status at that moment. If PluginAgent finishes or fails later, its result or error reaches the owning PresetAgent as a system message. During an active turn the notification interrupts the model request via steer and continues the same turn. After a turn has ended, the current preset automatically starts a follow-up turn. If another preset is open, the notification waits until the original preset reopens. Results already returned and handled by `subagent_wait` are deduplicated.

A prolonged model disconnection leaves the task in `interrupted`. Once connected, PresetAgent can use `subagent_send` to send follow-up instructions to the same PluginAgent ID. The draft, session and records of completed tools remain available.

To add a file, activate `assets` and write new content via `create_asset` with `text`, or copy an existing resource via `source_url`. Then use `plugin_file_add` to associate the returned `url` with the package-relative `path`. Temporary resources can be copied into persistent files this way. To remove a single association, call `plugin_file_remove` with both `url` and `path`. The original Asset remains available.

PresetAgent and PluginAgent in the same preset can exchange Asset URLs and share container `/workspace`. PresetAgent has read-only access to received draft Assets and can suggest changes based on actual use. The original PluginAgent updates the linked sources and retests. PluginAgent can use the host’s `curl` Skill to save downloads as Assets or use the `search` Skill to call `search` and `open_url`, using the app’s configured search and retrieval services and local-browser fallback.

The first deployment is scoped to the current preset. Updates retain the configured scope. If the delegation requests removal, `plugin_uninstall` removes the installed plugin while keeping the project draft editable.

## Develop with the bundled SDK

In the app, use `plugin-dev` to edit, debug, and publish JavaScript plugins. Open the `sdk` topic in `plugin_docs` for the bundled declarations, JavaScript helpers, and manifest schema. Link `minirp://assets/minirp.library/sdk-runtime` to `lib/minirp-sdk.mjs` with `plugin_file_add` and import it from an `.mjs` entry. For local type checks in the development container, copy the SDK files into the development directory with `export_asset`.
