# Bundled MiniRP plugin SDK

Every operation that takes time must expose a Promise for its final result. By default, resolve on completion and reject on failure or cancellation. If a background operation returns a start receipt, also provide a wait method keyed by task ID. Document cancellation, repeated waits and already completed tasks. Progress Hooks are for updates only. Never require an agent to poll for completion.

A queued operation returns `request`. In an independent plugin invocation, read `commandStatus` on the Sessions service Stub. Use `stateFlow` to collect command snapshots or `current()` to read the latest snapshot, then match `request`. Workspace commands and their tool callbacks cannot wait on their own queue. Closing the collector leaves the command running.

Use TypeScript in index.ts or an index.mts module. The plugin-dev tools compile the draft to JavaScript
for debugging and signing. Use .js or .mjs in relative imports. Type checking is a separate development step.

Use these files from the running app when you need types, a manifest template or SDK helpers.
- [TypeScript declarations](minirp://assets/minirp.library/sdk-types)
- [JavaScript helpers](minirp://assets/minirp.library/sdk-runtime)
- [Manifest JSON Schema](minirp://assets/minirp.library/schema)
- [Local SDK package metadata](minirp://assets/minirp.library/sdk-package)

If your plugin uses helpers, open the sdk-runtime Asset and copy its bytes to lib/minirp-sdk.mjs using the authorized ContainerFS and Assets APIs.
With an .mjs entry, import the helpers from ./lib/minirp-sdk.mjs. The bundled module has no external dependencies.
For an optional local TypeScript check, use api.Assets.write in api.Storage.getContainer('workspace') to save the files as index.d.ts, index.js,
manifest.schema.json and package.json in the same SDK directory inside your project. Keep the type-checking files outside the plugin draft.

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · [繁體中文](../../zh-TW/plugins/sdk.md) · **English** · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · [Français](../../fr/plugins/sdk.md) · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->
