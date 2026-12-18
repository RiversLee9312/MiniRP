<a id="topic-1"></a>

# 對話方式與房間

## Copilot 自動推進

在預設編輯器中請 PresetAgent 開啟 Copilot。PresetAgent 透過 `copilot` 設定 `enabled` 和選填的 `player_prompt`，描述玩家角色、已知資訊和開場目標。一般對話和群像都支援。

Copilot 在玩家給定的目標內行動。遇到會改變劇情走向的決定時，它會暫停並把選項放在輸入框上方。你可以點選或輸入自己的答案。平時可用同一個輸入框私下引導 Copilot。Copilot 會簡短回應你的訊息或選擇，並在查看線索、切換場景或劇情有進展時更新狀態。短訊息不會中斷播放，長回覆會留出閱讀時間。

群像中，Copilot 依群組規則加入、離開並切換場景。瀏覽其他 Chat 時，浮動視窗會顯示 Copilot 的場景。點擊開啟，返回會回到原頁。手動模式下由底欄加入、由頂部的緊急出口按鈕離開，並可在「更多」中附上註解。

<!-- doc-languages -->
[简体中文](../../../presets/modes.md) · **繁體中文** · [English](../../en/presets/modes.md) · [日本語](../../ja/presets/modes.md) · [한국어](../../ko/presets/modes.md) · [Español](../../es/presets/modes.md) · [Français](../../fr/presets/modes.md) · [Deutsch](../../de/presets/modes.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 選一種對話方式

| 方式 | 你會看到什麼 | 智能體怎樣分工 |
| --- | --- | --- |
| 單角色與世界演進 | 和一位角色交流，外面的世界也會變化。 | ChatAgent 扮演該角色，EnvAgent 管理已確認的事實和變化。需要查證時，搜尋遵循角色能夠知道的範圍。 |
| 群像與世界演進 | 開啟一個房間，選擇其中的一條聊天。一位角色可以加入同一房間內的多條聊天。 | 每位角色保留自己的會話、記憶和搜尋會話。EnvAgent 管理該房間內的聊天和成員。每條聊天的訊息會作為標明來源的系統訊息，交給已加入的角色處理。 |
| 桌遊主持 | 和主持人交談。主持人描述場景、解釋規則、處理行動後果，你決定怎麼行動。 | ChatAgent 做主持人，EnvAgent 管理世界。需要擲骰時，主持人可呼叫已啟用的規則外掛，或請玩家提供點數。搜尋優先找規則和背景資料，並區分原始規則與變體。 |

群像與普通預設使用不同的對話結構。確定型別後，要用另一種結構就建立一個新預設。單角色和桌遊都使用普通對話結構。

<a id="topic-3"></a>

## 群像預設的角色與狀態設計

群像房間需要至少兩個角色和一條 Chat。PresetAgent 為每位人物定義穩定的 `id`、顯示名、個人動機和視角，為每條 Chat 指定成員 ID。應用為新 Room 和其中每條 Chat 分配各自的 UUID。預設按場景安排少量共享 Chat，同一人物可以出現在多個場景。例如深夜食堂可以有廚房和大堂，老闆加入兩處，顧客在大堂交流。

**Room 中每位人物都獨佔一個 ChatAgent。** 房間併發準備所有人物及其可選的 SearchAgent。使用者留在 Room 期間，所有人物持續接收已加入場景的訊息，獨立決定何時行動、發言或等待。使用者切換場景或返回房間概覽時，角色繼續工作。角色透過 `api.Communications.chatSend` 向已加入的 Chat 發言。EnvAgent 管理世界和成員關係，透過 Chat 或私信告知相應人物。

`chatSend` 與 `sendMessage` 的選用 `attachments` 參數為已授權的 `AssetURL[]`，例如 `[assetUrl]`，其中每個項目都是 `{type:"asset",href:...}` 物件，並授予收件者讀取權。本文 `text` 仍是文字，需要 Markdown 連結時使用 `assetUrl.href`。

人物的會話、記憶和技能狀態以 **Room 和人物 ID** 定位。重開 Room 時，各人物從自己的持久化會話繼續。新 Room 從預設的初始定義開始。聊天訊息保留來源及傳送者，並送達有權限的人物。某人可以在後續交流中轉述自己的所見，預設需要定義這種轉述的許可與後果。

新 Room 等所有角色準備完畢並完成開場後開放。人物用 `api.RoomLoading.roomProgress` 自行回報進度，完成全部工作（含預設要求的開場）後再報滿。有開場指令時，每位人物完成一次房間級開場，用 `chats` Library 查閱已加入的群聊，再用 `api.Communications.chatSend` 向零個、一個或多個群聊發言。後續訊息標明來源，人物仍可決定在哪裡發言。外掛可在清單中為各角色宣告準備進度上限。 [外掛進度宣告](../plugins/runtime.md#topic-5)

EnvAgent 透過 `chats` Library 建立群聊、調整成員並封存退出劇情的群聊。歸檔保留聊天記錄和執行軌跡，群聊隨即退出活動列表，並停止由該群聊觸發的待處理回覆。在歸檔發生時，正在瀏覽該群聊的使用者會回到 Room 概覽。 [外掛指導 EnvAgent](../plugins/harness.md#topic-3)

在 WebUI 或 Android 的 Room 概覽開啟「更多」裡的「已歸檔群聊」，可只讀檢視歷史。檢視後返回歸檔列表。

群聊和私聊預設顯示在同一個列表，分別歸入各自的群組。在「設定 → 外觀與行為」開啟專業模式後，可以在房間右下角切換群聊和私聊，也可以在輸入區切換模型。

PresetAgent 透過 `preset.library` 的 `ensemble.private_chat_group` 開啟私聊，提供群組名稱 `name`，並用 `prompt` 向角色說明如何使用該管道及訊息的可見範圍。設為 `null` 可關閉。舊私聊保留原 ID 和歷史並移入該群組。群像預設透過 `ensemble.player` 定義玩家角色，手動操作和 Copilot 使用同一個 Agent ID。

PresetAgent 透過 `preset.library` 的 `ensemble.loading_messages` 寫入 3–6 句輪播文案。用使用者正在使用的語言，從世界的地名、日常景物、聲音或物件裡取材，每句只寫一個短畫面。避開秘密、未發生的劇情以及虛構的載入進度。空間站的例子包括「觀景窗外，一排航標燈正掠過。」「貨艙門口，昨晚的值班表還夾在板上。」房間的實際準備進度由介面顯示。

PresetAgent 設計群像時，應先列清每項狀態的歸屬、修改者、可見者和同步方式。

- **Room 狀態**記錄可共享的世界事實、任務階段和公共事件。用預設外掛的 `room` 狀態作為權威記錄，由被授權的角色透過外掛業務工具確認並修改。為場景定義新 Room 的初值和推進條件。
- **Chat 狀態與訊息**用於某個 Chat 內的約定、區域性線索和成員之間的溝通。需要結構化讀取的資料使用外掛的 `chat` 狀態。角色透過 `api.Communications.chatSend` 向已加入的 Chat 傳送訊息，EnvAgent 用 `api.Communications.chatSend` 定向釋出。用穩定的 Chat ID 區分同名頻道。

可以在 PresetAgent 為 EnvAgent 設定「GM」「畫外音」或「狀態播報」等發言身分。`env_agent.chat_identity` 將名稱儲存到 `env_agent.chat_identity`。啟用後，EnvAgent 以這個名稱用 `api.Communications.chatSend` 在一般 Chat 或公開群聊發言。清空名稱即可關閉，舊預設預設關閉。適用於桌遊主持、顯示狀態與推進劇情。可在兩位 Agent 各自的提示裡定義角色分工。
- **人物私有資訊**放在人物會話、私信或明確限定角色的外掛狀態中。單條 Chat 的秘密留在該 Chat 的適用範圍內。Preset scope 適合各 Room 共用的規則和起始範本。
- **同步流程**先由外掛驗證並提交新修訂，再向應知角色釋出帶來源的 Chat 訊息。接收方可以透過外掛 Skill 讀取、訂閱結構化狀態，並在下一次行動前按目前修訂核對關鍵事實。對會重試的事件定義穩定標識。用修訂編號檢測併發修改，遇到衝突先重新讀取再判斷。

需要實現共享狀態時，向負責該預設的 PluginAgent 提供狀態欄位、作用域、讀寫權限、事件與驗證情景。用一個 Room 內至少兩條 Chat 驗證共同成員能銜接狀態、非成員拿不到區域性資訊、同一事件重複送達只提交一次。再核對重新開啟 Room 後的恢復和不同 Room 的隔離。實現細節見[外掛聯動指南](../plugins/automation.md)。
