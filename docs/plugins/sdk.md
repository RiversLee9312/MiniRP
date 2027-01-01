# MiniRP 内置插件 SDK

<!-- doc-languages -->
**简体中文** · [繁體中文](../i18n/zh-TW/plugins/sdk.md) · [English](../i18n/en/plugins/sdk.md) · [日本語](../i18n/ja/plugins/sdk.md) · [한국어](../i18n/ko/plugins/sdk.md) · [Español](../i18n/es/plugins/sdk.md) · [Français](../i18n/fr/plugins/sdk.md) · [Deutsch](../i18n/de/plugins/sdk.md)
<!-- /doc-languages -->

每个需要时间的操作都必须提供等待最终结果的 Promise。默认在完成时兑现，失败或取消时拒绝。后台操作若先返回回执，必须同时提供凭任务 ID 等待结果的方法，说明如何取消、重复等待和处理已结束的任务。进度 Hook 只用于展示进度。不要让 Agent 反复查询状态。

排队操作返回 `request`。用 `api.Sessions.watchCommand({request})` 观察进度，用 `waitCommand({request})` 等待终态，用 `cancelCommand({request})` 请求取消。工作区命令回调不能等待自己的队列。结束 Flow 收集或等待后，命令可以继续执行。

在 `index.ts` 或 `index.mts` 模块中使用 TypeScript。插件开发工具会在调试和签名时把草稿编译成 JavaScript。相对导入使用 `.js` 或 `.mjs` 扩展名。类型检查是独立的开发步骤。

用 `await api.Skills.inspect("CodeMode")` 获取公共类型的文档 Library。对其他已授权的 Skill 调用 `inspect`，在对应库的 `exportedTypes` 按 `package.Skill.Type` 查找记录。`importedTypes` 使用相同的标识，第三方类型还带签名者、版本和摘要。TypeScript 的 `import ... as ...` 可为本地代码起别名。签名契约仍使用完整 Type Identifier。

以下文件由应用随附。

- [JavaScript 辅助函数](minirp://assets/minirp.library/sdk-runtime)
- [清单 JSON Schema](minirp://assets/minirp.library/schema)
- [本地 SDK 包信息](minirp://assets/minirp.library/sdk-package)

如果插件使用辅助函数，请打开 `sdk-runtime` 资产，通过已授权的 ContainerFS 和 Assets 接口把字节复制到 `lib/minirp-sdk.mjs`。使用 `.mjs` 入口时从 `./lib/minirp-sdk.mjs` 导入。内置模块没有外部依赖。

需要在本地检查 TypeScript 类型时，可在 `api.Storage.getContainerAssetURL('workspace', {})` 返回的工作区内使用 `api.Assets.openWrite`。把上述文件依次保存为 `index.js`、`manifest.schema.json`、`package.json`，放在项目的同一 SDK 目录下。类型检查文件应留在插件草稿之外。
