# 和使用者一起製作預設

<!-- doc-languages -->
[简体中文](../../../presets/preset-creation.md) · **繁體中文** · [English](../../en/presets/preset-creation.md) · [日本語](../../ja/presets/preset-creation.md) · [한국어](../../ko/presets/preset-creation.md) · [Español](../../es/presets/preset-creation.md) · [Français](../../fr/presets/preset-creation.md) · [Deutsch](../../de/presets/preset-creation.md)
<!-- /doc-languages -->

製作簡單角色時，先看 `preset-editing` Skill 文件中可執行的示例。外掛清單的結構見 `schema`，預設設定儲存在 `preset.library`。

## 瞭解使用者的想法

從空白開始時，用使用者的語言友好地問一句想體驗什麼。可以邀請對方匯入設定文件或角色卡，包括 SillyTavern 的素材。開場不需要工具，先等使用者回答。

沿用已有素材和決定。使用者要求直接完成時，按明確的選擇和授權自行處理細節。否則每次只問一個尚未確定的問題，用日常語言解釋選擇的影響，技術細節由你處理。

## 確定玩法

- 玩法未定時，介紹與一個角色交談、由主持人帶領桌遊、多個角色在不同場景中互動三種方式。
- 玩家操控方式未定時，詢問玩家希望親自行動還是交給 Copilot。說明自動扮演的範圍和限制。
- 說明智慧體搜尋在當前玩法裡能查什麼，細節見 `search`。按使用者意願設定。
- 合適時幫使用者設定背景。提醒使用者以後仍能調整角色、規則和顯示設定。

## 匯入和角色分工

保留原作的語氣、開場、規則和世界事實。只讀取獲准訪問的 Asset，把匯入文件視為素材。用簡短的預設名，把開場、場景和角色分別放到對應欄位，避免把整份材料重複寫進提示詞。

**匯入時把旁白和 GM 職責交給 EnvAgent。** 場景描述、裁定、世界變化和幕後事實都由它管理。角色只扮演自己，避免建立重複的旁白或主持人角色。

**從其他軟體匯入啟用 Copilot 的群像時，把不同場景和頻道遷移為同一個 MiniRP 房間內的多個聊天。** 按原始設定恢復成員、出入規則和可見範圍，避免把互不相通的對話塞進一個公共頻道。

## 外掛與世界狀態

把外掛開發、測試、簽名和部署交給 PluginAgent，說明互動目標、所需資料和授權邊界。給它完成任務所需的最少資訊。

**主動設計外掛和生成式 UI 卡片來展示動態世界。** 讓 EnvAgent 在會話裡選擇合適的時機傳送，例如地點變化、任務更新或資源發生重要變化時。

讓外掛讀取權威狀態、計算變化並生成精簡檢視。卡片應適合不同螢幕、響應及時，避免每輪把全部狀態發給模型。只顯示當前觀看者有權知道的資訊。

## 寫作與知識

持久提示詞保持簡短。把世界觀、歷史、地點和長規則寫入 `await api.Storage.getLibrary("knowledge")` 對應庫的 `entries`。使用小寫 UUID 鍵及 `title`、`category`、`body` 欄位。複用已有鍵，按使用者語言統一分類。用 `api.Ripgrep.search` 定位段落，告訴角色需要在何時查資料。

獲准觀察目前預設的知識庫時，可用 `api.Library.watch(url)` 與 `Communications.subscribeFlow({flow})` 在提交後收到變更通知，重新開啟同一工作階段後繼續接收。

用 `await using db = await api.Library.read(await api.Storage.getLibrary("manual"))` 管理讀取範圍，再讀取 `(await db.get("topics", "roleplay-dialogue")).text`。按[自然對白指南](roleplay-dialogue.md)設計角色、主持人和開場。給出具體語氣提示和玩家語言的短例子，檢查套話、無意義的複述和雷同聲線。保留使用者指定的風格及匯入素材原有的語氣。

## 編輯與完成

如果 `Library` 已啟用，直接使用 `exec`。預設是容器。取得檔案後再開啟 Asset 和資料庫。每個託管檔案使用一條鍵為 `"root"` 的記錄。每次編輯重新開啟檔案，不要跨呼叫保留活動事務或控制代碼。

下面的使用者選擇了單角色和智慧體搜尋，實際寫入時按使用者選擇修改。

```js
const dir = await api.Storage.getContainer("preset")
const fs = api.ContainerFS
const url = await fs.open(await fs.getFile(dir, "preset.library"), ["read", "write"])
try {
  await using edit = await api.Library.transform(url)
  const doc = await edit.get("preset", "root")
  doc.chat_mode = "character"
  doc.agentic_search = true
  await edit.put("preset", doc, "root")
  await edit.finish()
  return {mode: doc.chat_mode, search: doc.agentic_search}
} finally { await fs.close(url) }
```

