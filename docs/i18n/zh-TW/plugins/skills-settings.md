<a id="topic-1"></a>

# 技能與設定

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · **繁體中文** · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

技能宣告 `{name, title?, description, agents, instructions?, tools?, hooks?}`。技能可以有多個工具，也可以只提供指令。每個工具都宣告在所屬技能的 `tools` 中。 `agents` 可包含 `chat`、`env`、`preset`、`search`、`fetch`、`temporary`。內建 base 外掛還為 `plugin` 角色提供技能。工具宣告為 `{name, title?, description, parameters, handler, returnType?, presentation?}`，`parameters` 是頂層 `type:"object"` 的 JSON Schema，`handler` 是本包 Hook URL。工具名在模型側是 `plugin_<id>_<name>`，長度最多 64，同一外掛的工具名全域唯一。

可給技能和工具提供面向使用者的 `title`。在 `i18n.locales` 中使用 `/skills/0/title` 或 `/skills/0/tools/0/title` 翻譯標題。模型呼叫、外掛 Action 和歸檔繼續使用穩定的 `name`。

智能體先看到技能說明。透過 `activate_skill` 啟用後，下一次模型請求即可呼叫該技能的工具。模型呼叫工具時，宿主呼叫其宣告的 Action，並提供 `event.name = "skill.tool"` 以及 `skill`、`tool`、`arguments`。外掛也可以透過 `actions.invoke` 呼叫同一個 Action URL。此時處理器收到 `actions.invoke` 事件，按普通 Action 授權處理。`skills[].hooks` 可繫結 `skill.activated`、`turn.started`、`turn.finished`、`tool.started`、`tool.finished`。回呼值統一寫本包 Actions Hook URL。

Code Mode 預設啟用。基礎系統提示包含使用指引，第一個請求即可用 `exec` 在全新的 V8 隔離環境中執行 JavaScript。用 `activate_skill({names: ["skill-id"]})` 一次載入多個技能的說明，從下個請求起在 `exec` 中呼叫對應工具。`skills[skillId][toolName](args)` 和 `inspect_skill(skillId)` 都會回傳 Promise。內建 Code Mode 知識庫提供完整指南。

`returnType` 預設是 `"json"`。宣告 `"asset-url"` 時，處理器直接返回一個 Asset URL 字串或字串陣列，例如 `return [api.assets.url("report"), api.assets.url("cover")]`。宿主檢查外掛能否存取每個資源，向呼叫該工具的智能體會話 授權，並在每次讀取時複查簽名、可見性和預設作用域。

訊息附件和工具返回的資源都以 Asset URL 交給智能體。訊息附件的 URI 形如 `minirp://assets/minirp.attachments/<id>`。模型可以啟用 `assets`，也可把 URL 原樣填入其他技能工具的參數。接收工具透過 `api.assets.open(url)` 或 `api.assets.read(url)` 讀取本次傳入的資源。工作區附件和經智能體轉交的資源授權都限於本次工具呼叫。工具可以宣告 `returnType: "asset-url"` 並把已傳入的 URL 返回給同一智能體。

宿主按會話能力公開工具。返回 Asset URL 的工具出現在有 Asset 讀取權限的會話中。生成卡片的工具出現在可顯示卡片的 Chat、Env 和 Preset 會話中，呼叫時會重新核對外掛是否仍然安裝並對目前預設可用。

