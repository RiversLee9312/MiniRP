# MiniRP 内置插件 SDK

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/sdk.md) · [English](../i18n/en/plugins/sdk.md) · [日本語](../i18n/ja/plugins/sdk.md) · [한국어](../i18n/ko/plugins/sdk.md) · [Español](../i18n/es/plugins/sdk.md) · [Français](../i18n/fr/plugins/sdk.md) · [Deutsch](../i18n/de/plugins/sdk.md)
<!-- /doc-languages -->

在 `index.ts` 或 `index.mts` 模块中使用 TypeScript。插件开发工具会在调试和签名时把草稿编译成 JavaScript。相对导入使用 `.js` 或 `.mjs` 扩展名。类型检查是独立的开发步骤。

从正在运行的应用读取以下文件，获取类型、清单模板和辅助函数。

- [TypeScript 声明](minirp://assets/minirp.library/sdk-types)
- [JavaScript 辅助函数](minirp://assets/minirp.library/sdk-runtime)
- [清单 JSON Schema](minirp://assets/minirp.library/schema)
- [本地 SDK 包信息](minirp://assets/minirp.library/sdk-package)

如果插件使用辅助函数，请打开 `sdk-runtime` 资产，通过已授权的 ContainerFS 和 Assets 接口把字节复制到 `lib/minirp-sdk.mjs`。使用 `.mjs` 入口时从 `./lib/minirp-sdk.mjs` 导入。内置模块没有外部依赖。

需要在本地检查 TypeScript 类型时，可在 `api.Storage.getContainer('workspace')` 返回的工作区内使用 `api.Assets.write`。把上述文件依次保存为 `index.d.ts`、`index.js`、`manifest.schema.json`、`package.json`，放在项目的同一 SDK 目录下。类型检查文件应留在插件草稿之外。
