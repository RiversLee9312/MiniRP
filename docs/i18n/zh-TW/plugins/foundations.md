# 外掛與 Skill

## 從一次呼叫開始

以 TypeScript 開發外掛，發布時編譯為 JavaScript。Agent 在 Code Mode 中透過 PsychoScript 呼叫已啟用的 Skill。兩種呼叫端共用同一份服務契約。

每項公開能力都由 Skill 匯出。外掛可以註冊內部處理函式與事件來源。其他外掛必須通過匯出該能力的 Skill 的存取檢查，才能呼叫或訂閱。知道 URL 不會取得權限。

## 宣告只供外掛呼叫的 Skill

在 `manifest.library` 中編輯 `manifest` 倉庫的 `root` 記錄。以下片段省略外掛身分及進入點，範例的套件名稱為 `example.reports`。

```json
{
  "actions": {
    "services": { "reports": { "source": "index.ts", "interface": "Reports" } }
  },
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "accessibility": "public", "mimeType": "application/vnd.sqlite3"
  }],
  "skills": [{
    "name": "reports",
    "description": "儲存並重新整理報告。",
    "important": "請勿將憑證寫入報告。",
    "documentation": "minirp://assets/example.reports/guide",
    "access": { "plugins": ["same-signer"] },
    "service": "minirp://actions/example.reports/reports"
  }]
}
```

每個公開服務只屬於一個 Skill。若服務只提供事件，介面只需宣告唯讀事件欄位。服務的存取規則由 Skill 的 `access` 統一指定。文件 Library 是公開資源，請勿寫入私密內容。

## 從舊版遷移

舊的 `skills[].exports`、`skills[].tools`、`agents` 與 `instructions` 無法發布。請將業務操作改為 TypeScript 服務方法，把角色移至 `access.agents`，並把操作步驟和參數說明寫入文件 Library。可直接依名稱呼叫方法，例如 `skills["room-status-status"].report({line:"已交班"})`。方法名稱只在目前的 Skill 中解析。

升級已安裝的簽署套件時，請保留原有的短 ID、套件名稱及簽署憑證。舊套件在升級前會維持停用。升級後，`storage.plugin(scope)` 首次存取曾使用舊 `db` API 的作用域時，會遷移該作用域的資料。透過 `containerFS` 開啟 `data.library`，在 `library` 的 `entries` 倉庫中使用原有的鍵讀取及更新。遷移記錄包含 `content`、`revision` 及 `updatedAt`。宿主驗證結果後才切換，並保留舊資料庫供還原。`session`、`chat`、`room` 與 `preset` 由目前的呼叫情境決定。現有的 `state.library` 仍可同時開啟。

傳回授權資源時，在 `assetResults` 中列出會傳回 AssetURL 或 AssetURL 陣列的方法名稱。宿主驗證實際傳回的資源，傳入的資源只在目前呼叫期間開放。傳回仍開啟的外掛儲存檔案時，控制代碼必須同時具有 `read` 和 `ownership`。宿主在呼叫結束前將檔案內容複製成唯讀快照，目前的 Agent 可在七天內讀取。Media 或 Network 產生的暫存輸出也可以這種方式傳回。工作容器與宿主管理的檔案無法透過這種方式轉授。

顯示卡片時，`display` 以方法名稱為鍵，可設定在地化標題和參照唯讀卡片的 `presentation`。`assetResults` 和 `display` 都必須參照服務契約中已有的方法。原有的 `stateEntries` 與 `cards` 仍限制可用的狀態投影與卡片。

## 選擇可存取者

- `access.plugins` 支援 `"same-signer"`、指定的 `{packageName, signer}` 以及明確的 `"*"`。簽署指紋是 64 位十六進位的 SHA-256 值。
- `access.agents` 列出 Agent 角色。省略時，Agent 看不到此 Skill。只有角色相符且已啟用 Skill 的 Agent 才能使用。
- 兩組可搭配使用。執行環境也會檢查簽署、安裝狀態及預設作用域。傳遞 AssetURL 時仍須符合該資源的存取規則。

## 在外掛中探索及使用 Skill

服務將 Action 宣告為傳回 Promise 的方法，將資料流宣告為唯讀欄位。請從 SDK 明確匯入 `AsyncIterable`，它只有 `current()` 和 `next()`。SDK 的 Flow 轉接器實作標準非同步迭代協定。

```ts
import type { AsyncIterable } from "@minirp/plugin-sdk"

interface Reports {
    /** 儲存報告並傳回結果。 */
    report(input: { line: string }): Promise<{ line: string }>
    /** 儲存成功後發出最新一筆報告。 */
    readonly ready: AsyncIterable<{ line: string }>
}
```

