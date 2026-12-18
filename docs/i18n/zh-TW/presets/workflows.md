<a id="topic-1"></a>

# 世界與外掛聯動

<!-- doc-languages -->
[简体中文](../../../presets/workflows.md) · **繁體中文** · [English](../../en/presets/workflows.md) · [日本語](../../ja/presets/workflows.md) · [한국어](../../ko/presets/workflows.md) · [Español](../../es/presets/workflows.md) · [Français](../../fr/presets/workflows.md) · [Deutsch](../../de/presets/workflows.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 為新對話設定開場

在預設頁對 PresetAgent 說明你想要的開場。例如「新建對話時，請用旅館老闆的口吻歡迎剛抵達的玩家，並給一個行動線索」。PresetAgent 將引導儲存到 `chat_agent.greeting_system_message`，設為空字串即可關閉。該欄位支援最多 16,000 字元。

配置開場後，Android 首頁會顯示「新建對話」按鈕。建立後，ChatAgent 以隱藏的系統訊息收到引導，再生成使用者可見的歡迎語。群像模式讓每個角色在同一 Room 內開場一次。角色可在已加入的多個群聊發言，也可以保持安靜。重開 Room 時繼續未完成的開場。

<a id="topic-3"></a>

若要統一新對話的初始名稱，可以對 PresetAgent 說「每次新建房間時先叫海港」。它會儲存到 `default_room_name`。留空時沿用自動命名。EnvAgent 可隨後更新目前 Room 的標題。

## 選擇日期來源

在預設對話裡告訴 PresetAgent 日期應該怎樣變化。例如「跟隨現實日期」，或「從 2032 年 2 月 29 日開始，每次結束一幕由外掛推進一天」。PresetAgent 用 `date_mode` 儲存日期來源及新 Room 的起始日期。

- **真實日期**隨裝置本地日曆更新，是新預設的預設值。
- **由外掛推進**時，每個 Room 儲存自己的日期。外掛透過 `sessions` Library 的 `worldDate` 檢視讀寫日期。關閉並重開 Room、分支、匯出存檔和再匯入都會保留對應的時間線。舊預設的模擬日期會沿用。

需要手動改日期時，向 EnvAgent 指定日期。它透過 `world` Library 的 `sim_date` 欄位設定目前 Room，格式為 `YYYY-MM-DD`。真實日期模式下，這次手動覆蓋持續到下一個本地日期。委派搜尋時，EnvAgent 和 SearchAgent 持有世界日期，ChatAgent 的 `{date}` 仍指現實日期。需要告訴角色世界日期時，可由外掛 Skill 或 EnvAgent 通知。

<a id="topic-4"></a>

## 讓世界對行動有反應

角色可以觸發外掛技能，外掛可以改變一項狀態、發出事件，或請 EnvAgent 更新世界。EnvAgent 根據規則決定實際變化，再用系統訊息告知受影響的角色。這樣可以做值班交接、分組調查、資源排程、解謎、比賽覆盤或共同維護一份任務清單。

建議把規則、狀態、事件和介面分開。規則判斷可以交給 EnvAgent 或外掛的明確邏輯，狀態放在外掛自己的持久化設施裡，狀態卡只讀這一份資料。智能體要持續跟進某項狀態時，可以訂閱它的 DB 投影。完整範例見 [外掛聯動指南](../plugins/automation.md)。
