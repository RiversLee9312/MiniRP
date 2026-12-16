<a id="topic-1"></a>

# Plugin development

<!-- doc-languages -->
[简体中文](../../../plugins/README.md) · [繁體中文](../../zh-TW/plugins/README.md) · **English** · [日本語](../../ja/plugins/README.md) · [한국어](../../ko/plugins/README.md) · [Español](../../es/plugins/README.md) · [Français](../../fr/plugins/README.md) · [Deutsch](../../de/plugins/README.md)
<!-- /doc-languages -->

Start with [Plugins and Skills](foundations.md) to declare a plugin-facing service, define access and discover Skills. See [Libraries and container files](library.md) for storage, grants, transactions and indexes.

Every public Action, Hook and event belongs to a Skill, including APIs used only by other plugins. Registering a local handler keeps it private. The host checks Skill access when discovering, invoking and delivering events.

In a preset conversation, ask PresetAgent to delegate plugin development. PluginAgent starts with [working on a draft for the first time](getting-started.md#topic-2), following a shift-status example to look up documentation, edit files and test an Action. To develop in your own editor, start with [local setup and examples](getting-started.md#topic-5).

For multiple agents, state and cards, see the [full integration example](automation.md). If you already have source code, see [packaging, installation and debugging](packaging.md). After publishing, [verify the installed plugin from a real entry point](packaging.md#topic-6).

## Built-in Skills

See the [built-in Skill index](host-skills.md) for each API’s purpose, permissions and documentation Library. In the app, use the `skills` topic of `api.Storage.getLibrary("manual")`.

<a id="topic-2"></a>

## API reference

- [Runtime, manifest and events](runtime.md) covers execution order, permissions and host events.
- [Localization](runtime.md#topic-6) covers manifest translations, invocation locale and runtime text.
- [Actions, Assets and platform I/O](actions-assets.md) covers cross-plugin events, chunked resources, networking and file selection.
- [Harness API](harness.md) covers presets, chats, rooms, character sessions and model requests.
- [Database and structured state](state.md) covers scopes, revisions, read-only projections and OpenUI cards.
- [Skills and settings](skills-settings.md) covers agent tools, Asset results and declarative settings.

[SDK types](../../../../sdk/javascript/index.d.ts) · [Manifest schema](../../../../sdk/javascript/manifest.schema.json) · [Preset design](../presets/README.md)

- [Code Mode execution guide](codemode.md)

- [Bundled MiniRP plugin SDK](sdk.md)