發佈端外掛在 `globalThis.services.reports` 中實作 `report`。生產端透過自己的服務 URL 取得僅可寫入的 `StateSource<T>`，各欄位只可呼叫 `emit`。宿主接收狀態後就會完成 Promise，不等待消費端。

```ts
const service = "minirp://actions/example.reports/reports"
const output = api.hooks.source<Reports>(service)
await output.ready.emit({ line: "已交班" })
```

消費端外掛透過 `api.actions.stub<Reports>(service)` 或 `await api.skills.open<Reports>(skill.url)` 取得相同的 Stub。請使用 `async` 和 `await` 處理 Action 的結果和錯誤。

```ts
const reports = api.actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "已交班" })
const after = await update
```

`current()` 讀取目前值。首次發出資料前會得到 `undefined`。`next()` 會等待呼叫後發出的新值。狀態依預設、外掛安裝實例和欄位隔離，僅儲存在記憶體。重新載入或重新啟動後會清空，需要保留時請寫入 Library。

## 選擇消費方式

```ts
for await (const report of api.hooks.stateFlow(reports.ready)) {
    if (report.line === "已交班") break
}
```

- `stateFlow(field)` 提供 `current()`。第一次迭代讀取已有的狀態，之後合併相等的值。消費端過慢時只會收到最新狀態。
- `sharedFlow(field)` 從第一次要求下一個項目時開始接收新值，保留重複值且不重播目前狀態。每個迭代器獨立緩衝 64 個值，溢位時捨棄最早的值。
- 用 `break` 或迭代器的 `return()` 結束消費。一次外掛呼叫或單次 `exec` 結束時，宿主會釋放剩餘的讀取端。熱流不會自行結束。

Agent 啟用 Skill 後使用相同的 Stub 和欄位。在 Code Mode 中使用 `hooks.stateFlow` 和 `hooks.sharedFlow`。若要跨回合接收通知，透過 communications Skill 明確訂閱或取消訂閱。通知記錄和目前的狀態分開管理。

```ts
const info = await inspect_skill("example-reports")
const reports = actions.stub(info.service)
await hooks.watch(reports.ready)
// 若要取消訂閱，呼叫 await hooks.unwatch(reports.ready)
```

## 靜態訂閱

在接收外掛的 `actions.subscriptions` 中，將欄位 URL 對應到該套件宣告的 Action。服務名稱及欄位 URL 可從文件 Library 的 `methods` 倉庫取得，範例中欄位的鍵為 `event:ready`。範例中的 `receive(input: {line: string}): Promise<void>` 屬於接收端的 `archive` 服務，需要自己的 Skill、存取規則與文件。基本型別與陣列以 `{value: T}` 傳給 Action。

```json
{
  "minirp://hooks/example.reports/ready": {
    "service": "minirp://actions/example.reader/archive",
    "method": "receive"
  }
}
```

執行環境分別管理各外掛的投遞佇列、逾時與例外。佇列滿時略過這次靜態投遞。訂閱不會替發布者增加 RPC 權限，也不會授予額外的 Asset 權限。

宿主生命週期事件也能透過 `actions.subscriptions` 對應到套件內傳回 `Promise<void>` 的 Action。例如將 `minirp://hooks/minirp.app/chat-loaded` 對應至 `observe(input: {name: string})`。宿主依目前的預設作用域和權限選出可存取的欄位，再根據處理方法的參數投遞。原有的 `hooks` 資訊清單繫結仍可用於本機回呼。同一個事件有兩種繫結時，優先採用具型別的訂閱。

## 按需閱讀文件

文件 Library 必須在 `documentation` 倉庫的 `root` 記錄中提供非空的文字說明，例如 `{"body":"重新整理後，ready 事件會通知訂閱者。"}`。請在這個 Library 中提供用法、限制及範例。發布時，宿主將 TypeScript 介面、JSDoc 和 Hook 參照寫入簽署副本的 `methods` 倉庫，保留作者建立的其他倉庫。請將 `methods` 留給編譯器。RPC 依方法名稱查詢，Hook 依 `event:ready` 等鍵查詢。

```ts
const doc = await api.library.open(skill.documentation)
try {
    return await doc.transaction("methods", "readonly", tx => tx.objectStore("methods").get("report"))
} finally {
    await doc.close()
}
```

Agent 先呼叫 `activate_skill`，再於下一次 `exec` 用 `await inspect_skill(id)` 取得文件 URL。使用 `skills.library.transaction` 讀取所需的記錄。只有 skill-management 與 codemode 這兩個中介 Skill 提供模型工具。

參閱[內建 Skill 索引](host-skills.md)、[檔案與 Library](library.md)及[打包與驗簽](packaging.md)。

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · **繁體中文** · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
