<a id="topic-1"></a>

# 開始開發外掛

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · **繁體中文** · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## PluginAgent 第一次接手草稿

假設委派要求是「讓角色能報告值班狀態」。先選一個看得見的結果，例如輸入「已交班」後，狀態卡顯示「已交班」。圍繞這一次操作查文件、改原始碼和測試。遇到欄位或行為不確定，先查一段原文，再用一個輸入試出來。

1. **查契約。** 呼叫 `activate_skill({"name":"plugin-docs"})`。從下次模型請求開始即可使用 `plugin_docs`。例如用 `{"topic":"schema","query":"stateEntries","length":1000}` 查清單欄位，用 `{"topic":"state","query":"state.set","length":1000}` 查狀態更新。返回的 `next_offset` 可作為下次的 `offset`，繼續讀時保留 `topic`、省略 `query`。`found:false` 表示未找到這串文字，可換欄位名或主題。
2. **開啟分配給你的原始碼。** 啟用 `plugin-dev`，呼叫 `plugin_file_list({})`。新草稿已有 `manifest.json` 和 `index.js`，結果為每個包內路徑給出一個 Asset URL。啟用 `assets`，用 `grep` 傳入原樣的 `url`、`pattern:"^"` 和較小的 `limit` 讀檔案。再用 `text_edit` 對照讀到的 `old_string` 替換為 `new_string`。保留宿主分配的 `id`、`packageName` 和 `presetId`。每次除錯和釋出都會讀取關聯 Asset 的最新內容。
3. **先跑一個 Action。** Action 是外掛用 URL 標識的處理函式。下面是值班範例的兩個清單欄位。把它們合入草稿的 `manifest.json`，保留原來的身分和入口欄位。將範例中的 `<packageName>` 換為本專案的包名。`agents` 指定 ChatAgent 可啟用這個技能，`parameters` 描述它可以傳給工具的參數。

   ```json
   {
     "actions": { "handlers": { "report": "report" } },
     "skills": [{
       "name": "duty",
       "description": "报告值班状态",
       "agents": ["chat"],
       "tools": [{
         "name": "report",
         "description": "提交一条值班状态",
         "parameters": {
           "type": "object",
           "properties": { "line": { "type": "string" } },
           "required": ["line"]
         },
         "handler": "minirp://actions/<packageName>/hooks/report"
       }]
     }]
   }
   ```

   在新草稿 `index.js` 已有的 `globalThis.handlers = {};` 後新增處理器。

   ```js
   globalThis.handlers.report = function (event) {
       const line = String(event.arguments?.line ?? "").trim();
       if (!line) throw new Error("请填写值班状态");
       return { line };
   };
   ```

   啟用 `plugin-dev`，呼叫 `plugin_debug`。將下面 URL 中的 `<packageName>` 替換成剛讀到的包名，`report` 對應清單的對映鍵。

   ```json
   {
     "handler": "minirp://actions/<packageName>/hooks/report",
     "event": { "arguments": { "line": " 已交班 " } }
   }
   ```

   預期得到 `{"ok":true,"result":{"line":"已交班"}}`。把輸入改成一個空格，應看到「請填寫值班狀態」。按實際回傳值或錯誤修正，重跑同一輸入。工具只傳 `{}` 時只會載入指令碼。要查實際聊天中的工具呼叫契約，用 `topic:"api", query:"skill.tool"`。