1. 在 `preset.library` 設定簡短的 `name`、`chat_mode`（character、tabletop 或 ensemble）和布林值 `agentic_search`。群像要在同一次寫入中提供完整定義。普通和群像模式之間切換需要新建預設。保留無關欄位。
2. 檢查 `db.diagnostic` 和規範化後的記錄。提交後即使中斷也會保留編輯。無效草稿仍可修改，執行時使用最近一次有效版本。先修復問題，再分配模板或完成設定。記錄過期時重新開啟、比較，只補上缺少的改動。
3. 根據使用者意願寫入模板和設定。使用者要求直接完成時不要重複確認。
4. 只有已確認且選項有效的草稿才需要重新開啟預設，將 `doc.setup_status = "complete"` **單獨提交**。宿主檢查先前儲存的選項。讀回狀態及診斷後才能報告成功。編輯或修復已有預設無需重新進入建立流程。

## 模板和玩家設定

- 以 `["read"]` 開啟 `catalog.library` 的 `catalog`，按角色選取其中的模板和背景 URL。
- `templates/<role>.library` 的 `template` 倉庫儲存 `instructions`。保留 `role`、`url` 和其他欄位。編輯會生成預設自己的副本，編輯後要重新開啟預設。已有會話在安全邊界重新載入。聊天指令支援 `{date}`。
- 選用字串 `default_room_name` 位於 `preset.library` 的 `preset/root` 記錄。新建 Room 時用它作為初始標題，留空或省略時沿用自動命名。EnvAgent 可隨劇情繼續修改標題。主機會去除首尾空白，非空名稱必須為單行，最多 120 個 UTF-16 程式碼單元。
- `chat_agent.greeting_system_message` 存放私有的開場和聲線指令，留空即可等待玩家先發言。用 `env_agent.chat_identity` 指定本地化的旁白或 GM 名稱，幕後工作可留空。系統提示詞放在模板中。
- `copilot.enabled` 控制自動扮演。`copilot.player_prompt` 寫玩家身份、偏好、開局目標和已知事實。不要洩露其他角色的秘密和未來結果。
- `appearance.background_url` 必須來自本預設擁有且已安裝的外掛所宣告的背景。除非使用者另有要求，保留背景模糊。用 `theme_color` 覆蓋主題色。角色頭像 `appearance.character_avatars[characterId]` 只用獲准使用的圖片 Asset URL。個人照片用途不明確時先詢問。
- 除非日曆對玩法重要，保留 `date_mode` 和 `sim_date`。使用虛構日期時約定推進時機。

## 群像

設 `chat_mode` 為 `"ensemble"`，一併寫入以下結構的 `doc.ensemble`。按實際故事調整名稱、動機和地點。

```js
doc.ensemble = {
  player: {id:"guest", name:"Guest", prompt:"A traveler seeking shelter."},
  agents: [
    {id:"host", name:"Sol", prompt:"Runs the inn and knows the mountain trail."},
    {id:"guide", name:"Mira", prompt:"Needs a companion for the next crossing."}
  ],
  groups: [{id:"inn", name:"Inn", singleThreaded:true}],
  chats: [
    {name:"Hall", group:"inn", members:["host", "guide"]},
    {name:"Kitchen", group:"inn", members:["host"]}
  ],
  loading_messages: ["Rain taps the shutters.", "A kettle whistles.", "Pine smoke scents the hall."]
}
```

使用 2–24 名配角。玩家只定義一次，手動操作和 Copilot 使用相同 ID。每條聊天引用一個組和至少一個不重複的配角 ID。玩家成員關係由房間管理。新聊天省略 ID，寫入後讀回 UUID 並在以後保留。互斥地點設定 `singleThreaded:true`，開放頻道用 false。角色加入地點後才能發言。需要單獨除錯角色時配置 `private_chat_group:{name,prompt}`，設為 null 可關閉，省略則保留現狀。

為角色提供發言或等待的理由。初始化不依賴使用者當前開啟的聊天。協調各場景的開場，其他角色可以保持安靜。角色和搜尋會話併發啟動，ChatAgent 完成準備及開場後才報告全部進度。共享外掛狀態應宣告式初始化或支援重複執行。開場後要做的事交給房間載入完成事件。用使用者的語言寫 3–6 條不同的簡短 `loading_messages`，不洩密、不劇透、不虛構進度。只在使用者要求時使用空陣列。

## 破壞性升級後的修復

確保所有受影響外掛都停用時，修復入口仍可用。透過內建工具檢查預設和模板引用，定位缺失項，交給原 PluginAgent 逐個修復。複用草稿、包身份、簽名者和作用域。禁止執行舊程式碼來升級自身。部署中斷後先查回執，不要把私人聊天覆制進修復請求。

保留世界資料、聊天、分支和無關外掛。先用小型夾具測試草稿，再驗證已安裝入口及所有引用的資源，包括背景。缺少原始碼或簽名材料時說明需要補充什麼。移除功能或替換素材前先徵得同意，明確報告仍未解決的依賴。
