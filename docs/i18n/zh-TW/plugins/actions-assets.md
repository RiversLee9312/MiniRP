<a id="topic-1"></a>

# Actions、Assets 與平台 I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · **繁體中文** · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

外掛對外透過 Action URL 提供呼叫入口，透過 Asset URL 提供資源。Skill 給模型暴露的工具可以引用已宣告的 Action URL。外掛直接呼叫該 URL 時走普通 Action 授權。

<a id="topic-2"></a>

## Actions

- Hook URL 為 `minirp://hooks/<packageName>/<id>`。
- 事件源 URL 為 `minirp://hooks/<packageName>/<id>`。只有宣告它的包可以釋出。

MiniRP 生成 `minirp://` URL。舊簽名包中的 `minichat://` 地址仍可用，Actions 可以跨這兩種寫法匹配同一個事件源。第三方包的 `packageName` 和憑證仍是其身分。
- 訂閱者和被呼叫方各用自己的權限。`event.sender` 由宿主填寫，值為發起方包名。`event.url` 是本次呼叫的 Hook 或事件源 URL，`event.name` 分別為 `actions.invoke` 或 `actions.publish`。
- 二進位資源透過 `event.assets` 的命名 URL 引用傳遞。接收方開啟 URL 時依自己的身分驗證存取權限。普通 JSON Hook 輸入參數適用宿主各自的事件結構。

| API | 參數與結果 |
| --- | --- |
| `actions.invoke({url, assets?})` | 觸發自己或其他外掛宣告的 Hook。返回 `{accepted:true}`，表示已入隊。目標不可用、URL 無效、不具備資源存取權限或佇列滿時拒絕。 |
| `actions.publish({url, assets?})` | 釋出自己宣告的事件。返回 `{accepted:true, subscribers}`，計數是成功加入佇列的訂閱者數。 |
| `actions.publishOutput({text, name?, mime?})` | 在 Skill 工具的 Action 中釋出文字結果。最多 8192 個 Unicode 碼點時返回 `{output}`，更長時返回 `{asset_url, size, instruction}`。預設檔名為 `tool-output.txt`，型別為 `text/plain`。 |
| `assets` 參數 | 形如 `{report:"minirp://assets/com.example.notes/report"}`，每次至多 16 個命名 URL。 |
| 平台 Action | 內建設定可開啟 `minirp://hooks/minirp.app/language`、`providers`、`models`、`plugins`，由用戶端路由。 |

Actions 是非同步投遞。需要回復時在協議里約定第二個 Hook 或事件源，先發布資料 Asset，再把 URL 傳給接收方。巢狀轉發最多 8 層。

<a id="topic-3"></a>

### 長工具輸出

把網頁正文、指令紀錄和生成的報告交給 `api.actions.publishOutput`。回傳值可以與退出碼、標題或來源 URL 等摘要欄位合併。臨時 Asset 保留完整 UTF-8 內容，最大 128 MiB，僅本次智能體會話可讀，七天後由宿主回收。智能體用 `assets` 查詢內容，也可以在回覆中提供下載連結。已經發給使用者的下載連結保留發布時的檔案版本。

```js
return {
  source: page.url,
  ...await api.actions.publishOutput({
    text: page.markdown,
    name: "webpage.md",
    mime: "text/markdown",
  }),
};
```

背景操作可以先返回已授權的輸出 Asset URL 和一個 `db_key`。透過 `running`、`failed`、`success` 表達操作狀態，完成寫入輸出後再更新狀態。智能體可以用 `db_watch` 訂閱該鍵，並用 `db_read` 讀取目前狀態。外掛需要給智能體暴露自己的進度時，可在 Skill 的 `stateEntries` 宣告進度項，使其獲得可觀察的工作階段 DB 投影。

<a id="topic-4"></a>

## Assets

Asset URL 為 `minirp://assets/<packageName>/<id>`。清單中每項填寫 `id`、`type`、`mimeType` 和可選的 `accessibility`。