- `view_url_metadata` 查詢 URL 的包名、資源 ID、來源、MIME 型別、已知位元組數和可監聽狀態。
- `watch_asset({url})` 訂閱目前會話有權讀取且宣告 `listenable: true` 的 Asset。工具返回宣告的事件源。用 `unwatch_asset({url})` 取消訂閱。
- `grep` 搜尋原始文字或附件處理器提取的文字。`pattern` 預設使用 ripgrep 正則語法，`literal: true` 匹配原文。結果給出行號、匹配列和上下文。`from_line` 從 1 開始，可用 `next_line` 繼續搜尋。
- `raw_grep` 搜尋原始位元組。每行最多 32 個位元組，位元組間用空格，每 8 個位元組用 ` | ` 分組。正則匹配顯示出的單行 HEX。`literal: true` 把 `50 4B 03 04` 一類輸入當作連續位元組，可跨行和流分塊。`from_offset`、`next_offset` 和 `match_offset` 都以原始位元組計，從 0 開始。
- `view_image` 檢視圖片，`view_video` 和 `view_audio` 檢視完整影音。完整影片透過 Gemini 的媒體輸入傳送。
- `view_video_frame` 用 `start_ms` 取影片影格。`view_video_audio_clip` 用 `start_ms` 和 `duration_ms` 取影片音軌，預設從開頭取 10 秒，單次最多 30 秒。`view_pdf_page` 渲染指定的 `page`，頁號從 1 開始。
- `view_pdf_metadata`、`view_image_metadata` 和 `view_video_metadata` 分別檢視 PDF、影像和影片的檔案屬性。返回欄位隨平台和檔案可用屬性而變化。

兩個搜尋工具可用 `context` 請求最多前後各 5 行。`limit` 預設 20 條匹配行，結果還受輸出長度限制。用 `pattern: "^"` 可以連續瀏覽文字或 HEX。

圖片、影片影格、PDF 頁面和 OpenUI 卡片截圖的最長邊最多 4096 像素。檢視工具接受可選的 `viewport: {x, y, width, height}`，座標從源圖左上角起算。圖片、影片影格和卡片用源像素，PDF 用頁面點。先裁切或直接渲染該區域，再限制輸出尺寸。`source_width` 和 `source_height` 給出裁切前的座標範圍。PDF 整頁保留 1400 像素的預覽尺寸，選區可渲染到 4096 像素；卡片的預設截圖沿用較小的預覽尺寸。

`assets` 可修改目前會話獲得授權的可寫 Asset。第三方外掛在簽名清單中宣告 `writable: true`，編輯寫入目前預設的資源副本。編輯研究 Asset 會更新目前分支的版本。

