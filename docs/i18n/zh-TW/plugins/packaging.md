<a id="topic-1"></a>

# 打包、安裝與除錯

<!-- doc-languages -->
[简体中文](../../../plugins/packaging.md) · **繁體中文** · [English](../../en/plugins/packaging.md) · [日本語](../../ja/plugins/packaging.md) · [한국어](../../ko/plugins/packaging.md) · [Español](../../es/plugins/packaging.md) · [Français](../../fr/plugins/packaging.md) · [Deutsch](../../de/plugins/packaging.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 建立憑證、打包和驗籤

在專案根目錄執行以下命令。開發可用本地憑證，正式發布可用自己的 PKCS#12 憑證。要共享 `protected` Asset，須在清單設定相同 groupId 並用同一憑證簽署。請備份憑證和私鑰；更新已安裝套件須使用同一憑證。

macOS ARM64 的打包工具在記憶體中讀取 PFX。請使用只含目標簽署私鑰的 PFX，可以保留完整憑證鏈。工具會拒絕包含多個簽署身分的 PFX，避免更新時選錯憑證。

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

- 在 Android 或桌面 WebUI 開啟「設定 → 外掛」，選擇已簽署的 `.plugin` 檔案。確認之前，核對套件名稱、簽署指紋、權限與允許的網路來源。
- 從清單開啟第三方外掛的詳細資訊，可啟用、停用、調整預設作用域、匯出原始簽署套件或解除安裝。內建外掛固定啟用，沒有獨立套件。外掛已啟用、適用於目前預設並宣告執行入口時，可以在詳細資訊中點按「執行」。外掛也可在其中提供設定或 Markdown 頁面。
- `stream-example` → `sizes.library` → `sizes` → `api.environment.chat + "/last-size"`
- 遷移舊套件時使用 `manifest.library`，保留套件名稱、短 ID 與簽署憑證。依[遷移說明](foundations.md)更新 Skill 和文件，再重新簽署。舊的未簽署資料庫與已簽署的套件身分分開儲存。

<a id="topic-4"></a>

## 歸屬預設

預設自己的外掛在簽名前把 `presetId` 寫入 `manifest.library`，值為預設的小寫 UUID。由 PresetAgent 在外掛專案中建立和發佈的外掛由宿主填寫該欄位。預設包和存檔包均攜帶歸屬該預設的原始簽名包，匯入時重新驗籤，新裝外掛的作用域預設為該預設。歸屬決定外掛隨哪個預設匯出，執行作用域繼續由宿主管理。舊版已釋出草稿可由本地部署記錄核對歸屬和簽名。

<a id="topic-5"></a>

## 除錯與釋出

PresetAgent 使用 `PluginDev.projectList`、`projectOpen` 和 `projectCreate` 管理目前預設的草稿。如需啟用，請單獨呼叫 `activateSkill` 並傳入 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`，在下一次模型請求中開啟要處理的草稿。切換專案或執行下列檢查前，請先關閉草稿的所有檔案控制代碼。

```js
const dev = await api.Skills.open("PluginDev")
return await dev.pluginDebug({})
```

該呼叫簽名、校驗並載入草稿。載入成功只能證明入口可載入，還要實際呼叫 Skill 驗證業務行為。測試內部處理函式時，將草稿宣告的 Hook URL 指定為 `handler`，在 `event` 中加入處理函式所需欄位。事件名稱預設為 `actions.invoke`。`result` 是直接呼叫處理函式的結果。驗證 Skill API 時，從已授權的外掛呼叫其 Skill 用戶端，或以角色相符的 Agent 啟用 Skill 後在 Code Mode 呼叫。參閱[在預設的外掛專案中開發](getting-started.md#topic-2)。

除錯呼叫的 `handler` 須為此套件已宣告處理函式的 HookURL。使用 `parseURL("minirp://hooks/<owner>/<handler>", "hook")`，換成實際套件名稱與處理函式 ID，或使用已取得的同一個 HookURL 物件。主機會將除錯事件的 `event.url` 設為 HookURL 物件。

普通草稿除錯提供 `preset` 和本次呼叫的 `session`。它可以存取隔離的設定、資料庫和本專案的資源、Actions。涉及 `chat` 或 `room` 狀態的卡片，可在一次 `api.OpenUI.preview` 呼叫裡用 `handler` 寫入初始資料再渲染。需要真實網路、檔案選擇器、模型、Harness 或另一個外掛配合的部分，留到安裝後從對應入口驗證。

擷取成功時，`api.OpenUI.preview` 可以傳回 PNG 的 `assetUrl`。以 `api.Assets.openRead` 讀取，用完後關閉。

資料庫作用域不可用時，回傳結果會列出請求的作用域和目前事件提供的作用域。需要 `chat` 或 `room` 的 Action 應從具備該上下文的入口驗證。測試卡片時可透過卡片預覽初始化隔離的聊天資料。

<a id="topic-6"></a>

### 驗證已部署的外掛

1. 使用者明確要求發佈時，呼叫 `pluginPublish`。有可獨立執行的測試時，傳入在草稿中驗證過的 `handler`、`event` 和 `expectedResultJson`。宿主用隔離資料測試簽名草稿，透過後才安裝。省略 `handler` 時，宿主驗證指令碼能載入。更新保留已有設定，尤其要確認目前預設可以使用這個外掛。

   第一次用 `pluginDebug` 省略預期結果，核對實際返回是否滿足業務要求。如果回傳結果為 `{"ok":true,"result":{"count":2}}`，釋出時傳 `"expectedResultJson":"{\"count\":2}"`。宿主解析這段 JSON，再精確比較欄位、型別和陣列順序。已有呼叫也可以用 `expectedResult` 直接傳 JSON 值，一次只傳其中一個欄位。
2. 選一個使用者實際會用的入口和一組測試資料。例如技能宣告給 ChatAgent 時，在目標預設的測試聊天裡讓角色報告「已交班」再顯示狀態卡，看工具軌跡及卡片文字。宣告給 PresetAgent 的技能，可由 PresetAgent 啟用後呼叫一次。帶有 `plugin.command` 的外掛可在 Android 或桌面 WebUI 的外掛詳細資訊中點按「執行」。設定、附件或宿主事件則分別開啟設定、選擇測試附件、觸發相應事件。
3. 檢查使用者關心的結果。要儲存狀態就再讀一遍，要通知另一個智能體就觀察接收方的訊息或實際狀態變化。記錄觸發入口、輸入、期望值和實測值。`queued` 或 `accepted` 回傳結果只說明請求已排隊。

釋出返回外掛的 `id`、`packageName`、`enabled`、`scope` 和 `verification`。安裝後宿主會用新隔離資料復跑同一項檢查，在 `verification` 中報告實際測試的 `generation` 和結果。`verification.ok:false` 表示外掛已安裝，但安裝後的檢查失敗。用 `pluginVerify` 提交同樣的參數，可對目前安裝版本複測。它讀取已安裝的程式碼，也遵守草稿除錯的隔離限制。

結果不匹配時，回傳結果會標明失敗的階段，並完整列出預期和實際 JSON 的型別及內容，不截斷診斷。核對欄位、型別和陣列順序。如果顯示預期為字串、實際為物件或陣列，檢查是否把序列化文字傳給了 `expectedResult`。在 `exec` 中把錯誤作為結果傳回時，只有 `exec` 向模型投影才按預算壓縮並提供完整結果的 Asset URL。

部署和專案修復都由同一預設中的 PresetAgent 完成。PresetAgent 可以直接驗證自己能用的入口。若入口屬於其他角色或需要點按用戶端，就說明應在哪個對話或介面操作、預期會看到什麼。報告中把等待實測的行為標為待驗證。若實測出現偏差，在同一外掛專案中依實際回傳值或介面現象修復並複測。

<a id="topic-7"></a>

### 手動排查

先用打包工具抓清單和簽名錯誤，再分別驗證安裝、Hook、資源讀取和取消。給大資源優先使用 `api.Assets.openRead`，逐塊處理並在退出時取消 reader。透過 `api.Library` 儲存跨呼叫或程序的狀態，透過模組變數儲存可重建的快取。測試兩個外掛共享資源時，要分別覆蓋同憑證、不同憑證和私有 Asset。

外掛失敗由宿主上報 `plugin_error`，錯誤包含外掛短 ID 和失敗訊息。回呼中應顯式處理來自宿主 API 的 Promise 拒絕。同一個外掛的 Hook 可以與本外掛的資源生成交錯執行，更新共享狀態時要考慮 `await` 間的順序。升級和復現版本問題時記錄 SDK API 版本、包名、憑證指紋和相關 Hook URL。

## 升級舊外掛

打包器始終在簽署清單寫入 `skillContractVersion: 5`；一般執行環境與套件讀取會在讀取舊 guide 或執行 JavaScript 前直接拒絕較舊版本。原始簽署套件與簽署者身分保持不變。若要從可信的舊簽署套件取得可編輯的 v5 草稿，在舊外掛維持停用時使用明確的離線移轉命令：

```sh
dotnet run --project sdk/MiniRP.Plugin.Tool -- migrate <legacy.plugin> <new-draft-dir> [expected-signer-fingerprint]
```

只有這個明確入口會讀取舊 guide；它拒絕錯誤簽章、損壞 guide 與已佔用的目標，且從不執行舊 JavaScript。使用原簽署者封裝並驗證草稿，異簽會被拒絕。保留原始簽署套件與資料。舊訂閱若缺少目前契約或可驗證的授權，需要在會話中以標準 Flow 重新登記；已入箱訊息保留。舊外掛停用期間，該預設的修復與設定入口仍可用，其他預設不受影響。

舊 `PluginAgent` 工作進程及其記錄只保留為唯讀歷史，不能繼續訊息、恢復、歸檔或重新建立，舊 `agent-plugin` 範本也不能用於建立子代理。開啟預設或外掛專案清單時，宿主會把舊工作進程中可識別的草稿登記為副本，保留原包名、原始碼、簽名材料和既有部署記錄；原工作進程目錄保持不變。PresetAgent 會用 `PluginDev.projectList()` 找出標示為 `legacy: true` 的項目，再用 `projectOpen({id})` 開啟要修復的草稿。

先檢查原專案的原始碼、包名、簽名和預設作用域。舊包保持停用，不能透過執行舊入口來遷移自身。舊 `manifest.json` 可解析時會轉換為 `manifest.library`；清單損壞，或與已有的 `manifest.library` 衝突時，用 ContainerFS 檢視、備份並修復，解決衝突前建置會失敗。缺少原始碼時宿主會在登記副本中建立最小修復起點；缺少簽名材料時明確報告缺項，保留原包，不要換簽或擴大授權來繞過驗證。繼續使用專案儲存的原簽名者；發佈回到同一外掛 ID 和包身份，保留其他外掛、使用者資料、世界和歷史。

引入破壞性變更時，按外掛和預設分別遷移。驗證新版可讀、舊資料可恢復、安裝後入口可用，再恢復依賴它的功能。測試應包含損壞包與正常包並存、更新過程中退出和同一升級重複執行。
