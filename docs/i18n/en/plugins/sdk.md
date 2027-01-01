# Bundled MiniRP plugin SDK

Every operation that takes time must expose a Promise for its final result. By default, resolve on completion and reject on failure or cancellation. If a background operation returns a start receipt, also provide a wait method keyed by task ID. Document cancellation, repeated waits and already completed tasks. Progress Hooks are for updates only. Never require an agent to poll for completion.

Queued operations return `request`. Use `api.Sessions.watchCommand({request})` to observe progress, `waitCommand({request})` for the terminal result, and `cancelCommand({request})` to request cancellation. Workspace command callbacks cannot wait on their own queue. The command can continue after collection or waiting ends.

Use TypeScript in index.ts or an index.mts module. The plugin-dev tools compile the draft to JavaScript
for debugging and signing. Use .js or .mjs in relative imports. Type checking is a separate development step.

Call `await api.Skills.inspect("CodeMode")` for the shared type Library and inspect each authorized Skill for its own declarations. Both `exportedTypes` and `importedTypes` use `package.Skill.Type` as the record key. A third-party import also records the signer, version and digest. TypeScript `import ... as ...` aliases are local to source code. Use the full Type Identifier in the signed contract.

The app also includes these files.

- [JavaScript helpers](minirp://assets/minirp.library/sdk-runtime)
- [Manifest JSON Schema](minirp://assets/minirp.library/schema)
- [Local SDK package metadata](minirp://assets/minirp.library/sdk-package)

If your plugin uses helpers, open the sdk-runtime Asset and copy its bytes to lib/minirp-sdk.mjs using the authorized ContainerFS and Assets APIs.
With an .mjs entry, import the helpers from ./lib/minirp-sdk.mjs. The bundled module has no external dependencies.
For an optional local TypeScript check, use api.Assets.openWrite in api.Storage.getContainerAssetURL('workspace', {}) to save the files as index.js,
manifest.schema.json and package.json in the same SDK directory inside your project. Keep the type-checking files outside the plugin draft.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · **English** · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · [Français](../../fr/plugins/sdk.md) · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->
