<a id="topic-1"></a>

# 打包、安裝與除錯

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · **繁體中文** · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · [Español](../../es/plugins/packaging.md) · [Français](../../fr/plugins/packaging.md) · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 建立憑證、打包和驗籤

下面的命令在專案根目錄執行。為開發簽名使用本地憑證，正式釋出可使用自己的 PKCS#12 憑證。在需要讓多個外掛共享 `protected` Asset 時，用同一張憑證籤這些包。保持憑證與私鑰備份，更新已經安裝的包時需要同一張憑證。

1. 在目前終端設定 `MINIRP_SIGNING_PASSWORD`，簽名工具從環境變數讀取密碼。把金鑰存放在包目錄以外。倉庫的 `.gitignore` 會遮蔽 `.keys/` 和 `.pfx`。
2. 準備目錄並生成含私鑰的憑證。以下為 PowerShell 範例。

       New-Item -ItemType Directory -Force .keys, artifacts/plugins
       dotnet run --project sdk/MiniRP.Plugin.Tool -- certificate .keys/dev.pfx

3. 打包並核對包名和憑證的 SHA-256 指紋。

       dotnet run --project sdk/MiniRP.Plugin.Tool -- pack examples/stream-assets/plugin .keys/dev.pfx artifacts/plugins/stream-example.plugin
       dotnet run --project sdk/MiniRP.Plugin.Tool -- verify artifacts/plugins/stream-example.plugin

打包工具拒絕覆蓋既有輸出。每次打包使用新產物名或移動上一個產物。安裝包為 ZIP，壓縮後和解包後的大小上限均為 128 MiB，至多 256 個條目。簽名為 detached CMS，存放在 `META-INF/minichat.p7s`。簽名輸入固定為 UTF-8 位元組，首行為 `MCPLUGIN/2`，之後按條目名 ordinal 升序，每行是大寫 SHA-256 十六進位摘要、TAB、準確條目名、LF，結尾有 LF。簽名條目不參與摘要。憑證用來證明包的簽章身分，允許自我簽署。

