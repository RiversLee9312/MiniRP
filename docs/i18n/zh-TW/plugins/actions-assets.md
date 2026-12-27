<a id="topic-1"></a>

# Actions、Assets 與平台 I/O

<!-- doc-languages -->
[简体中文](../../../plugins/actions-assets.md) · **繁體中文** · [English](../../en/plugins/actions-assets.md) · [日本語](../../ja/plugins/actions-assets.md) · [한국어](../../ko/plugins/actions-assets.md) · [Español](../../es/plugins/actions-assets.md) · [Français](../../fr/plugins/actions-assets.md) · [Deutsch](../../de/plugins/actions-assets.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Actions & Hooks

公開結果欄位採用 camelCase。使用 `api.Text.read` 傳回的 `nextOffset` 讀取下一頁，直到值為 `null`。`api.Pdf.renderPage` 以 `sourceWidth` 和 `sourceHeight` 表示原始尺寸。`api.Actions.publishOutput` 對所有輸入在 `output` 傳回完整文字，不按大小改存 Asset；只有 `exec` 向模型投影時才會按大小儲存完整結果並傳回 Asset。Code Mode 的 `api.Skills.inspect` 會傳回 `displayName`。

所有 TypeScript 服務都透過有文件的 Skill 公開，包括僅供外掛使用的服務。Stub 同時包含傳回 Promise 的方法和唯讀的 Hook 事件來源。本機處理函式保持私有。宿主會在每次呼叫及傳送事件時檢查權限。

只有擁有者能發布事件。訂閱者在 `actions.subscriptions` 將 URL 對應至自己的處理函式。每則通知可附上最多 16 個具名的 Asset URL。方法的 Promise 負責傳回結果與錯誤。

以服務的 ActionURL 取得 Stub，再從 Stub 的唯讀欄位讀取 Hook。Hook URL 用於識別訂閱目標。Harness 與內建外掛也遵守同一套註冊和繫結規則。接收方在 `actions.subscriptions` 中繫結自己宣告的具型別 Action。

```ts
import type { HookField } from "@minirp/plugin-sdk"

interface Reports {
    refresh(): Promise<void>
    readonly ready: HookField<number>
}
const reports = api.Actions.stub<Reports>("minirp://actions/example.reports/reports")
await reports.refresh()
const latest = await reports.ready.current()
const state = api.Hooks.stateFlow(reports.ready)
const events = api.Hooks.sharedFlow(reports.ready)
```

[Skills](skills-settings.md) · [API](README.md) · [SDK](../../../../sdk/javascript/index.d.ts)

若發布者或接收者失去預設存取權，宿主會取消該預設中尚未送達的排隊事件。恢復權限不會補發舊事件。重新授權後，Agent 必須重新訂閱受影響的外掛 Hook。其他預設的訂閱不受影響。

<a id="topic-3"></a>

### 長工具輸出

可將網頁本文或紀錄和標題、結束碼、來源 URL 一同回傳。Code Mode 指令碼會收到完整結果，可先篩選或合併再回傳。`api.Actions.publishOutput` 同樣直接傳回 `{output}` 完整文字，不按大小改存 Asset。`exec` 的最終結果超出模型預算時會回傳預覽；工作階段可存取 Asset 時，宿主也會儲存完整結果並回傳可用 `api.Ripgrep.search` 查詢的 URL。模型可見的結果預覽不同於持久化的 `exec` 輸出（exec output）：後者是依產生順序排列的 JSONL（`log.verbose`、`log.err`、`err`、`result`），保存在工作階段資料庫中 7 天。超長區塊或區段從同一投影回傳短預覽和唯讀 Asset URL；完整內容可用既有唯讀 `api.Ripgrep.search` 或獲准的 `api.Assets.openRead` 逐段讀取，讀取會檢查所屬工作階段、已提交範圍、權限和壽命。詳見 [Code Mode 指南](codemode.md)。

```js
return {
  source: page.url,
  output: page.markdown,
};
```

串流 Action 以 `AsyncIterable<T>` 回傳進度，在本次執行中用 `for await` 收集。標準 Action 也可以直接回傳 `StateFlow<T>` 或 `SharedFlow<T>`，Flow 繫結目前執行，結束迭代器只釋放讀取器；一般 AsyncIterable 不能當作可恢復的 Flow。

<a id="topic-4"></a>

## Assets

`api.Ripgrep.search` 和 `api.Ripgrep.replace` 只接受一個來源。文字用 `string`，位元組用 `blob`，已授權的 AssetURL 用 `asset`，檔案或目錄的 PathURL 用 `path`。`before` 和 `after` 計算整段比對結果前後的行數。請將結果中的 `path`、`version` 和左閉右開範圍帶入 `edits`。位置以 UTF-16 碼元或位元組計算。編輯 `.library` 時另須保留 `store`、`key` 和 `pointer`，只可修改已授權的記錄。可用 `dryRun: true` 預覽。每個檔案分別提交。

Asset URL 為 `minirp://assets/<packageName>/<id>`。清單中每項填寫 `id`、`type`、`mimeType` 和可選的 `accessibility`。

- `type: "file"` 填寫 ZIP 內 `path`。宿主按已驗籤的條目讀取，不將 URL 當成檔案路徑。路徑只用 ASCII 字母、數字、點、連字元、下劃線和目錄分隔符 `/`，每一段均有內容。
- `type: "dynamic"` 用 `handler: {handler: "name"}` 繫結本套件的處理器。處理器收到 `asset.requested`，欄位為 `url`、`request`（讀取參數）、`sender`（呼叫包名或宿主的 `null`），以及附件預覽請求的 `attachment`。返回 `Uint8Array`、`ReadableStream<Uint8Array>` 或相應 Promise。
- `private` 為預設，僅所有者外掛與宿主可存取。`protected` 要求有效 `groupId` 相同且經驗證的 X.509 憑證指紋相同。`public` 允許其他外掛讀取。相同套件名稱、憑證主體或公鑰不能取代指紋驗證。

<a id="topic-5"></a>

### 監聽 Asset 變更

在 Asset 宣告中設定 `listenable: true`，讓 `changeEvent` 指向本套件標準 Skill 匯出的 HookURL。每個 Asset 使用獨立的變更 Hook。訂閱方在 `actions.subscriptions` 中將它綁定到本套件 Skill 中傳回 `Promise<void>` 的 Action。

```json
{
  "actions": {
    "services": { "notes": { "source": "index.ts", "interface": "Notes" } },
    "subscriptions": [{
      "source": {"type":"hook","href":"minirp://hooks/com.example.notes/notes-changed"},
      "target": {"service": { "type": "action", "href": "minirp://actions/com.example.notes/notes" },"method":"refresh"}
    }]
  },
  "skills": [{
    "name": "Notes",
    "description": "Watch note changes.",
    "access": {"plugins": ["same-signer"]},
    "service": {"type":"action","href":"minirp://actions/com.example.notes/notes"},
    "documentation": {"type":"asset","href":"minirp://assets/com.example.notes/guide"}
  }],
  "assets": [{
    "id": "guide", "type": "file", "path": "guide.library",
    "mimeType": "application/vnd.sqlite3", "accessibility": "public"
  }, {
    "id": "notes", "type": "file", "path": "notes.txt", "mimeType": "text/plain",
    "writable": true, "listenable": true,
    "changeEvent": { "type": "hook", "href": "minirp://hooks/com.example.notes/notes-changed" }
  }]
}
```

```ts
interface Notes {
    /** This Asset's committed revision changed. */
    readonly notesChanged: HookField<AssetChangedEvent>;
    /** Refresh the local notes view. */
    refresh(input: { name: string; url: AssetURL; source: HookURL; sender: string;
        reason: string; size?: number; assets: { asset: AssetURL } }): Promise<void>;
}
```

宿主在可寫 Asset 的新版本提交成功後投遞 `asset.changed`。動態 Asset 的所有者可以在更新資料後呼叫 `await api.Assets.notifyChanged(api.Assets.url("summary"))`。只有宣告的動態 Asset 可手動通知。該事件源由宿主生成事件。

Action 收到 `url`、`source`、`sender`、`assets.asset` 及 `reason`。寫入的原因是 `write`，並帶新內容的 `size`。動態通知的原因是 `invalidate`。事件攜帶資源 URL，讀取時會取得對應預設的目前內容。宿主使用變更發生時的預設和語言投遞，只允許該預設中獲准讀取 Asset 的訂閱方接收。投遞前會為所有待通知的靜態訂閱方預留佇列位置；任一佇列已滿時通知發布失敗，不會只略過該訂閱方。`notifyChanged` 成功時返回已入隊的訂閱方數量。

<a id="topic-6"></a>

### 釋出並讀取一份動態文字

把範例裡的 `com.example.notes` 換成清單裡的 `packageName`。在 `actions.handlers` 宣告 `"summary": "summary"`，再新增這項 `Assets` 宣告。

```json
{"id":"summary","type":"dynamic","mimeType":"text/plain","accessibility":"public","handler": {"handler":"summary"}}
```

在入口登記處理器。宿主將 `api` 作為處理器的第二個參數傳入。輔助模組可把 `api` 作為參數接收。

```js
globalThis.handlers = {
    summary(_event, api) {
        return api.Text.encode("Ready");
    },
};
```

釋出後，PresetAgent 在目前外掛專案中用 `api.Ripgrep.search` 開啟 `minirp://assets/com.example.notes/summary` 並匹配 `Ready`。讀取會執行目前預設中已安裝的資源處理器。Assets 對獲准使用的 Agent 預設啟用，專案自檢入口只開放本專案已安裝的公開資源。

| API | 參數與結果 |
| --- | --- |
| `api.Assets.url(id)` | 同步生成本包資源的 URL。ID 語法無效時拋錯。 |
| `api.Assets.openRead(url, options?)` | 返回 `{name, mimeType, length, body, close}`。長度未知為 `null`，`body` 為 WHATWG 可讀位元組流。支援預設 reader、BYOB reader、非同步迭代和取消。呼叫方負責消費、釋放或取消。 |
| `api.Assets.openWrite(url)` | 返回標準 `WritableStream<Uint8Array>`，關閉時提交原子取代，取消時放棄變更。支援 writer、pipeTo 和 await using。 |
| `api.Assets.read(url, options?)` | 返回 `{mimeType, bytes:Uint8Array}`。適合小資源，最多讀 8 MiB。更大資源用 `open`。 |

智能體可把已獲授權的 Asset URL 傳給技能工具。對於這種呼叫，`api.Assets.openRead` 和 `api.Assets.read` 可開啟本次參數中傳入的資源，包括工作區附件和來自其他工具的資源。宿主在開啟時複查原始授權。智能體工具傳遞方式見 [技能文件](skills-settings.md)。

智能體可在 Markdown 回答裡連結到已獲授權的 Asset，點選後開啟系統儲存視窗。OpenUI 的 `Link` 支援相同的下載方式，`Image` 可以載入 PNG、JPEG、GIF、WebP、AVIF 等柵格圖片。讀取範圍限定在對應的回覆或卡片。會話自建檔案和已分享的檔案版本隨 Room 或存檔匯出。

`Search` 為擷取頁和搜尋條目提供受管搜尋快取的唯讀 Asset URL。頁正文是 Markdown，條目是 JSON。快取保存在目前 Room 或預設的 `searchCache` 唯讀 Library 中，宿主透過標準 Library 交易寫入完整記錄，分支和存檔保留對應的資料庫快照。歷史 `research` 位址和舊研究 Asset 仍可讀取。快取資源隨 Room 或預設存檔匯出。宿主按內容雜湊儲存正文，並在匯入時驗證。

<a id="topic-7"></a>

## 預設聊天背景

在預設所屬的簽名外掛中宣告圖片、GIF 或短影片 Asset。外掛清單的 `presetId` 必須與預設 UUID 一致，外掛作用域也須覆蓋該預設。預設智能體使用 `PresetEditing` 中的 `catalog.library` 查詢資源，再用 `appearance.background_url` 配置背景。常用格式包括 PNG、JPEG、WebP、GIF、MP4 和 WebM。影片按靜音迴圈播放。

預設儲存在 `appearance` 中。`background_url` 是已宣告的 Asset URL，`background_blur` 預設開啟，`theme_color` 可用 `#RRGGBB` 覆蓋從背景提取的主題色。動圖和影片使用預覽影格取色，播放時主題色保持穩定。`background_url` 或 `theme_color` 傳空字串可清除對應設定。Android 12 及以上支援背景模糊。聊天頁還會按淺色或深色模式調整背景明暗。背景資源也會隨其所屬外掛一起匯出。

**HEIF → JPEG** 本例只適用於背景專用的外掛。請 PresetAgent 建立新專案或開啟指定的背景專案。由 PresetAgent 在目前專案中啟用 FFmpeg、PluginDev、Library 和 Assets，填入附件的實際 AssetURL。先偵錯，獲授權後再發佈，核對預設目錄中的安裝網址。

```js
async function installBackgroundFile(src) {
  const fs = api.ContainerFS
  const root = await api.Storage.getContainer("pluginDraft")
  const file = await fs.getFile(root, "postcard.jpg", {create:true, mime:"image/jpeg"})
  const dst = await fs.open(file, ["read","write"])
  try {
    const r = await api.FFmpeg.run({readAssets:[src], assetUrl:dst,
      args:["-nostdin","-y","-v","error","-i",src.href,"-frames:v","1","-c:v","mjpeg","-q:v","2","-f","image2pipe","pipe:1"]})
    if (r.exitCode !== 0) throw new Error(r.stderr)
  } finally { await fs.close(dst) }
  const url = await fs.open(await fs.getFile(root,"manifest.library"), ["read","write"])
  try {
    await using db = await api.Library.transform(url)
    const m = await db.get("manifest","root")
    const asset = {id:"postcard",type:"file",path:"postcard.jpg",mimeType:"image/jpeg",accessibility:"public"}
    m.assets = [...(m.assets || []).filter(a => a.id !== asset.id), asset]
    await db.put("manifest",m,"root")
    await db.finish()
    return {type:"asset", href:"minirp://assets/" + m.packageName + "/" + asset.id}
  } finally { await fs.close(url) }
}
return await installBackgroundFile({type:"asset", href:"REPLACE_WITH_ATTACHMENT_ASSET_URL"})
```

同一背景可在主 Asset 上加 `backgroundVariants`，用 `square`、`landscape` 和 `portrait` 指向同一外掛內的 Asset ID。三個畫幅可按需填寫。應用根據可用顯示區域切換畫幅，寬高相近時選方形。匹配項缺失時使用主 Asset。`catalog.library` 在主 Asset 下的 `variants` 欄位中列出畫幅 URL。`background_url` 始終儲存主 Asset URL，引用的畫幅檔案隨外掛一起打包。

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

- `api.Assets.describe(url)` 返回已授權資源的 MIME 型別、來源、名稱和已知大小。
- `await api.Text.encode(text, {encoding?})` 返回 `Uint8Array`，`await api.Text.decode(bytes, {encoding?})` 回傳字串。使用 `.trim()` 等字串方法前先等待 Promise。支援 UTF-8、UTF-16LE、UTF-16BE，每次最多 64 KiB，非法字元序列會報錯。`await api.Text.read(url, {encoding?, offset?, length?})` 分頁讀取文字，優先使用附件處理器提取的文字，檔案讀取可按位元組順序標記選擇編碼。
- `api.FFmpeg.run(command)` · `api.FFprobe.run(command)` · `api.Curl.run(command)` — 直接在主機上執行 FFmpeg 和 ffprobe，無需啟動 Linux 工作區。請在參數中使用已授權的 Asset URL 並宣告所有輸入和輸出。
- `{args, readAssets?, writeAssets?, stdinAsset?, assetUrl?, seconds?}` → `{exitCode, stderr?, assetUrl?, writtenAssets, bytes, output?, timedOut?}`
- `api.Pdf.metadata(url)` 查詢頁數等文件資訊。`api.Pdf.renderPage(url, {page?})` 將單頁渲染為 PNG，頁號從 1 開始。`api.Pdf.createPage(imageUrl)` 從一張圖片生成單頁 PDF。

宿主跨語言傳輸時，每次最多傳 64 KiB 原始位元組，保留 TypedArray 的檢視範圍。動態生成最多 128 MiB，`options` 序列化大小最多 8 KiB，每個呼叫最多開啟 16 條流，Asset 巢狀最多 8 層。控制代碼開啟 5 分鐘後會自動關閉並釋放名額，包括一直沒有讀取的控制代碼。資源所屬外掛更新或解除安裝時，宿主會撤銷由應用開啟的舊控制代碼。
<a id="topic-9"></a>

## HTTP、Picker 和附件

| API | 權限 | 參數與結果 |
| --- | --- | --- |
| `api.Curl.run` | `http` | 每次請求僅允許一個已宣告的 HTTP(S) 來源。禁止自動重新導向、代理和本機路徑。憑證請使用 Secrets。 |
| `api.Picker.media` | `picker` | `{type?}`，型別 `image`、`video` 或 `both`。Android 使用系統 Photo Picker。 |
| `api.Picker.file` | `picker` | `{mimeTypes?}`，支援具體 MIME 或通配型別。Android 使用系統文件選擇器，桌面互動模式使用檔案選擇器。 |
| `api.Attachments.open` | 目前呼叫的檔案授權 | `{id}` → 和 `api.Assets.openRead` 相同的流結構。使用者選擇或附件處理事件授權的檔案才能開啟。附件流的 MIME 中繼資料以 picker 或附件事件給出的型別為準。 |

Picker 返回 `{files:[{id,name,mime}]}`。使用者取消時 `files` 為空。檔案 ID 是宿主引用，只能在拿到相應授權的呼叫裡開啟。

附件型別宣告 `{id,name,mimeTypes,handler,thumbnail?}`。處理器從 `event.attachment` 得到檔案，返回 `{text}` 給模型，最多 64000 字元。轉換附件在模型請求中以文字表示，原檔案隨對話儲存。 `thumbnail` 是私有影像 Asset ID，MIME 必須為 PNG、JPEG 或 WebP。宿主給動態資源繫結附件引用，在 UI 需要時按 Asset URL 拉取並獨立顯示。

## 知識庫

簽名外掛可宣告公開 Library 與條目。`access.read` 和 `access.write` 按 Agent 角色授權；`"*"` 代表所有角色，空清單拒絕所有角色。省略讀取權限即允許讀取，省略寫入權限即唯讀。寫入還要求外掛在目前預設中啟用，且 Asset 宣告 `"writable": true`。使用 `api.Storage.getLibrary("catalog")` 尋找已授權條目。

公開知識目錄 `getLibrary("catalog")` 的 `entries` 倉庫使用 AssetURL 物件作為鍵，每筆記錄包括 `assetUrl: AssetURL`、`library: AssetURL`、`title`、`description` 和 `writable`。將條目的 `assetUrl` 物件直接用於讀取、搜尋或已授權的編輯；`library` 指向所屬 Library 的索引 Asset。

`searchCache` 沿用搜尋快取原有的 Room 或預設範圍，對 Agent 和插件唯讀。用 `await api.Library.read(await api.Storage.getLibrary("searchCache"))` 開啟；`queries` 按搜尋詞保存完整結果記錄，`pages` 按 WebURL 保存完整網頁記錄，記錄中的 `assetUrl` 指向對應研究 Asset。舊 `research` 位址仍可唯讀讀取。宿主以標準 Library 交易所寫入新搜尋結果。

以子代理 ID 作為 `to`，透過 `api.Communications.sendMessage` 傳送後續指示。使用目前獲准的 `chatSend` 發布聊天訊息。 `chatSend` 與 `sendMessage` 的選用 `attachments` 參數為已授權的 `AssetURL[]`，例如 `[assetUrl]`，其中每個項目都是 `{type:"asset",href:...}` 物件，並授予收件者讀取權。本文 `text` 仍是文字，需要 Markdown 連結時使用 `assetUrl.href`。

舊 Room 封存檔中的字串 `asset_urls` 由遷移層轉換，公開訊息 API 的附件參數採用 AssetURL 物件。