- `type: "file"` 填寫 ZIP 內 `path`。宿主按已驗籤的條目讀取，不將 URL 當成檔案路徑。路徑只用 ASCII 字母、數字、點、連字元、下劃線和目錄分隔符 `/`，每一段均有內容。
- `type: "dynamic"` 填寫本包 Actions `handler` URL。處理器收到 `asset.requested`，欄位為 `url`、`request`（讀取參數）、`sender`（呼叫包名或宿主的 `null`），以及附件預覽請求的 `attachment`。返回 `Uint8Array`、`ReadableStream<Uint8Array>` 或相應 Promise。
- `private` 為預設，僅資源所有者外掛和宿主可存取。 `protected` 另允許使用同一 X.509 憑證籤名的包存取。 `public` 可被其他外掛讀取。相同包名、憑證主題或相同公鑰都不能代替同一憑證指紋驗證。

<a id="topic-5"></a>

### 監聽 Asset 變更

在 Asset 宣告中設定 `listenable: true`，並將 `changeEvent` 指向本包 `actions.events` 已宣告的 Event URL。每個 Asset 使用獨立的變更事件源。監聽方在 `actions.subscriptions` 將該 Event URL 繫結到自己宣告的 Hook URL。所有者也可以用同樣的方式訂閱。

```json
{
  "actions": {
    "events": ["notes-changed"],
    "handlers": { "refresh": "refresh" },
    "subscriptions": {
      "minirp://hooks/com.example.notes/notes-changed": "minirp://hooks/com.example.notes/refresh"
    }
  },
  "assets": [{
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": "minirp://hooks/com.example.notes/notes-changed"
  }]
}
```

宿主在可寫 Asset 的新版本提交成功後投遞 `asset.changed`。動態 Asset 的所有者可以在更新資料後呼叫 `await api.assets.notifyChanged(api.assets.url("summary"))`。只有宣告的動態 Asset 可手動通知。該事件源由宿主生成事件。

Hook 收到 `url`、`source`、`sender`、`assets.asset` 及 `reason`。寫入的原因是 `write`，並帶新內容的 `size`。動態通知的原因是 `invalidate`。事件攜帶資源 URL，讀取時會取得對應預設的目前內容。宿主使用變更發生時的預設和語言投遞，只允許該預設中獲准讀取 Asset 的訂閱方接收。通知使用有界事件佇列，佇列滿時跳過該訂閱方。`notifyChanged` 返回成功入隊的訂閱方數量。

<a id="topic-6"></a>

### 釋出並讀取一份動態文字

把範例裡的 `com.example.notes` 換成清單裡的 `packageName`。在 `actions.handlers` 宣告 `"summary": "summary"`，再新增這項 `assets` 宣告。

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler":"minirp://hooks/com.example.notes/summary"}
```

在入口登記處理器。宿主將 `api` 作為處理器的第二個參數傳入。輔助模組可把 `api` 作為參數接收。

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.text.encode("Ready");
    },
};
```

釋出後，負責該專案的 PluginAgent 啟用 `assets`，用 `grep` 開啟 `minirp://assets/com.example.notes/summary` 並匹配 `Ready`。讀取會執行目前預設中已安裝的資源處理器。專案自檢入口只開放本專案已安裝的公開資源。

| API | 參數與結果 |
| --- | --- |
| `assets.url(id)` | 同步生成本包資源的 URL。ID 語法無效時拋錯。 |
| `assets.open(url, options?)` | 返回 `{mimeType, length, body}`。長度未知為 `null`，`body` 為 WHATWG 可讀位元組流。支援預設 reader、BYOB reader、非同步迭代和取消。呼叫方負責消費、釋放或取消。 |
| `assets.read(url, options?)` | 返回 `{mimeType, bytes:Uint8Array}`。適合小資源，最多讀 8 MiB。更大資源用 `open`。 |

智能體可把已獲授權的 Asset URL 傳給技能工具。對於這種呼叫，`assets.open` 和 `assets.read` 可開啟本次參數中傳入的資源，包括工作區附件和來自其他工具的資源。宿主在開啟時複查原始授權。智能體工具傳遞方式見 [技能文件](skills-settings.md)。

智能體可在 Markdown 回答裡連結到已獲授權的 Asset，點選後開啟系統儲存視窗。OpenUI 的 `Link` 和 `@OpenUrl` 支援相同的下載方式，`Image` 可以載入 PNG、JPEG、GIF、WebP、AVIF 等柵格圖片。讀取範圍限定在對應的回覆或卡片。會話自建檔案和已分享的檔案版本隨 Room 或存檔匯出。

