<a id="topic-1"></a>

# 執行路徑

<!-- doc-languages -->
[简体中文](../../../project/runtime.md) · **繁體中文** · [English](../../en/project/runtime.md) · [日本語](../../ja/project/runtime.md) · [한국어](../../ko/project/runtime.md) · [Español](../../es/project/runtime.md) · [Français](../../fr/project/runtime.md) · [Deutsch](../../de/project/runtime.md)
<!-- /doc-languages -->

用戶端負責介面、網路和系統 I/O。HarnessCore 維護會話與任務順序，接收一個命令後會發出流式事件。模型回應分塊和平台 I/O 回覆可以在長任務中直接送達核心。Android 使用 JNI，桌面使用同一套 C ABI。

普通聊天有一個直接面對使用者的 ChatAgent。群像 Room 從預設的初始聊天和角色陣容開始。Room 內共享 EnvAgent 和世界狀態，每位人物獨佔自己的 ChatAgent 和可選的 SearchAgent。開啟 Room 時併發準備各角色的會話，角色透過 `room_progress` 回報滿進度即完成準備。有開場指令時，每位人物完成一次房間級開場，自行選擇是否向已加入的聊天發言。中途退出可以重新開啟並繼續未完成的開場。房間開放後，角色獨立接收已加入聊天的新訊息，按自身視角選擇發言的目的地或等待。EnvAgent 可以建立聊天、變更成員和歸檔退出劇情的聊天。選中 Chat 或回到房間概覽只改變前臺檢視。離開 Room 時取消角色工作並釋放執行資源。

普通對話是只有一位 ChatAgent 和一條 Chat 的 Room。所有 Room 共用相同的生命週期。公開聊天和劇情內私訊進入角色的同一個持久會話，OOC 訊息會清楚標記。`communications` 技能的 `chat_send` 向 Chat 發言，`send_message` 傳訊息給同一 Room 內的其他 Agent。私訊頁顯示角色的單一執行軌跡。

ChatAgent 和 EnvAgent 可以用 `chat_history` 按 Chat 讀取歷史記錄、用關鍵字搜尋，或用 `next_before` 翻到更早的訊息。一般對話預設查詢目前的 Chat。群像中，ChatAgent 可以讀取獲准參與以來的群聊訊息和自己的玩家私訊，查看歷史記錄無須在場。EnvAgent 可以查詢 Room 中仍在使用的公開 Chat。

<a id="topic-2"></a>

## 智能體執行時

