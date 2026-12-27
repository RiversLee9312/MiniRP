# 外掛與 Skill

公開能力一律使用標準 Skill。Skill 名用 PascalCase，Action、Hook 和參數用 camelCase。對 Skills 的能力有疑問時，務必用 `api.Skills.list()` 查找、啟用後用 `inspect(url)` 查看現行契約，再依簽名使用 `open(url)`。Agent 把清單傳回的 SkillURL 交給模型工具 `activateSkill`。外掛可直接探索獲授權的能力。Assets 在獲准的 Agent 中預設啟用。

## Ripgrep：搜尋與編輯

搜尋模式與 `find` 的長度為 1 至 1,048,576 個單位：文字以 UTF-16 程式碼單位計算，二進位以位元組計算。

使用 `await api.Ripgrep.search(options)` 和 `await api.Ripgrep.replace(options)`，且只能指定 `string`、`blob`、`asset` 或 `path` 其中一個來源。文字偏移按 UTF-16 代碼單元，二進位偏移按位元組計算。Blob 結果保留 MIME；Asset 與 PathURL 由宿主檢查授權。

處理大型一般檔案時，先搜尋字面值，再將傳回的 `start`、`end` 和 `version` 交給取代操作。ContainerFS 串流處理純範圍編輯，確認原檔案版本後才發佈。正規表示式搜尋與 `find` 取代仍需載入記憶體，一般檔案輸入上限為 128 MiB。編輯 `.library` 請使用記錄鍵和 JSON Pointer，損毀的資料庫無法當成文字編輯。

搜尋接受 `pattern`、`regex`、`caseSensitive`、`before`、`after`、`limit`、`offset` 和 `mode`。匹配包含 `start`、`end` 與擷取組；`mode: "files"` 回傳分頁的 `files` 和 `fileCount`。

每項編輯針對原始輸入：`{start,end,replace?,expect?}` 替換半開區間，起訖相等為插入，省略替換值為刪除。`{find,replace?,all?}` 預設要求恰好一次匹配；正規表示式編輯使用 `{find,regex:true,replace,all?}` 並支援 `$1`、`$<name>`、`$&` 和 `$$`。無效或衝突的編輯使預檢失敗；`dryRun` 不發布。目錄編輯先預檢全部目標，再逐檔原子提交；並發變更或中斷可能留下已提交檔案，錯誤會指出失敗的 PathURL。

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
    "name": "Reports",
    "description": "儲存並重新整理報告。",
    "important": "請勿將憑證寫入報告。",
    "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" },
    "access": { "plugins": ["protected"] },
    "service": { "type": "action", "href": "minirp://actions/example.reports/reports" }
  }]
}
```

每個公開服務只屬於一個 Skill。若服務只提供事件，介面只需宣告唯讀事件欄位。服務的存取規則由 Skill 的 `access` 統一指定。文件 Library 是公開資源，請勿寫入私密內容。

## 從舊版遷移

舊的 `skills[].exports`、`skills[].tools`、`agents` 與 `instructions` 無法發布。請將業務操作改為 TypeScript 服務方法，把角色移至 `access.agents`，並把操作步驟和參數說明寫入文件 Library。可直接依名稱呼叫方法，例如 `(await api.Skills.open({ type: "skill", href: "minirp://skills/example.minichat.roomstatus/Status" })).report({line:"已交班"})`。方法名稱只在目前的 Skill 中解析。

升級已安裝的簽署套件時，請保留原有的短 ID、套件名稱及簽署憑證。舊套件在升級前會維持停用。升級後，`api.Storage.getContainer("plugin", scope)` 首次存取曾使用舊 `db` API 的作用域時，會遷移該作用域的資料。透過 `api.ContainerFS` 開啟 `data.library`，在 `api.Library` 的 `entries` 倉庫中使用原有的鍵讀取及更新。遷移記錄包含 `content`、`revision` 及 `updatedAt`。宿主驗證結果後才切換，並保留舊資料庫供還原。`session`、`chat`、`room` 與 `preset` 由目前的呼叫情境決定。現有的 `state.library` 仍可同時開啟。

傳回授權資源時，在 `assetResults` 中列出會傳回 AssetURL 或 AssetURL 陣列的方法名稱。宿主驗證實際傳回的資源，傳入的資源只在目前呼叫期間開放。傳回仍開啟的外掛儲存檔案時，控制代碼必須同時具有 `read` 和 `ownership`。宿主在呼叫結束前將檔案內容複製成唯讀快照，目前的 Agent 可在七天內讀取。Media 或 Network 產生的暫存輸出也可以這種方式傳回。工作容器與宿主管理的檔案無法透過這種方式轉授。

顯示卡片時，`display` 以方法名稱為鍵，可設定在地化標題和參照唯讀卡片的 `presentation`。`assetResults` 和 `display` 都必須參照服務契約中已有的方法。原有的 `stateEntries` 與 `cards` 仍限制可用的狀態投影與卡片。

## 選擇可存取者

- `access.plugins` 支援 `private`、`protected`、`public` 和指定的 `{packageName, signer}`。簽署者是 64 位十六進位 SHA-256 憑證指紋。舊版 `*` 表示公開；`same-signer` 僅在雙方均未指定群組時沿用憑證比對，否則還須同組。
- `access.visibility` 再加一層限制：`private` 僅限自身，`protected` 需要相同可信群組，`public` 仍須符合角色或外掛授權、預設範圍及資源權限。
- 外掛 `groupId` 使用反向網域格式，預設為套件名稱。宿主驗證憑證指紋並拒絕異簽同組。預設也可宣告同格式群組，信任僅限該預設；預設以 UUID 隔離。複製預設或與外掛同名不會取得原群組權限。`base` 為保留值。
- 服務方法接收 `(input, api)`。`api.Harness.selfUUID` 和 `callerUUID` 區分目前主體與直接呼叫方；`execution` 和 `callerExecution` 區分執行。用 `await api.Harness.getCaller()` 或 `await api.Harness.getExecution(id)` 查詢本次或直接上游。巢狀呼叫不繼承更上游權限；UUID 不是憑證。
- `access.agents` 列出 Agent 角色。省略時，Agent 看不到此 Skill。只有角色相符且已啟用 Skill 的 Agent 才能使用。
- 兩組可搭配使用。執行環境也會檢查簽署、安裝狀態及預設作用域。傳遞 AssetURL 時仍須符合該資源的存取規則。

## 在外掛中探索及使用 Skill

服務將 Action 宣告為傳回 Promise 的方法，將資料流宣告為唯讀欄位。請從 SDK 明確匯入 `HookField`，它只有 `current()` 和 `next()`。SDK 的 Flow 轉接器實作標準非同步迭代協定。

宿主以串流搜尋文字字面值，支援大小寫、上下文和分頁；極長的上下文行仍需保留在記憶體中。正規表示式搜尋和取代仍受單次資源大小限制。正規表示式採用 JavaScript 風格語法；宿主與本機執行環境在部分邊界表示式上仍可能不同。

Harness 和內建外掛也遵循同一份契約。公開的 C# Action 與唯讀 `SkillHook<T>` 欄位由所屬 Skill 註冊。探索、繫結、派發、讀取和訂閱都依同一份已註冊契約檢查目前呼叫者的權限。快捷入口使用同一個已授權的服務 Stub。禁止用內部位址、手寫派發或特權繞過註冊與授權。

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    /** 儲存報告並傳回結果。 */
    report(input: { line: string }): Promise<{ line: string }>
    /** 儲存成功後發出最新一筆報告。 */
    readonly ready: HookField<{ line: string }>
}
```