所有可用 `assets` 的會話都能訂閱資源，訂閱按會話儲存，包括臨時會話。變更沿用 [Asset 變更事件](actions-assets.md#topic-5)，並在該會話下一次模型請求送出前附上通知。同一個 Asset 在兩次請求之間多次變化時，通知使用最新一次變更。宿主投遞時重新檢查授權和預設作用域。空閒會話在下一次請求時接收通知。

`search` 提供 `search` 和 `open_url`，用於開啟智能體搜尋的 ChatAgent，以及 EnvAgent、PresetAgent 和 PluginAgent。`search-full` 額外提供 `real_search`、`real_fetch`、`virtual_search`、`cache_page` 和 `cache_search_results`，用於關閉智能體搜尋的 ChatAgent、SearchAgent 和 BrowserAgent。同一輪只會分配其中一個技能。SearchAgent 用 `search-workflow` 提交給呼叫方，直接搜尋的 ChatAgent 可快取結果後繼續作答。

BrowserAgent 用 `browser` 導航、檢視無障礙樹狀結構、操作頁面和採集 Markdown。抓取任務使用 `browser-fetch-workflow` 的 `finish_fetch`，結果頁任務使用 `browser-search-workflow` 的 `finish_search`。兩個工作流都提供 `fail_request`。

持久會話啟用 `assets` 後也可管理會話自有檔案。用 `create_asset` 指定檔名和可選 MIME 型別，從 UTF-8 文字、已授權的 Asset URL 或空內容建立可寫檔案。用 `list_assets`、`rename_asset`、`delete_asset` 管理會話檔案，用 `text_edit`、`bin_patch` 或 `container.import_asset` 改寫內容。回答可以用 `[下载报告](minirp://assets/minirp.agent/<uuid>)` 分享建立工具返回的實際 URL。回覆裡的連結保留發布時的檔名和版本。

`text_edit` 按 `old_string` 精確替換，遇到重複內容時需要更多上下文或顯式 `replace_all`。`bin_patch` 在 `offset` 處核對 `old_hex` 後寫入 `new_hex`，使用 `raw_grep` 的空格和 `|` 分組格式。兩類可寫 Asset 的相應版本都可隨存檔恢復。

每個檢視工具都接收 `url`。相容的模型會收到媒體內容，返回的 `sample_url` 可繼續用作工具參數。宿主使用模型提供的輸入模態宣告和協議限制。未公佈輸入模態的模型沿用協議支援的型別。Android 用系統元件取樣。桌面透過 PATH 上的 Poppler `pdftoppm`、`pdfinfo` 和 FFmpeg 的 `ffmpeg`、`ffprobe` 取樣和讀取中繼資料。

如果目前模型缺少影像或音訊輸入能力，並在設定中選了對應的描述模型，相應的檢視工具會返回 `source_url` 和文字 `description`。

<a id="topic-3"></a>

## 工具軌跡展示

可給 `skills[].tools[]` 增加 `presentation`，在 Android 和 WebUI 的工具軌跡中顯示只讀 OpenUI 卡片。`arguments` 和 `result` 分別指定參數和結果卡片，可以只填一項。它們的值是同一份簽名清單頂層 `cards` 中的 `id`，可以與用於普通回覆的卡片分別宣告。用於軌跡展示的卡片省略 `state` 欄位。

例如，`report` 工具宣告 `"presentation": {"arguments":"report-input", "result":"report-output"}`。在同一清單中宣告對應卡片。

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` 是工具軌跡中的本次參數或結果。JSON 解析後按物件、陣列、數字、布林值、字串或 `null` 傳入。返回普通文字的工具收到字串。範例的參數包含 `line`，結果包含 `value.line`。
- `$tool` 是宿主提供的完整工具名，例如 `plugin_room-status_report`。`$phase` 是 `arguments` 或 `result`。
- `$title` 是按目前語言解析後的卡片標題，可在程式中直接顯示。`$locale` 是本次展示請求的語言標籤，未提供時為空字串。
- 在卡片宣告中提供 `labels` 後，透過 `$labels.<key>` 讀取翻譯後的欄位標題和提示。普通回覆卡片使用同一份[卡片本地化契約](state.md#topic-4)。
- 軌跡元件包括 `Badge`、`Card`、`Chart`、`Col`、`Divider`、`Row`、`Table`、`Text`、`Title` 和 `ToolFacts`。只讀頁面禁用動作互動，內容安全策略阻止網路、圖片和 Asset 載入以及 Worker。可以使用純表示式計算顯示值。把參數和結果作為卡片資料傳入，保持簽名卡片的 OpenUI 程式固定。
- 模型收到原有的工具定義和回傳值。工具軌跡保留參數和結果的原始文字供複製。未宣告展示、卡片不可用、渲染失敗、工具回傳錯誤或資料超出展示限制時，宿主顯示原有文字或 JSON。

測試時從真實聊天呼叫工具。展開軌跡並分別檢查參數、結果和原始資料複製。再觸發一次錯誤，或構造一次無法渲染的卡片，確認原始文字仍可讀、可複製。用窄視窗或手機複查較長的欄位。完整清單見 [航站狀態範例](../../../../examples/room-status/plugin/manifest.json)。

`ToolFacts(rows, status, note, more, less)` 用於只讀軌跡。提供最多 18 個 `{label, value, mono?}` 形式的欄位。標題和取值使用純文字字串，`mono` 可將取值設為等寬字型。文字可選擇，長欄位可單獨展開。`status` 和 `note` 為空時隱藏，`more` 和 `less` 是展開與收起的文案。可以使用卡片的 `$labels` 為這些文字提供譯文。

<a id="topic-4"></a>

## 設定

`settings.get({key})` 需 `settings` 權限，讀取本包宣告的可存值節點，回傳字串、布林值或預設的 `null`。使用者寫入由宿主處理，變更觸發本包的 `settings.changed`。

<a id="topic-5"></a>

### Secret Storage

在簽名清單的 `permissions` 中宣告 `secrets`。用普通設定儲存金鑰 ID，執行時透過 `api.secretStorage` 讀取金鑰文字。ID 使用 1–128 個小寫 ASCII 字母、數字或連字元。

- `getSecret(id)` 回傳字串，缺少該 ID 時返回 `null`。
- `setSecret(id, secret)` 寫入或替換字串，最多 16 KiB UTF-8。
- `listSecrets()` 按 ID 排序返回本外掛儲存的金鑰名稱。
- `deleteSecret(id)` 刪除指定金鑰，重複刪除可以安全執行。

呼叫是非同步的。金鑰按工作區、包名和簽章身分隔離，並遵循外掛預設作用域。草稿預覽無法存取已安裝外掛的金鑰。金鑰儲存在本機，從預設與會話檔案匯出時會排除。金鑰文字只在需要身分驗證時讀取。工具結果、Action 結果和一般日誌應只包含完成操作所需的非敏感資訊。

```js
const id = await api.settings.get({ key: "credential" });
const token = typeof id === "string" && id ? await api.secretStorage.getSecret(id) : null;
```

Base 的搜尋和網頁抓取設定使用同一儲存，以服務名作為金鑰 ID。Windows 使用目前使用者的 DPAPI，Android 使用 Android Keystore，Linux 使用使用者私有配置目錄中的金鑰加密。

Android 和桌面使用 HarnessCore 內建的同一份 `minirp.base` 設定宣告。分組、頁序、抓取選項和開源許可由該宣告提供。模型、供應商及平台專屬設定透過宣告中的連結開啟相應宿主編輯器。

| 節點 `type` | 欄位與行為 |
| --- | --- |
| `group` | 用 `items` 宣告同一標題下的子節點。 |
| `page` | 用 `items` 宣告可獨立開啟的子頁面。 |
| `boolean` | `default` 為布林值，顯示開關。 |
| `choice` | `options:[{value,title}]`，1–20 項。`default` 可指定預設選項值。 |
| `text` | `default` 為字串，`multiline:true` 啟用多行，最大 16000 字元。 |
| `link` | `url` 為 Actions Hook URL，點選投遞對應 Action。 |
| `markdown` | `content` 指向 MIME 為 `text/markdown` 的 Asset ID，也可用 `markdown` 填寫內聯文字。Android 頁面載入上限 256 KiB。 |
| `openui` | `assetUrl` 指向本包宣告的 `text/plain` Asset。宿主讀取靜態或動態資源，在列表原位渲染 OpenUI。清單隻儲存資源地址。 |

節點使用全包唯一的 `key`，除 Markdown 外均填 `title`。透過 [清單本地化](runtime.md#topic-6) 翻譯標題、描述、內聯 Markdown 和選項標題。現有 `titles` 語言對映繼續可用。每組最多 50 項，巢狀最多 5 層。宿主內部設定繫結僅開放給內建外掛。

Android 可用選用欄位 `icon` 顯示設定圖示，例如 `"icon": "minirp://assets/example.minichat.roomstatus/settings-icon"`。URL 指向本包 `assets` 宣告的 PNG、JPEG 或 WebP 資源，允許使用私有 Asset。靜態檔案與動態 Asset 都透過宿主的 Asset 流和預設作用域驗證，Android 最多讀取 256 KiB。

OpenUI 設定項沿用 Asset 的預設作用域和可見性。宿主向卡片提供字串狀態 `$appPlatform` 和 `$appVersion`，用於展示應用平台和版本。
