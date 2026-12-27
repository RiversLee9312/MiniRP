<a id="topic-1"></a>

# 網頁搜尋

<!-- doc-languages -->
[简体中文](../../../presets/search.md) · **繁體中文** · [English](../../en/presets/search.md) · [日本語](../../ja/presets/search.md) · [한국어](../../ko/presets/search.md) · [Español](../../es/presets/search.md) · [Français](../../fr/presets/search.md) · [Deutsch](../../de/presets/search.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 網頁搜尋是什麼

預設的 `search_enabled` 是整份預設共用的網頁搜尋開關，預設開啟。開啟後，聊天角色、EnvAgent 和 PresetAgent 可以使用統一的 `Search` 技能查詢真實網頁。它們共用同一套搜尋與擷取設定及快取，不再委派給獨立的搜尋智慧體。關閉後，`Search` 技能、`search` 和 `openUrl` 不再可用；既有的搜尋快取仍可按 Room 或預設讀取，重新開啟後繼續使用。

搜尋只向設定的搜尋 API（DeepSeek、Tavily、Exa 或 Brave Search）請求，未設定或失敗時嘗試 Mwmbl 免金鑰搜尋。宿主不會改寫查詢，也不會用本機瀏覽器驅動搜尋引擎。`search({query, limit?})` 回傳完整結果記錄，`limit` 是最大回傳筆數（1–50，預設 8），實際回傳可能更少；Tavily 和 Brave Search 每次請求最多回傳 20 筆。結果和網頁正文會寫入唯讀 `searchCache` Library 與受管 Asset，Agent 和插件不能直接寫入快取。

`openUrl({url, backend?})` 讀取網頁 Markdown。預設的 `auto` 先重用快取，再依宿主擷取策略先呼叫設定的擷取 API（DeepSeek、Tavily 或 Exa）；只有 API 失敗、回傳空正文或明確回報截斷時，才回退到無模型的本機瀏覽器。`backend` 可明確選擇 `api`、`local` 或 `api_then_local`。本機瀏覽器會執行頁面 JavaScript 並擷取完整正文，不會讓模型點擊、捲動、驅動搜尋引擎或編造頁面內容。本機擷取會在有限時間內等待正文 DOM 與同源內嵌框架穩定；無法讀取的內嵌框架標記為 `partial`，等待逾時標記為 `unknown`，兩者都不宣稱完整。桌面版為本機擷取使用隔離瀏覽器設定；Android 目前不提供隔離瀏覽器設定，自動擷取只呼叫 API，並拒絕明確的 `local`。桌面版本機正文擷取使用 Defuddle 0.19.13 清理範本雜訊，保留 GFM 表格、絕對連結和完整長正文；同源內嵌框架的正文會附加到結果末尾。

PresetAgent 在建立預設時詢問使用者是否允許網頁搜尋，並把選擇寫入 `preset.library` 的 `search_enabled` 布林欄位。已有明確選擇或授權時直接採用，尚未決定時再詢問。舊預設的 `agentic_search` 無論原先為 true 或 false 都曾允許搜尋，讀取時遷移為 `search_enabled = true`，並保留原檔案備份。

<a id="topic-3"></a>

### 設定範圍

- `templates/chat.library → template → root → instructions` 寫角色或主持人的行為、表達方式、可以做的決定和與玩家的邊界。
- 搜尋結果和網頁是外部證據，世界設定由 `world.summary`、`world.rules`、`canon` 和階段策略記錄；給聊天角色的指令從角色視角寫，把幕後設定留在世界和預設設定中。
- `search_enabled` 是整份預設共用的唯一網頁搜尋開關，不再按角色或模式分別委派。關閉後既有搜尋快取仍可讀取，重新開啟即可繼續搜尋。
