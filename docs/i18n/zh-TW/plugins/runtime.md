<a id="topic-1"></a>

# 執行時、清單與事件

在外掛 Action 和 Code Mode 中，Promise 在同一次 Execution 中完成。主機持有 `AbortController`，以唯讀 `api.Harness.signal` 提供 `AbortSignal`，C# 接收 `CancellationToken`。一般 Action 回傳 `Promise<Result>`。進度 Action 用 `async *` 實作， Skill 介面聲明 `AsyncIterable<Progress>`，主機按需拉取並逐項驗證。生命週期從標準 Hooks Skill 的唯讀 `onXxx` 欄位發送，本套件回呼用 `{handler}` 綁定。

清單及 API 的結構化 URL 採用 `{type, href}`，優先保留 API 傳回的 URL 物件。SDK 的 `parseURL(text, type)` 會驗證純文字 URL。聊天內容、Markdown 連結和命令文字仍是文字，主機另外檢查資源權限。打包器會為簽署清單寫入 `skillContractVersion: 5`。

<!-- doc-languages -->
[简体中文](../../../plugins/runtime.md) · **繁體中文** · [English](../../en/plugins/runtime.md) · [日本語](../../ja/plugins/runtime.md) · [한국어](../../ko/plugins/runtime.md) · [Español](../../es/plugins/runtime.md) · [Français](../../fr/plugins/runtime.md) · [Deutsch](../../de/plugins/runtime.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 生命週期與執行

內建的 `base` 外掛隨 MiniRP 釋出，提供應用設定、預設建立引導和開放原始碼授權條款頁。

- 啟動時宿主載入已安裝包，驗證簽名，隨後向啟用的外掛投遞 `app.ready`。內建外掛隨應用釋出，擁有保留身分。啟用的外掛在手動安裝、更新或由 PresetAgent 透過 `PluginDev` 發佈後收到 `plugin.enabled`，重新啟用時也會收到該事件。如果目前預設在允許的範圍內，事件會使用它的上下文。限定預設的外掛沒有匹配上下文時，宿主會使用一個允許的預設。作用域為空時，啟用事件可以執行，但無法存取工作區。停用、更新和解除安裝都會取消舊例項的呼叫、關閉它的 Asset 控制代碼並拒絕它仍在排隊的 Harness 寫入。已提交的資料按包名和憑證指紋保留。停用狀態由宿主持久化，簽名包仍可匯出。目前沒有解除安裝 Hook。
- 每個已載入外掛按需建立一個 V8 isolate。入口指令碼每次 isolate 初始化執行一次，定義 `globalThis.handlers`。同一 isolate 內可以複用全域快取和記憶體狀態，升級、解除安裝、應用退出或 isolate 因異常重建時會丟失它們。
- 每個外掛有獨立且有界的事件佇列。普通 Hook 和 Actions 按入隊順序執行。技能工具、附件處理和動態資源由各自的呼叫方等待，可以在同一 isolate 內和普通 Hook 交錯執行。每次呼叫擁有自己的參數、環境和待完成 Promise。單次 V8 執行仍是單執行緒，兩個呼叫可在 `await` 邊界交錯。
- V8 步驟和宿主 I/O 在背景執行。一個外掛等待模型、檔案選擇或網路時，別的外掛照常接收事件。動態資源在首次拉取時執行。開啟的 Asset 控制代碼 5 分鐘後過期。單次 V8 步驟和 JS 清理均有 2 秒執行限制。取消宿主 I/O 後，宿主會清理對應呼叫。同一個 isolate 上的 V8 執行如果被中斷、超時或未能完成清理，宿主會關閉它並在下一次呼叫時重新載入入口指令碼。獨立 isolate 繼續執行。佇列容量為 128。靜態 Hook 訂閱會在發布前預留佇列位置，佇列已滿時發布失敗而不會默默略過；宿主流式事件在佇列滿時仍可能被丟棄，Actions 有明確的接受回傳結果。
- JavaScript 基線是 ECMAScript 2022，宿主提供 WHATWG Streams。可以用原生 `Uint8Array`、`ArrayBuffer`、`DataView` 和 Promise。執行環境是內嵌 V8，可用能力以本文所列為準。HTTP、檔案選擇、模型和持久化透過各自的宿主 API 完成。

<a id="topic-3"></a>

### Web Crypto

外掛可直接使用全域 `crypto`，包括入口指令碼同步初始化時。取得隨機數和加密運算無需額外清單權限。

- `crypto.getRandomValues(view)` 同步使用平台安全隨機源填充整數型別的 TypedArray，返回同一個檢視。每次最多 65,536 位元組。
- `crypto.randomUUID()` 同步返回隨機 UUID v4。
- `crypto.subtle` 提供非同步摘要、金鑰生成與匯入匯出、加密解密、簽名驗籤、金鑰派生、包裝和解包。桌面使用隨包的 Node.js 提供器，Android 使用系統 WebView 的原生 Web Crypto。演算法和實驗擴充套件取決於平台提供器。可參考 [Web Crypto 規範](https://www.w3.org/TR/webcrypto/) 和 [Node.js Web Crypto 演算法表](https://nodejs.org/dist/latest-v24.x/docs/api/webcrypto.html)。

`CryptoKey` 可在同一外掛 isolate 的後續呼叫中繼續使用。只有允許匯出的金鑰可以用 `exportKey` 匯出後再持久化。外掛解除安裝、停用或執行環境重建時，記憶體金鑰會隨 isolate 釋放。TypeScript 專案可用 `DOM` 型別庫取得標準 `Crypto` 和 `CryptoKey` 型別。

```js
const bytes = Uint8Array.of(97, 98, 99);
const digest = await crypto.subtle.digest("SHA-256", bytes);
const nonce = crypto.getRandomValues(new Uint8Array(12));
```

<a id="topic-4"></a>

## 清單

`manifest.library` 位於 ZIP 根目錄，UTF-8 編碼，只讀，由包簽名覆蓋。完整範例見 [範例清單](../../../../examples/stream-assets/plugin/manifest.jsonl)。

| 欄位 | 型別和含義 |
| --- | --- |
| `id` | 宿主 UI、外掛指令和技能工具字首使用的短 ID。小寫字母開頭，允許小寫字母、數字、連字元和下劃線，至多 48 字元。 |
| `packageName` | 用於 URL 與簽署身分的套件名稱。使用 1 至 150 個 ASCII 小寫字母、數字或點，首尾須為字母或數字。保留名稱見[公開名稱](foundations.md#公開名稱)。 |
| `name` | 安裝介面顯示的名稱，1–120 字元。 |
| `apiVersion` | 宿主契約版本，目前為 `2`。 |
| `entry` | ZIP 內的 UTF-8 入口路徑。`.js` 是單指令碼，最大 2 MiB。`.mjs` 是 ES 模組入口，包內 `.js` 和 `.mjs` 檔案合計至多 2 MiB。 |
| `permissions` | `harness.read`, `harness.write`, `http`, `model`, `picker`, `secrets`, `workspace.execute` |
| `network` | 使用 HTTP 時列出精確 HTTP(S) origin，例如 `{type:"web", href:"https://example.com/"}`。路徑、萬用字元和自動重定向不參與授權。 |
| `actions` | `handlers` · `subscriptions: [{source: HookURL, target: {skill: SkillURL, method: string}}]` |
| `hooks` | `{source: HookURL, target: {handler: string}}[]` |
| `roomLoading` | 可選。宣告群像角色的準備進度上限。 |
| `assets` | 資源宣告陣列，詳見 Assets。 |
| `skills` | `AssetURL[]` · 每個 Skill 對應同一套件中的一個公開唯讀 Library。`manifest.skills` 只列出這些 Library 的 AssetURL。每個 Library 都要建立六張表。 |
| `stateEntries` | 外掛維護的結構化狀態宣告，可按角色技能投影為會話 DB 的只讀項。 |
| `dependencies` | `string[]` · 選填的執行階段相依套件名稱陣列。 |
| `attachments` | 附件型別宣告陣列。 |
| `settings` | 設定節點陣列。 |
| `i18n` | 可選。按語言覆蓋清單中已宣告的可翻譯文字。 |

宿主透過 `handlers[exportName](event, api)` 呼叫本機回呼，可傳回 Promise。本機註冊包含附件和動態 Asset 處理函式。靜態訂閱呼叫接收套件的 Skill 所匯出的具型別 Action。

舊版 `actions.handlers` 將 `show-count` 等處理函式 ID 對應至 `globalThis.handlers` 的 JavaScript 名稱，例如 `showCount`。名稱最多 64 個 ASCII 字母、數字、`_` 或 `$`。處理函式的第二個參數為 `api`。具型別 Skill 和 Hook 欄位請參閱[外掛與 Skill](foundations.md)。

模組在各自的 isolate 中按包內路徑載入。同一檔案在一個 isolate 中只求值一次，入口負責將回呼登記到 `globalThis.handlers`。使用靜態 `import` 和 `export`，用 `./` 或 `../` 指向同一簽名包內的 `.js` 或 `.mjs` 檔案，保留副檔名和大小寫。包外依賴可在本地打包進輸出。模組頂層用於同步初始化，非同步宿主 API 放在回呼裡呼叫。見[多檔案 JavaScript](getting-started.md#topic-4)。

`api.environment` 是呼叫時的只讀快照，可能含有 `locale`、`session`、`room`、`chat`、`preset`、`agent` 和群像角色 `participant`。無上下文的欄位可能為 `null` 或缺失，例如 `app.ready` 沒有會話。普通會話的 Chat 和 Room 使用同一個 UUID。群像的 Env 會話屬於 Room，每個角色的 Chat 和 Search 會話也儲存在 Room 內，事件的 `chat` 則指目前發生互動的那條 Chat。Preset 會話按預設共享，Fetch 和臨時智能體按任務建立會話。作用域詳見 [資料庫與狀態](state.md)。

使用者可在外掛管理中設定預設作用域。第三方外掛預設在所有預設中執行，可僅啟用所選預設，也可排除所選預設。僅啟用所選預設時，外掛也會跳過無預設上下文的事件。排除模式仍接收無預設上下文的事件。內建外掛固定為全域。宿主儲存此配置，簽名包及其 `manifest.library` 保持只讀。

作用域適用於事件、技能、附件、設定和透過 URL 呼叫的 Hook 與 Asset。外掛使用 Harness API 顯式指定預設時，宿主也檢查目標預設。`api.Storage.getLibraryAssetURL("sessions", {view: "presets"})` 按作用域分頁。預設刪除後，外掛的作用域不會自動擴大。

<a id="topic-5"></a>

### 群像準備進度

在簽名清單中寫入以下配置。鍵是預設裡的角色 ID，值是該角色從 0 開始的整數進度上限。

```json
{
  "roomLoading": {
    "progress": { "ada": 7, "bryn": 10 }
  }
}
```

宿主在開啟群像房間時讀取已啟用且對目前預設生效的外掛清單。只計入房間已有的角色。同一角色在多個外掛中宣告的上限相加。角色只能用 `api.RoomLoading.roomProgress({progress})` 上報本輪自己的進度，上報值可以持平或增加。角色回報各自的進度上限時即完成準備。外掛未宣告上限的角色用 `api.RoomLoading.roomProgress({percent})` 回報，滿進度是 100。角色自行決定何時回報進度。預設有開場指令時，角色須完成開場再報滿。房間進度按各角色回報值之和除以各角色上限之和計算。上例中，Ada 報 3、Bryn 報 5，房間進度為 `(3 + 5) / 17`。

有有效宣告時，未宣告的角色仍會確認就緒。房間會等所有角色就緒且開場結束後開放。如果沒有匹配的宣告，沿用每個角色、每個開場等權的進度計算。

<a id="topic-6"></a>

## 本地化

在清單中保留源文案，將翻譯放在 `i18n.locales` 裡。每項使用區分大小寫的 RFC 6901 JSON Pointer，陣列下標從 0 開始。指標的路徑片段用 `~1` 表示斜槓，用 `~0` 表示波浪號。以下片段來自 [房間值班狀態範例](../../../../examples/room-status/plugin/manifest.jsonl)。

```json
{
  "i18n": {
    "defaultLocale": "en",
    "locales": {
      "zh-Hans": {
        "/name": "房间值班状态",
        "/settings/0/title": "房间值班状态",
        "/settings/0/items/0/markdown": "记录每个房间最近一次核实的值班状态。",
        "/cards/0/title": "值班状态"
      }
    }
  }
}
```

宿主只接受指向已有字串欄位的指標。`i18n.locales` 至少有一份非空字典。每條譯文須包含非空白字元，並滿足目標欄位的長度限制。支援以下欄位。

- 頂層 `name` 和 `description`。
- 附件型別的 `name` 和 `description`，卡片的 `title` 與 `labels` 中的各項文案，狀態條目的 `description`。
- 任意層級設定節點的 `title`、`description`、內聯 `markdown`，以及選項的 `title`。
- 技能的 `title`、`description`、`instructions`，工具的 `title`、`description`，以及工具參數 JSON Schema 各級子 schema 的 `title`、`description`、`markdownDescription`。例如 `/skills/0/display/report/title` 翻譯第一個工具的顯示名稱。

識別符號、權限、URL、選項值、模式約束、程式和獨立 Asset 內容沿用清單原值。在 [OpenUI 卡片](state.md#topic-4)中引用 `$title` 和 `$labels`，或將執行時翻譯寫入卡片資料。

語言標籤用 BCP 47（最多 128 個字元），比對忽略大小寫。每個欄位依次嘗試請求的完整標籤及其父標籤、MiniRP 介面語言別名、`defaultLocale` 及其父標籤、清單源文案。例如 `zh-TW`、`zh-HK` 和 `zh-MO` 可回退到 `zh-Hant`，`zh-CN` 和 `zh` 可回退到 `zh-Hans`，`pt-PT` 和 `pt` 可回退到 `pt-BR`。中文標籤已指定簡繁文字時，以指定文字為準。帶擴充套件的 `en-US-u-ca-gregory` 依次嘗試 `en-US-u-ca`、`en-US`、`en`。空缺或無效的請求語言從預設語言開始。若節點仍使用舊的 `titles` 對映，宿主先採用新字典中命中的設定標題，再按原方式查 `titles` 和源標題。切換介面語言後宿主按新語言重新解析這些文字，簽名清單保持原樣。

<a id="topic-7"></a>

### 在處理器中翻譯文字

每次回呼從 `api.environment.locale` 讀取語言。設定和 Action 使用宿主介面語言，智能體呼叫優先使用本次回合的語言，繼而使用最近儲存的會話或介面語言，最後使用英語。啟動事件和舊宿主的語言可能為空或缺失。可在 isolate 內複用字典，翻譯在每次需要文字時執行。

JavaScript SDK 的 `defineI18n` 用於執行時生成的通知、錯誤和卡片文字。將 SDK 隨應用程式碼打包後呼叫。`getLocale(api, fallback?)` 讀取目前回呼的語言，缺失或無效時使用所給語言，省略時用英語。在生成清單時可用 `localePointer("cards", 0, "labels", "status")` 構造翻譯路徑並處理字元轉義。

```js
import { defineI18n, getLocale } from "@minirp/plugin-sdk";

const t = defineI18n({
    defaultLocale: "en",
    locales: {
        en: { progress: "{1} of {2} rooms checked" },
        "zh-Hans": { progress: "共 {2} 个房间，已检查 {1} 个" },
    },
});

globalThis.handlers = {
    async report(event, api) {
        return { message: t(getLocale(api), "progress", 2, 5) };
    },
};
```

執行時按同樣的語言順序逐鍵匹配。缺失或空白譯文繼續回退，最終使用可選 `source` 字典的原文或鍵本身。空鍵或全空白鍵回傳空字串。編號佔位符從 `{1}` 開始，允許重排和重複。缺失、`null` 或 `undefined` 參數保留對應占位符。數值和布林值按字串插入。插入的文字保持原樣，在將結果放進 HTML、Markdown 或 OpenUI 程式碼時，應用相應格式的轉義。

<a id="topic-8"></a>

## 宿主事件

宿主事件均含 `name`。聊天、工具等事件的詳細 payload 需要 `harness.read`。沒有該權限時仍能得到名稱及環境。應用保留的權限和事件用在內建擴充套件中。

| 名稱 | 觸發時機和主要載荷 |
| --- | --- |
| `onAppReady` | 外掛載入完成。無聊天上下文。 |
| `onPluginEnabled` | 啟用的包成功安裝、更新，或使用者重新啟用本包。 |
| `onPluginCommand` | 使用者在 Android 或桌面 WebUI 的外掛詳細資訊中點按「執行」。 |
| `onChatLoaded` | 開啟普通聊天或群像 Room 中的一條 Chat。群像提供 `room`、`chat` 和 `preset`。 |
| `onRoomLoaded` | 群像 Room 已準備完成並可進入各場景。提供 `room`、`preset`、`chats` 和 `config`。 |
| `onChatChanged` | 開啟首頁或切換預設，`preset`、`config`。 |
| `onChatTitle` | 標題生成或更新，`id`、`name`。 |
| `onRoomTitle` | 群像 Room 的標題生成或更新，`id`、`preset`、`name`。 |
| `onLibraryChanged` | 會話或預設目錄變化，可能有 `preset`。 |
| `onPresetChanged` | 目前預設配置變更，`config`。 |
| `onPresetCreated` | 預設建檔後。事件環境帶新預設 ID。擁有 `harness.read` 時還可讀取 `preset` 和 `title`。 |
| `onMessageUser` | 使用者訊息已寫入，`agent`、`block`、`text`，可附檢查點或附件。 |
| `onMessageSystem` | 系統訊息已寫入，`agent`、`block`、`text`。 |
| `onMessageCompleted` | 智能體完成回覆，`agent`、`text`。 |
| `onTurnStarted` | 開始一次模型請求，`agent`、`block`。 |
| `onTurnDelta` | 流式正文增量，`block`、`text`。 |
| `onTurnFinished` | 模型請求結束，`agent`、`block`、`interrupted`。 |
| `onTurnCancelled` | 工作區操作取消，可含 `request`。 |
| `onToolStarted` | 工具執行開始，`agent`、`block`、`name`（事件名覆蓋原欄位）、`arguments`。 |
| `onToolFinished` | 工具結束，`agent`、`block`、`text`。 |
| `onContextCompacted` | 智能體歷史完成壓縮。 |
| `onWorldChanged` | Room 世界狀態已儲存，`calendar` 為 `{mode,date}`。由 Harness 日期寫入觸發時，`request` 與排隊結果對應。 |
| `onSkillActivated` | 模型首次透過 `activateSkill` 顯式啟用 Skill。獲准 `harness.read` 時，承載資料包含 `agent` 和類型為 SkillURL 的 `skill`。 |
| `onSettingsChanged` | 本包設定儲存，`key`、`value`。 |

模型回合與工具生命週期，以及 Skill 啟用，均透過標準 `Hooks` 發送。預設啟用與工作階段恢復的啟用不會重複產生 `onSkillActivated`。若 OpenUI 已因卡片預設啟用，首次顯式啟用其串流模式也會觸發此 Hook。

附件處理和動態資源透過各自的本套件回呼宣告投遞，事件名稱為 `attachment.process` 和 `asset.requested`。

可監聽 Asset 的 `asset.changed` 透過 Actions 訂閱路由投遞。參見 [監聽 Asset 變更](actions-assets.md#topic-5)。