發佈端外掛在 `globalThis.services.reports` 中實作 `report`。生產端透過自己的服務 URL 取得僅可寫入的 `StateSource<T>`，各欄位只可呼叫 `emit`。宿主接收狀態後就會完成 Promise，不等待消費端。

```ts
const service = {type:"action", href:"minirp://actions/example.reports/reports"} as const
const output = api.Hooks.source<Reports>(service)
await output.ready.emit({ line: "已交班" })
```

消費端外掛透過 `api.Actions.stub<Reports>(service)` 或 `await api.Skills.open<Reports>(skill.url)` 取得相同的 Stub。請使用 `async` 和 `await` 處理 Action 的結果和錯誤。

```ts
const reports = api.Actions.stub<Reports>(service)
const before = await reports.ready.current()
const update = reports.ready.next()
await reports.report({ line: "已交班" })
const after = await update
```

`current()` 讀取目前值。首次發出資料前會得到 `undefined`。`next()` 會等待呼叫後發出的新值。狀態依預設、外掛安裝實例和欄位隔離，僅儲存在記憶體。重新載入或重新啟動後會清空，需要保留時請寫入 Library。

## 選擇消費方式

```ts
for await (const report of api.Hooks.stateFlow(reports.ready)) {
    if (report.line === "已交班") break
}
```

- `stateFlow(field)` 提供 `current()`。第一次迭代讀取已有的狀態，之後合併相等的值。消費端過慢時只會收到最新狀態。
- `sharedFlow(field)` 從第一次要求下一個項目時開始接收新值，保留重複值且不重播目前狀態。每個迭代器獨立緩衝 64 個值，保留原順序與前綴；緩衝區已滿後若又有新值，迭代完緩衝的前綴後會拋出 `FlowGapError`（`code: "flow_gap"`、`needsResync: true`、`skipped` 為略過的數量）並關閉該迭代器，不會把缺口當作業務值 yield。`stateFlow` 仍只合併最新狀態。
- 用 `break` 或迭代器的 `return()` 結束消費。一次外掛呼叫或單次 `exec` 結束時，宿主會釋放剩餘的讀取端。熱流不會自行結束。

`current()` 查看最新狀態，首次發送前回傳 `undefined`。`next()` 等待新值，`api.Hooks.stateFlow(field)` 取得目前狀態和合併後的更新，`api.Hooks.sharedFlow(field)` 收集包含重複值的新事件。跨回合接收通知時，把主機支援的 Flow 交给 `api.Communications.subscribeFlow({flow})`，保留 `id` 並用 `unsubscribeFlow({id})` 取消。重新開啟同一工作階段時會恢復訂閱。新通知會請求喚醒 Agent，仍受暫停和權限限制。