- Chat、Env、Preset、Search、Fetch、Plugin、Temporary 和外掛短生成統一透過 `AgentSession.Factory` 建立會話。角色宣告身分、模型路由、儲存範圍、業務 Skill 和宿主權限。群像提供參與者作用域。外掛短生成使用當輪記憶體會話和空業務工具目錄。EnvAgent 使用 `world-state` 的 `set_room_title` 更新房間標題，玩家要求重新產生標題時也走相同流程。
- Session 持久化儲存對話上下文和收件匣。同一 Session 同時最多有一個 Run，由 Agent 服務執行緒處理。宿主撤銷前景執行授權時會停止執行，已記錄的輸入、軌跡和工具結果仍可復原。如果中斷時工具結果未知，請先確認它實際產生的效果，再決定是否重新呼叫。
- 同批工具可以並行執行。若收到收件匣通知而打斷等待，或同批工具已等待五秒，尚未完成的呼叫會回傳 `status: pending`、原呼叫 ID、Outbox ID 及完成事件的 Hook URL。執行階段會自動訂閱這個 Hook，把結果與原呼叫 ID 一起投遞至同一 Session 的收件匣。`communications` 的 `watch` 和 `unwatch` 管理可存取的 Hook 訂閱，`inbox_status` 查看通知和訂閱，`outbox_status` 查看工具呼叫，`cancel_call` 請求取消仍在執行的呼叫。
- `AgentSession` 在每次模型請求送出前重新整理 Skill 目錄，保留仍獲授權的已啟用技能，並用 `SessionInstructions` 生成系統提示詞、技能和工具定義的變更幀。隨後估算模型實際輸入，判斷並應用壓縮，再使用同一迴圈處理流式回應、工具呼叫、轉向輸入、取消和儲存。可繼續的會話在提交後可以預生成背景檢查點。單輪任務也經過請求前的用量和壓縮判斷。
- 背景壓縮成功切換時，摘要會取代觸發當下的整份歷史快照，只保留快照之後新增的訊息。前景壓縮會保留尚未處理的輸入。原始訊息可透過工作階段歷史或壓縮封存查閱。
- 一次任務會持續處理模型回覆和工具呼叫，直到正常完成、收到取消或發生錯誤。模型和工具沒有按次數結束任務的固定上限。模型設定可以調低上下文視窗。留空時使用供應商回報的視窗，未回報時使用既有的備用值。單次回覆上限由供應商設定決定。
- 模型傳送方法為 `AgentSession` 私有實現。壓縮器呼叫會話提供的分支回呼，透過普通會話迴圈和原來的模型生成檢查點。臨時分支複用正常分支的資料庫快照，追加專用系統訊息，只提供會話記憶和歷史讀取工具。用量估算和傳送共用同一個協議請求建置器，宿主負責網路和平台 I/O。業務智能體提交任務定義與業務退出條件，執行時負責處理每個模型輪次。
- 會話建立、分支及外掛讀取使用 `SessionFiles` 的路徑。對話和群像使用同一附件預處理及互動輪收尾。會話訊息投影統一剔除內部指令變更幀和隱藏記錄，外掛按現有授權存取。SQLite 原始歷史、模型目前上下文和使用者可見記錄具有各自的用途。
- 回覆選區以 `{id, kind: "quote", text}` 作為訊息附件，引用正文隨對話、分支和匯出儲存。模型請求把它標記為引用資料，群像角色在收到的原訊息中一併看到引用。
- 本輪模型快照同時約束請求、附件取樣、工具結果裁剪和檢查點。外掛工具的授權同時用於生成工具目錄和執行工具。輪次失敗時已接收的轉向輸入仍會儲存，群像透過 Room 訊息標識避免重複投遞給已消費的角色。
- Code Mode 預設啟用。基礎系統提示包含使用指引，第一個請求即可用 `exec` 在全新的 V8 隔離環境中執行 JavaScript。用 `activate_skill({names: ["skill-id"]})` 一次載入多個技能的說明，從下個請求起在 `exec` 中呼叫對應工具。`skills[skillId][toolName](args)` 和 `inspect_skill(skillId)` 都會回傳 Promise。內建 Code Mode 知識庫提供完整指南。
- 工具失敗回傳結果包含 `diagnostic`，其中 `tool` 是實際工具名，`skill` 是目前可識別的歸屬，`code` 和 `phase` 表示錯誤類別與階段，`next_step` 提供下一步排查建議。參數解析、Skill 未啟用、權限、平台逾時和外掛處理函式失敗使用不同診斷。原工具回傳結果的錯誤和退出狀態繼續保留，顯式取消仍會結束目前任務。

此前各入口自行建立並補配會話，技能重新整理依賴呼叫方是否提供可選回呼，單輪生成還透過空任務技能條件跳過了技能裝配。目前由工廠一次性繫結能力，每輪無條件執行技能重新整理。架構測試檢查私有傳送入口，角色矩陣測試驗證工具變更後下一次請求攜帶相同格式的 Delta。

外掛與智能體的分工由 [清單與 Skill](../plugins/skills-settings.md) 決定。外掛可以接收 [Actions 與宿主事件](../plugins/runtime.md)，並透過持久化狀態和卡片與智能體、使用者互動。狀態更新屬於外掛業務工具，智能體可讀取和訂閱授權投影。

## Room 暫停與工具回執

`RoomPacing` 分別處理手動暫停、待答問題、Copilot 處理玩家輸入和 Full 回覆閱讀時間。EnvAgent 持續運行並收到暫停及恢復通知。回答 EnvAgent 會解除問題。回答或傳訊給 Copilot 時，Room 會等待它回覆。Compact 狀態不暫停，Full 回覆提供閱讀時間並多留 750 毫秒。`resume_room` 只要求其他已啟用角色用 `ready_for_copilot` 確認。停用即退出等待，新角色下輪加入。重開 Room 可提醒仍在等待的角色。觀看中的 Chat 播放訊息時，後續 `chat_send` 會等待，其他工具及模型回合可以繼續。

啟用 Copilot 的群像 Room 若所有角色、Copilot 和 EnvAgent 均已閒置，且房間未暫停，就會向 EnvAgent 的收件匣投遞推進劇情的提醒。EnvAgent 結束後若房間仍然閒置，可再提醒一次。新的劇情互動或玩家輸入會重設計數。