`search` 和 `search-full` 為抓取頁和搜尋條目提供私有 Asset URL。頁正文是 Markdown，條目是 JSON，兩者都能透過 `assets` 檢視和編輯。目前會話透過工具結果獲得授權，分支從其快照解析對應的版本。暫存候選只在研究輪次可用，快取後的資源隨 Room 或預設存檔匯出。宿主按內容雜湊儲存正文，並在匯入時驗證。

<a id="topic-7"></a>

## 預設聊天背景

在預設所屬的簽名外掛中宣告圖片、GIF 或短影片 Asset。外掛清單的 `presetId` 必須與預設 UUID 一致，外掛作用域也須覆蓋該預設。預設智能體使用 `preset-editing` 中的 `list_chat_backgrounds` 查詢資源，再用 `configure_chat_appearance` 配置背景。常用格式包括 PNG、JPEG、WebP、GIF、MP4 和 WebM。影片按靜音迴圈播放。

預設儲存在 `appearance` 中。`background_url` 是已宣告的 Asset URL，`background_blur` 預設開啟，`theme_color` 可用 `#RRGGBB` 覆蓋從背景提取的主題色。動圖和影片使用預覽影格取色，播放時主題色保持穩定。`background_url` 或 `theme_color` 傳空字串可清除對應設定。Android 12 及以上支援背景模糊。聊天頁還會按淺色或深色模式調整背景明暗。背景資源也會隨其所屬外掛一起匯出。

同一背景可在主 Asset 上加 `backgroundVariants`，用 `square`、`landscape` 和 `portrait` 指向同一外掛內的 Asset ID。三個畫幅可按需填寫。應用根據可用顯示區域切換畫幅，寬高相近時選方形。匹配項缺失時使用主 Asset。`list_chat_backgrounds` 在主 Asset 下的 `variants` 欄位中列出畫幅 URL。`background_url` 始終儲存主 Asset URL，引用的畫幅檔案隨外掛一起打包。

```json
{
  "assets": [
    {
      "id": "harbor",
      "type": "file",
      "path": "harbor-square.webp",
      "mimeType": "image/webp",
      "backgroundVariants": {
        "square": "harbor",
        "landscape": "harbor-wide",
        "portrait": "harbor-tall"
      }
    },
    {"id": "harbor-wide", "type": "file", "path": "harbor-wide.webp", "mimeType": "image/webp"},
    {"id": "harbor-tall", "type": "file", "path": "harbor-tall.webp", "mimeType": "image/webp"}
  ]
}
```

<a id="topic-8"></a>

## 檢視和轉換資源

- `api.assets.describe(url)` 返回已授權資源的 MIME 型別、來源、名稱和已知大小。
- `await api.text.encode(text, {encoding?})` 返回 `Uint8Array`，`await api.text.decode(bytes, {encoding?})` 回傳字串。使用 `.trim()` 等字串方法前先等待 Promise。支援 UTF-8、UTF-16LE、UTF-16BE，每次最多 64 KiB，非法字元序列會報錯。`await api.text.read(url, {encoding?, offset?, length?})` 分頁讀取文字，優先使用附件處理器提取的文字，檔案讀取可按位元組順序標記選擇編碼。
- `api.image.metadata(url)` 查詢尺寸及可用格式資訊。`api.image.decode(url)` 返回 `AssetBody`，另含 `width`、`height`、`pixel_format:"rgba8"`。流是按行排列的 RGBA 位元組。`api.image.encode(url, {format?, quality?})` 將來源圖片編碼為 PNG、JPEG 或 WebP。解碼與重新編碼最長邊限制為 2048 像素。
- `api.media.videoMetadata(url)` 查詢影片屬性。`api.media.decodeFrame(url, {start_ms?})` 輸出 PNG。`api.media.decodeAudio(url, {start_ms?, duration_ms?})` 從音訊或影片音軌讀取一段 PCM WAV。`api.media.encodeAudio` 也可將同一段音訊匯出為 PCM WAV。`api.media.encodeVideo` 以相同的時間參數輸出 H.264/AAC MP4。每段預設 10 秒，最長 30 秒。
- `api.pdf.metadata(url)` 查詢頁數等文件資訊。`api.pdf.renderPage(url, {page?})` 將單頁渲染為 PNG，頁號從 1 開始。`api.pdf.createPage(imageUrl)` 從一張圖片生成單頁 PDF。

