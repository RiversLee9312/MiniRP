# MiniRP 內建外掛 SDK

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · **繁體中文** · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · [Français](../../fr/plugins/sdk.md) · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->

在 `index.ts` 或 `index.mts` 模組中使用 TypeScript。外掛開發工具會在除錯和簽名時把草稿編譯成 JavaScript。相對匯入使用 `.js` 或 `.mjs` 副檔名。型別檢查是獨立的開發步驟。

從正在執行的應用讀取以下檔案，獲取型別、清單模板和輔助函式。

- [TypeScript 宣告](minirp://assets/minirp.library/sdk-types)
- [JavaScript 輔助函式](minirp://assets/minirp.library/sdk-runtime)
- [清單 JSON Schema](minirp://assets/minirp.library/schema)
- [本地 SDK 包資訊](minirp://assets/minirp.library/sdk-package)

如果外掛使用輔助函式，請開啟 `sdk-runtime` 資產，透過已授權的 ContainerFS 和 Assets 介面把位元組複製到 `lib/minirp-sdk.mjs`。使用 `.mjs` 入口時從 `./lib/minirp-sdk.mjs` 匯入。內建模組沒有外部依賴。

需要在本地檢查 TypeScript 型別時，可在 `api.Storage.getContainer('workspace')` 返回的工作區內使用 `api.Assets.write`。把上述檔案依次儲存為 `index.d.ts`、`index.js`、`manifest.schema.json`、`package.json`，放在專案的同一 SDK 目錄下。型別檢查檔案應留在外掛草稿之外。