```ts
const reports = await api.Skills.open({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const flow = api.Hooks.sharedFlow(reports.ready)
const {id} = await api.Communications.subscribeFlow({flow})
return id
```

Room 或 Preset Library 的 `Library.watch` Shared 訂閱遇到觀察歷史超出保留視窗、epoch 重設或歷史不連續時，Inbox 會收到僅含定位資訊的缺口通知：`kind: "gap"`、`needsResync: true`，`reason` 為 `"retention"`、`"epoch"` 或 `"discontinuity"`，不帶業務負載，`flows` Library 中也沒有該缺口的假值。宿主發出通知後會將該訂閱游標推進到目前修訂；呼叫端重新讀取目前 Library，再消費後續事件。Hook journal 的全域 `seq` 在不同來源之間跳號是正常現象，不會僅憑數字不連續誤報缺口。

## 區分參數與回傳值的變體

在同一個方法簽章中使用 2 至 32 個物件變體。各變體須有專屬的必填欄位，或共用一個必填欄位並為它指定不同的常值。

```ts
type Source = { string: string } | { blob: Blob } | { asset: AssetURL } | { path: PathURL }
type Result = { kind: "ok", size: number } | { kind: "error", message: string }
interface Inspector {
  inspect(input: Source): Promise<Result>
}
```

外掛與 Code Mode 使用相同契約。缺少必填欄位、混用變體或加入額外欄位都會遭拒。URL 僅標示資源類型，不授予權限。二進位內容直接傳入 Blob、Uint8Array 或 ArrayBuffer。

## 靜態訂閱

在接收外掛的 `actions.subscriptions` 中，將欄位 URL 對應到該套件宣告的 Action。欄位 URL 及契約可從文件 Library 的 `hooks/<欄位名>` 倉庫取得，範例中欄位的鍵為 `hooks/ready`。範例中的 `receive(input: {line: string}): Promise<void>` 屬於接收端的 `archive` 服務，需要自己的 Skill、存取規則與文件。基本型別與陣列以 `{value: T}` 傳給 Action。

```json
[{
  "source": {"type":"hook","href":"minirp://hooks/example.reports/ready"},
  "target": {"service":{ "type": "action", "href": "minirp://actions/example.reader/archive" },"method":"receive"}
}]
```

執行環境分別管理各外掛的投遞佇列、逾時與例外。發布靜態 Hook 通知前，會先為所有待投遞的監聽預留佇列位置；任一佇列已滿時，發布會在產生效果前失敗，呼叫端可據此重試，不再出現通知已被接受卻略過某個靜態訂閱的情況。訂閱不會替發布者增加 RPC 權限，也不會授予額外的 Asset 權限。

宿主生命週期事件也能透過 `actions.subscriptions` 對應到套件內傳回 `Promise<void>` 的 Action。例如將 `minirp://hooks/minirp.app/chat-loaded` 對應至 `observe(input: {name: string})`。宿主依目前的預設作用域和權限選出可存取的欄位，再根據處理方法的參數投遞。原有的 `hooks` 資訊清單繫結仍可用於本機回呼。同一個事件有兩種繫結時，優先採用具型別的訂閱。

## 按需閱讀文件

文件 Library 使用四個倉庫：`documentation/root` 提供非空使用說明；`actions/<方法名>`、`hooks/<欄位名>`（不帶 `event:` 前綴）和 `properties/<屬性名>` 分別保存 Action、Hook 與本機唯讀屬性的說明和契約。作者補充 `description`、可選 `usage` 和字串陣列 `examples`；發佈時打包器從編譯後的 TypeScript 服務寫入契約欄位，並拒絕缺少、多餘、改名或不一致的記錄。v3 不讀取舊的 `methods` 倉庫。

```ts
await using doc = await api.Library.read(skill.documentation)
return await doc.get("actions", "report")
```

使用 `await using` 管理 Library 範圍。讀取用 `api.Library.read(url)`，編輯用 `api.Library.transform(url)`，離開範圍時 `await using` 自動呼叫 `finish()`，提交成功的編輯。Library 操作失敗時復原交易。URL 可從 `api.Storage.getLibrary(kind, scope)` 或文件參照取得，主機會在使用時重新檢查權限。

參閱[內建 Skill 索引](host-skills.md)、[檔案與 Library](library.md)及[打包與驗簽](packaging.md)。

<!-- doc-languages -->
[简体中文](../../../plugins/foundations.md) · **繁體中文** · [English](../../en/plugins/foundations.md) · [日本語](../../ja/plugins/foundations.md) · [한국어](../../ko/plugins/foundations.md) · [Español](../../es/plugins/foundations.md) · [Français](../../fr/plugins/foundations.md) · [Deutsch](../../de/plugins/foundations.md)
<!-- /doc-languages -->