轉換結果是本次呼叫內可消費的 `AssetBody`。動態 Asset 處理器可以返回 `body`，技能工具再以 `returnType: "asset-url"` 返回對應 URL。Android 使用系統影像、音訊和 PDF API，MP4 轉碼使用 Media3 Transformer。桌面使用 PATH 上的 FFmpeg、Poppler 和用於建立 PDF 的 `img2pdf`。轉換繼續受 Asset 存取、檔案大小、時間和外掛呼叫限制約束。

`image.preview`、`media.decodeFrame` 和 `pdf.renderPage` 接受可選 `viewport`，返回源尺寸和實際輸出尺寸。Android 使用區域解碼和 PDF 分割槽渲染，桌面使用 FFmpeg 裁切和 Poppler 渲染。 [Android 區域解碼](https://developer.android.com/reference/android/graphics/BitmapRegionDecoder) · [Android PDF 分割槽渲染](https://developer.android.com/reference/android/graphics/pdf/PdfRenderer.Page) · [FFmpeg crop 濾鏡](https://ffmpeg.org/ffmpeg-filters.html#crop)

宿主跨語言傳輸時，每次最多傳 64 KiB 原始位元組，保留 TypedArray 的檢視範圍。動態生成最多 128 MiB，`options` 序列化大小最多 8 KiB，每個呼叫最多開啟 16 條流，Asset 巢狀最多 8 層。控制代碼開啟 5 分鐘後會自動關閉並釋放名額，包括一直沒有讀取的控制代碼。資源所屬外掛更新或解除安裝時，宿主會撤銷由應用開啟的舊控制代碼。
<a id="topic-9"></a>

## HTTP、Picker 和附件

| API | 權限 | 參數與結果 |
| --- | --- | --- |
| `http.request` | `http` | `{url,method?,headers?,body?,timeout_ms?}` → `{status,headers,body}`。方法允許 GET、HEAD、POST、PUT、PATCH、DELETE，預設 GET。請求體上限 256 Ki 字元，UTF-8 回應本文上限 1 MiB，超時 1–30 秒，預設 15 秒。3xx 回應如常返回。 |
| `picker.media` | `picker` | `{type?}`，型別 `image`、`video` 或 `both`。Android 使用系統 Photo Picker。 |
| `picker.file` | `picker` | `{mimeTypes?}`，支援具體 MIME 或通配型別。Android 使用系統文件選擇器，桌面互動模式使用檔案選擇器。 |
| `attachments.open` | 目前呼叫的檔案授權 | `{id}` → 和 `assets.open` 相同的流結構。使用者選擇或附件處理事件授權的檔案才能開啟。附件流的 MIME 中繼資料以 picker 或附件事件給出的型別為準。 |

Picker 返回 `{files:[{id,name,mime}]}`。使用者取消時 `files` 為空。CLI stdio 模式沒有互動選擇器。檔案 ID 是宿主引用，只能在拿到相應授權的呼叫裡開啟。

附件型別宣告 `{id,name,mimeTypes,handler,thumbnail?}`。處理器從 `event.attachment` 得到檔案，返回 `{text}` 給模型，最多 64000 字元。轉換附件在模型請求中以文字表示，原檔案隨對話儲存。 `thumbnail` 是私有影像 Asset ID，MIME 必須為 PNG、JPEG 或 WebP。宿主給動態資源繫結附件引用，在 UI 需要時按 Asset URL 拉取並獨立顯示。

## 知識庫

簽名外掛可用 `libraries` 宣告知識庫，`asset` 與 `entries` 引用公開 Asset。用 `access.read` 和 `access.write` 設定 Agent 角色。 `"*"` 允許所有角色，空清單拒絕所有角色。省略讀取清單即開放讀取，省略寫入清單即唯讀。編輯還需有讀取權限、外掛已啟用並涵蓋目前預設，且 Asset 宣告 `"writable": true`。 `search_library` 顯示條目是否可編輯，`read_library_entry` 和 `write_library_entry` 可讀寫正文。長文可在 `assets` 用 `grep` 讀取。 `cache_library_research` 在原作用域儲存網頁及搜尋結果。世界事實由 Room 或分支保存，EnvAgent 可更新世界事實與預設知識。

以子代理 ID 作為 `to`，透過 `send_message` 傳送後續指示。透過 `chat_send` 發布聊天訊息。兩者的 `attachments` 皆接受已授權的 Asset URL 陣列，並授予收件者讀取權。