使用 `.mjs` 入口時，將匯入的檔案放到原始碼目錄的對應位置，草稿專案則關聯到對應包內路徑。每個模組都參與簽名。打包會檢查清單和檔案限制，執行草稿除錯或已安裝外掛時才會檢查匯入與執行。呼叫用到匯入程式碼的 Action，確認實際回傳值。見[多檔案 JavaScript](getting-started.md#topic-4)。

<a id="topic-3"></a>

## 安裝和驗證

- Android 在「設定 → 外掛」選擇已簽名的 `.plugin`。檢查安裝確認中的包名、憑證指紋、權限和網路來源（origin）。安裝後可執行範例，並可從設定開啟範例宣告的 Markdown 頁。
- Android 在「設定 → 外掛」點按外掛開啟詳情。第三方外掛可以啟用、停用、調整預設作用域、匯出或解除安裝。「匯出」透過系統檔案選擇器儲存原始簽名 `.plugin` 包。桌面可用 `/plugin-export stream-example stream-example.plugin`。內建外掛保持啟用，沒有獨立安裝包。
- 桌面輸入 `/plugin-install path/to/stream-example.plugin`，用 `/plugins` 檢視，用 `/plugin-run stream-example` 執行，用 `/plugin-remove stream-example` 解除安裝。互動檔案選擇需要圖形終端會話。
- 測試範例時先開啟一場聊天。它會生成 1,000,003 位元組並按塊消費，將大小寫到外掛 chat DB 的 `stream-example/last-size`。可在另一個除錯 Hook 裡用 `api.db.get({scope:"chat",key:"stream-example/last-size"})` 核對。
- 從舊版包遷移時，加入 `packageName`，設 `apiVersion:2`，把回呼集中登記到 `actions.handlers`，把所有事件和回呼宣告改成 Hook URL，重新簽名。安裝 API 接受已簽名的 v2 包。已在舊版安裝的包有相容讀取路徑，舊的未簽名 DB 與新簽章身分分開儲存。

<a id="topic-4"></a>

## 歸屬預設

預設自己的外掛在簽名前把 `presetId` 寫入 `manifest.json`，值為預設的小寫 UUID。透過預設委派建立的外掛由宿主填寫該欄位。預設包和存檔包均攜帶歸屬該預設的原始簽名包，匯入時重新驗籤，新裝外掛的作用域預設為該預設。歸屬決定外掛隨哪個預設匯出，執行作用域繼續由宿主管理。舊版已釋出草稿可由本地部署記錄核對歸屬和簽名。

<a id="topic-5"></a>

## 除錯與釋出

PluginAgent 啟用 `plugin-dev` 後，用 `plugin_debug({})` 簽名、驗證並載入草稿。要檢查某個行為，傳入草稿宣告的 Action URL 作為 `handler`，並在 `event` 中放入該處理器讀取的欄位。省略事件名時預設為 `actions.invoke`。返回的 `result` 是這次直接呼叫處理器的結果。`skill.tool` 事件由宿主在真實智能體呼叫工具時建立，屆時也會檢查角色、Skill 啟用狀態和資源授權。可執行的參數和預期值見[第一次接手草稿](getting-started.md#topic-2)。

普通草稿除錯提供 `preset` 和本次呼叫的 `session`。它可以存取隔離的設定、資料庫和本專案的資源、Actions。涉及 `chat` 或 `room` 狀態的卡片，可在一次 `plugin_card_preview` 呼叫裡用 `handler` 寫入初始資料再渲染。需要真實網路、檔案選擇器、模型、Harness 或另一個外掛配合的部分，留到安裝後從對應入口驗證。

資料庫作用域不可用時，回傳結果會列出請求的作用域和目前事件提供的作用域。需要 `chat` 或 `room` 的 Action 應從具備該上下文的入口驗證。測試卡片時可透過卡片預覽初始化隔離的聊天資料。

<a id="topic-6"></a>

### 驗證已部署的外掛

1. 委派要求部署時，呼叫 `plugin_publish`。有可獨立執行的測試時，傳入在草稿中驗證過的 `handler`、`event` 和 `expected_result_json`。宿主用隔離資料測試簽名草稿，透過後才安裝。省略 `handler` 時，宿主驗證指令碼能載入。更新保留已有設定，尤其要確認目前預設可以使用這個外掛。

   第一次用 `plugin_debug` 省略預期結果，核對實際返回是否滿足業務要求。如果回傳結果為 `{"ok":true,"result":{"count":2}}`，釋出時傳 `"expected_result_json":"{\"count\":2}"`。宿主解析這段 JSON，再精確比較欄位、型別和陣列順序。已有呼叫也可以用 `expected_result` 直接傳 JSON 值，一次只傳其中一個欄位。
2. 選一個使用者實際會用的入口和一組測試資料。例如技能宣告給 ChatAgent 時，在目標預設的測試聊天裡讓角色報告「已交班」再顯示狀態卡，看工具軌跡及卡片文字。宣告給 PresetAgent 的技能，可由 PresetAgent 啟用後呼叫一次。帶 `plugin.command` 的外掛可從 Android 外掛詳情點執行，或在桌面輸入 `/plugin-run <插件短 ID>`。設定、附件或宿主事件則分別開啟設定、選擇測試附件、觸發相應事件。
3. 檢查使用者關心的結果。要儲存狀態就再讀一遍，要通知另一個智能體就觀察接收方的訊息或實際狀態變化。記錄觸發入口、輸入、期望值和實測值。`queued` 或 `accepted` 回傳結果只說明請求已排隊。

釋出返回外掛的 `id`、`packageName`、`enabled`、`scope` 和 `verification`。安裝後宿主會用新隔離資料復跑同一項檢查，在 `verification` 中報告實際測試的 `generation` 和結果。`verification.ok:false` 表示外掛已安裝，但安裝後的檢查失敗。用 `plugin_verify` 提交同樣的參數，可對目前安裝版本複測。它讀取已安裝的程式碼，也遵守草稿除錯的隔離限制。

結果不匹配時，回傳結果會標明失敗的階段，並列出預期和實際 JSON 的型別及內容摘要。核對欄位、型別和陣列順序。如果顯示預期為字串、實際為物件或陣列，檢查是否把序列化文字傳給了 `expected_result`。要檢視超長結果的完整內容，用同一組參數呼叫 `plugin_debug` 或 `plugin_verify`，省略預期結果欄位。

PluginAgent 的會話提供內建外掛技能。把部署結果和真實入口的測試步驟交給 PresetAgent。PresetAgent 可以直接驗證自己能用的入口。若入口屬於其他角色或需要點按用戶端，就說明應在哪個對話或介面操作、預期會看到什麼。報告中把等待實測的行為標為待驗證。若實測出現偏差，將實際回傳值或介面現象交回原 PluginAgent，使它能在同一專案修復並複測。

<a id="topic-7"></a>

### 手動排查

先用打包工具抓清單和簽名錯誤，再分別驗證安裝、Hook、資源讀取和取消。給大資源優先使用 `assets.open`，逐塊處理並在退出時取消 reader。透過 `api.db` 儲存跨呼叫或程序的狀態，透過模組變數儲存可重建的快取。測試兩個外掛共享資源時，要分別覆蓋同憑證、不同憑證和私有 Asset。

外掛失敗由宿主上報 `plugin_error`，錯誤包含外掛短 ID 和失敗訊息。回呼中應顯式處理來自宿主 API 的 Promise 拒絕。同一個外掛的 Hook 可以與本外掛的資源生成交錯執行，更新共享狀態時要考慮 `await` 間的順序。升級和復現版本問題時記錄 SDK API 版本、包名、憑證指紋和相關 Hook URL。
