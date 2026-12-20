# MiniRP 內建外掛 SDK

<!-- doc-languages -->
[简体中文](../../../plugins/sdk.md) · **繁體中文** · [English](../../en/plugins/sdk.md) · [日本語](../../ja/plugins/sdk.md) · [한국어](../../ko/plugins/sdk.md) · [Español](../../es/plugins/sdk.md) · [Français](../../fr/plugins/sdk.md) · [Deutsch](../../de/plugins/sdk.md)
<!-- /doc-languages -->

每個需要時間的操作都必須提供等待最終結果的 Promise。預設在完成時兌現，失敗或取消時拒絕。背景操作若先傳回收據，必須提供以任務 ID 等待結果的方法，說明如何取消、重複等待及處理已結束的任務。進度 Hook 僅用來顯示進度。不要讓 Agent 反覆查詢狀態。

Queued operations return `request`. Use `api.Sessions.watchCommand({request})` to observe progress, `waitCommand({request})` for the terminal result, and `cancelCommand({request})` to request cancellation. Workspace command callbacks cannot wait on their own queue. The command can continue after collection or waiting ends.

在 `index.ts` 或 `index.mts` 模組中使用 TypeScript。外掛開發工具會在除錯和簽名時把草稿編譯成 JavaScript。相對匯入使用 `.js` 或 `.mjs` 副檔名。型別檢查是獨立的開發步驟。

從正在執行的應用讀取以下檔案，獲取型別、清單模板和輔助函式。

- [TypeScript 宣告](minirp://assets/minirp.library/sdk-types)
- [JavaScript 輔助函式](minirp://assets/minirp.library/sdk-runtime)
- [清單 JSON Schema](minirp://assets/minirp.library/schema)
- [本地 SDK 包資訊](minirp://assets/minirp.library/sdk-package)

如果外掛使用輔助函式，請開啟 `sdk-runtime` 資產，透過已授權的 ContainerFS 和 Assets 介面把位元組複製到 `lib/minirp-sdk.mjs`。使用 `.mjs` 入口時從 `./lib/minirp-sdk.mjs` 匯入。內建模組沒有外部依賴。

需要在本地檢查 TypeScript 型別時，可在 `api.Storage.getContainer('workspace')` 返回的工作區內使用 `api.Assets.openWrite`。把上述檔案依次儲存為 `index.d.ts`、`index.js`、`manifest.schema.json`、`package.json`，放在專案的同一 SDK 目錄下。型別檢查檔案應留在外掛草稿之外。