4. **串接實際功能。** 此例接下來要儲存狀態並顯示卡片。用 `topic:"automation", query:"声明状态和卡片"` 查宣告和渲染範例。需要卡片時，用 `plugin_card_catalog` 查所需元件，再用 Android 的 `plugin_card_preview` 傳卡片 `id`、測試用的 `handler` 和 `event`。檢查渲染文字是否包含剛寫入的值。有互動時，用返回的控制項名稱重放一步，核對操作參數和結果。詳見[在草稿中除錯卡片](automation.md#topic-4)。
5. **部署後複測。** 委派要求部署時，在 `plugin_publish` 中傳入剛才透過的 `handler`、`event`，以及 `expected_result_json: "{\"line\":\"已交班\"}"`。宿主用同一輸入檢查簽名草稿和已安裝版本。檢視返回的 `verification`、啟用狀態和作用域，再從真實入口驗收。向 PresetAgent 交付時寫明測試角色或介面、輸入和預期結果。詳見[驗證已部署的外掛](packaging.md#topic-6)。

<a id="topic-3"></a>

### 按任務讀內建文件

- `development` 含本指南和打包、安裝與除錯。`api` 可按方法名、事件名查權限、參數和回傳值。`schema` 是隨宿主釋出的清單 JSON Schema。
- `assets` 可用 `query:"## Assets"` 直接查資源宣告、權限和讀取方式。
- `state` 講狀態的作用域、修訂和卡片。`automation` 演示用技能、事件、狀態和卡片連線多個智能體，也包含 Android 卡片預覽步驟。
- 工具有適合視覺展示的結構化參數或結果時，用 `topic:"api", query:"工具轨迹展示"` 查只讀卡片宣告和原始資料回退的驗證方法。
- `preset` 介紹預設內的對話分工、搜尋和工作流程。只需瞭解群像房間或智能體搜尋時，分別查 `rooms` 或 `search`。

<a id="topic-4"></a>

## 多檔案 JavaScript

在 `manifest.json` 中設定 `"entry": "index.mjs"`，然後用相對路徑匯入包內檔案。以下範例在 `actions.handlers` 中宣告 `"report": "report"`，入口將同名函式登記到 `globalThis.handlers`。

`index.mjs`

```javascript
import { formatStatus } from "./lib/status.js";

globalThis.handlers = {
    report(event) {
        return formatStatus(event.arguments?.line);
    },
};
```

`lib/status.js`

```javascript
export function formatStatus(line) {
    return { line: String(line ?? "").trim() };
}
```

PluginAgent 用 `create_asset` 建立這兩個原始碼檔案，選擇 `text/javascript`，再用 `plugin_file_add` 分別關聯到 `index.mjs` 和 `lib/status.js`。修改清單入口後，用 `plugin_debug` 傳入 `handler: "minirp://actions/<packageName>/hooks/report"` 和 `event: {"arguments":{"line":" 已交班 "}}`，檢查返回的 `line` 是 `已交班`。遷移舊草稿時，確認新入口可用後再解除舊入口的檔案關聯。釋出後用同一輸入檢查 `verification`。

匯入路徑從寫下 `import` 的檔案算起。用 `./` 或 `../`、準確的大小寫和 `.js` 或 `.mjs` 副檔名。每個模組都要打進同一個簽名包。使用舊版 MiniRP 時，繼續釋出 `.js` 單檔案入口。

<a id="topic-5"></a>

## 在本地開發外掛

簽名和打包工具需要 [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0)，版本見倉庫的 [global.json](../../../../global.json)。純 JavaScript 外掛只需要編輯器和該 SDK。使用 TypeScript 或第三方模組時，再安裝 [Node.js LTS](https://nodejs.org/) 和你選用的打包器。Android 端執行外掛需要 Android 10 或以上，桌面互動版在同一 V8 API 契約下執行。

開啟編輯器的 JavaScript 型別檢查，或把 [JavaScript SDK](../../../../sdk/javascript/) 作為工作區依賴。SDK 提供 TypeScript 宣告、URL helper、[執行時本地化 helper](runtime.md#topic-7) 與清單 Schema。發行套件內放清單、入口、包內模組和宣告資源。TypeScript、npm 配置和依賴目錄放在包外。

<a id="topic-6"></a>

## 從範例開始

[Stream assets 範例](../../../../examples/stream-assets/plugin/) 已包含可直接打包的入口、動態資源、事件源、訂閱者和資源驅動的設定頁。外掛入口將函式登記到全域物件。宿主根據 Actions URL 找到對應宣告，再呼叫其中繫結的匯出名。

    globalThis.handlers = {
        async run(event, api) {
            const resource = await api.assets.open(api.assets.url("sample"));
            let size = 0;
            for await (const chunk of resource.body) size += chunk.byteLength;
            return { size };
        }
    };

使用 SDK 做靜態型別檢查時，可以在原始碼頂部宣告以下 JSDoc。將範例中的相對路徑改成你專案實際引用的 SDK 路徑。

    /** @typedef {import("../../../sdk/javascript/index.js").MiniRPApi} MiniRPApi */
    /** @type {import("../../../sdk/javascript/index.js").Handler} */
    async function run(event, api) {
        return { chat: api.environment.chat ?? null };
    }
    globalThis.handlers = { run };

如果需要打包 TypeScript 或 npm 依賴，選擇 ECMAScript 2022、IIFE 輸出，並將你的入口賦給 `globalThis.handlers`。例如在已安裝 esbuild 的外掛工作目錄執行下列命令。

    npx esbuild src/index.ts --bundle --format=iife --target=es2022 --outfile=plugin/index.js

宿主只載入清單指定的 JavaScript 入口。依賴宿主模型、網路、檔案或持久化時，使用 [外掛 API](README.md) 中對應的入口。

<a id="topic-7"></a>

## 在預設中委派外掛開發

在預設對話裡描述想從哪個入口使用外掛、應看到什麼，以及是否要部署。PresetAgent 用 `subagent` 委派任務、跟進現有專案、等待結果和存檔。每個專案由自己的 PluginAgent 閱讀開發文件、編輯原始碼、除錯和部署。原始檔、簽章身分、聊天和記憶隨預設持久化，存檔後可恢復。PresetAgent 自己要查預設分工、搜尋或群像房間時，可以啟用 `preset-docs` 並呼叫 `preset_docs`。

`subagent_wait` 返回當時的狀態。如果 PluginAgent 之後才完成或失敗，結果或錯誤會作為系統訊息交給所屬預設的 PresetAgent。回合仍在進行時，通知會透過 steer 打斷正在生成的模型請求，並在同一回合繼續。回合已結束時，目前預設會自動開啟後續回合。切換到其他預設期間，通知會保留到原預設再次開啟。已經由 `subagent_wait` 帶回並處理的結果會排除重複項目。

模型連線長時間中斷時，任務狀態為 `interrupted`。恢復連線後，PresetAgent 可用 `subagent_send` 向同一個 PluginAgent ID 傳送後續指令。原有草稿、會話和已完成工具的記錄會保留。

要給專案新增檔案，啟用 `assets` 並用 `create_asset` 以 `text` 寫入新內容，或用 `source_url` 複製已有資源。再用 `plugin_file_add` 將返回的 `url` 關聯到包內相對路徑 `path`。臨時資源可這樣複製為持久檔案。要解除單個關聯，用 `plugin_file_remove` 同時傳入 `url` 和 `path`。原 Asset 會保留。

同一預設中的 PresetAgent 和 PluginAgent 可以傳遞 Asset URL，共用容器 `/workspace`。PresetAgent 可只讀檢視收到的草稿 Asset，按實際使用結果提出修改。由原 PluginAgent 更新專案關聯的原始檔並複測。PluginAgent 可用宿主 `curl` 技能將下載儲存為 Asset，也可透過 `search` 技能呼叫 `search` 和 `open_url`，使用應用配置的搜尋、抓取服務和本機瀏覽器回退。

首次部署的作用域僅包含目前預設，更新會沿用已配置的作用域。委派要求解除安裝時，`plugin_uninstall` 移除安裝的外掛，專案草稿仍可編輯。

## 使用內建 SDK 開發

應用程式內可用 `plugin-dev` 編輯、偵錯和發佈 JavaScript 外掛。`plugin_docs` 的 `sdk` 主題提供內建型別宣告、JavaScript 輔助函式及清單 Schema。用 `plugin_file_add` 把 `minirp://assets/minirp.library/sdk-runtime` 連結至 `lib/minirp-sdk.mjs`，再從 `.mjs` 入口匯入。在開發容器內檢查型別時，可用 `export_asset` 複製 SDK 檔案至開發目錄。
