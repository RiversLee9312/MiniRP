<a id="topic-1"></a>

# 執行路徑

<!-- doc-languages -->
[简体中文](../../../project/runtime.md) · **繁體中文** · [English](../../en/project/runtime.md) · [日本語](../../ja/project/runtime.md) · [한국어](../../ko/project/runtime.md) · [Español](../../es/project/runtime.md) · [Français](../../fr/project/runtime.md) · [Deutsch](../../de/project/runtime.md)
<!-- /doc-languages -->

用戶端負責介面、網路和系統 I/O。HarnessCore 維護會話與任務順序，接收一個命令後會發出流式事件。模型回應分塊和平台 I/O 回覆可以在長任務中直接送達核心。Android 使用 JNI，桌面使用同一套 C ABI。

普通聊天有一個直接面對使用者的 ChatAgent。群像 Room 從預設的初始聊天和角色陣容開始。Room 內共享 EnvAgent 和世界狀態，每位人物獨佔自己的 ChatAgent。開啟 Room 時併發準備各角色的會話，角色透過 `api.RoomLoading.roomProgress` 回報滿進度即完成準備。有開場指令時，每位人物完成一次房間級開場，自行選擇是否向已加入的聊天發言。中途退出可以重新開啟並繼續未完成的開場。房間開放後，角色獨立接收已加入聊天的新訊息，按自身視角選擇發言的目的地或等待。EnvAgent 可以建立聊天、變更成員和歸檔退出劇情的聊天。選中 Chat 或回到房間概覽只改變前臺檢視。離開 Room 時取消角色工作並釋放執行資源。

透過 `api.Storage.getLibraryAssetURL("chats", {view:"history", chat})` 讀取歷史時，控制代碼會綁定開啟時的聊天和成員可見範圍。新訊息不會讓它失效。角色移除後重新加入時，若歷史起點改變，必須重新開啟 Library。Copilot 切換視角不會改變已開啟的聊天目標。

普通對話是只有一位 ChatAgent 和一條 Chat 的 Room。所有 Room 共用相同的生命週期。公開聊天和劇情內私訊進入角色的同一個持久會話，OOC 訊息會清楚標記。`Communications` 技能的 `api.Communications.chatSend` 向 Chat 發言，`api.Communications.sendMessage` 傳訊息給同一 Room 內的其他 Agent。私訊頁顯示角色的單一執行軌跡。

ChatAgent 和 EnvAgent 可以用 `chats` Library 按 Chat 讀取歷史記錄、用關鍵字搜尋，或用 `next_before` 翻到更早的訊息。一般對話預設查詢目前的 Chat。群像中，ChatAgent 可以讀取獲准參與以來的群聊訊息和自己的玩家私訊，查看歷史記錄無須在場。EnvAgent 可以查詢 Room 中仍在使用的公開 Chat。

<a id="topic-2"></a>

## 智能體執行時

- Chat、Env、Preset、Plugin、Temporary 和外掛短生成統一透過 `AgentSession.Factory` 建立會話。角色宣告身分、模型路由、儲存範圍、業務 Skill 和宿主權限。群像提供參與者作用域。外掛短生成使用當輪記憶體會話和空業務工具目錄。

- 預設、範本、聊天、世界、事實和檢索記錄透過限定範圍的 SQLite Library 和 `Library.modify` 交易讀寫。主機在連線上附加只讀的宣告式策略和呼叫方角色，欄位存取、正規化、保護和產生規則在提交時由交易檢查；沒有依執行建立的臨時投影或寫回步驟，`finish()` 成功提交後直接持久化並產生觀察修訂，失敗則復原整個交易。試執行只驗證，不提交修改。一般查詢和提交不需要序列化整庫，顯式下載時才產生可攜帶的資料庫檔案。既有檔案型資源繼續使用不可變版本和原子發佈。

- 新建 Room 採用預設的非空 `default_room_name` 作為初始標題。一般及群像房間的標題更新由 EnvAgent 透過 `world` Library 的 `title` 欄位提交。世界狀態和標題保存在同一 `world.library` 的 `world/root` 記錄中，日期、階段等狀態與標題可在同一次 `Library.modify` 交易提交，不存在單獨寫標題或寫回投影的步驟。手動標題預設受保護：只有現有標題為空、來源為自動/預設/分支，或 Agent 角色以 `replace_manual: true` 明確確認時才會被替換；背景更新不能確認替換，但可提交同一交易中的其他欄位。主機/工作區舊快照提交時按最後基線、目前記錄和請求做三方合併，互不相交的欄位（包括舊快取和標題）保留雙方修改，同一欄位重疊衝突時明確失敗並要求重新整理，不發佈部分狀態或觀察修訂。一般未命名房間的首輪對話完成後會通知 EnvAgent 命名。使用者也可在世界對話中要求 EnvAgent 命名，或透過聊天設定手動命名。標題提交前顯示本地化的新對話名稱。明確建立的無名分支顯示本地化分支名稱，重試沿用原房間標題。建議依對話語言使用約 4–12 個中日文字、3–8 個韓文音節或 2–5 個短詞。
- Session 持久化儲存對話上下文和收件匣。同一 Session 同時最多有一個 Run，由 Agent 服務執行緒處理。宿主撤銷前景執行授權時會停止執行，已記錄的輸入、軌跡和工具結果仍可復原。如果中斷時工具結果未知，請先確認它實際產生的效果，再決定是否重新呼叫。
- 同批呼叫可以並行執行。Action 的 Promise 依宣告傳回結果或擲出錯誤。等待超過五秒或收到收件匣通知時，Promise 仍保留原傳回型別。舊執行記錄中的延遲回執仍可查詢。工作階段筆記依鍵讀取，提交時只驗證和寫入變更的記錄。壓縮分支只能讀取記憶和歷史，禁止用 Ripgrep 寫入。
- `AgentSession` 在每次模型請求送出前重新整理 Skill 目錄，保留仍獲授權的已啟用技能，並用 `SessionInstructions` 生成系統提示詞、技能和工具定義的變更幀。隨後估算模型實際輸入，判斷並應用壓縮，再使用同一迴圈處理流式回應、工具呼叫、轉向輸入、取消和儲存。可繼續的會話在提交後可以預生成背景檢查點。單輪任務也經過請求前的用量和壓縮判斷。
- 背景壓縮成功切換時，摘要會取代觸發當下的整份歷史快照，只保留快照之後新增的訊息。前景壓縮會保留尚未處理的輸入。原始訊息可透過工作階段歷史或壓縮封存查閱。
- 一次任務會持續處理模型回覆和工具呼叫，直到正常完成、收到取消或發生錯誤。模型和工具沒有按次數結束任務的固定上限。模型設定可以調低上下文視窗。留空時使用供應商回報的視窗，未回報時使用既有的備用值。單次回覆上限由供應商設定決定。
- 模型傳送方法為 `AgentSession` 私有實現。壓縮器呼叫會話提供的分支回呼，透過普通會話迴圈和原來的模型生成檢查點。臨時分支複用正常分支的資料庫快照，追加專用系統訊息，只提供會話記憶和歷史讀取工具。用量估算和傳送共用同一個協議請求建置器，宿主負責網路和平台 I/O。業務智能體提交任務定義與業務退出條件，執行時負責處理每個模型輪次。
- 會話建立、分支及外掛讀取使用 `SessionFiles` 的路徑。對話和群像使用同一附件預處理及互動輪收尾。會話訊息投影統一剔除內部指令變更幀和隱藏記錄，外掛按現有授權存取。SQLite 原始歷史、模型目前上下文和使用者可見記錄具有各自的用途。
- 回覆選區以 `{id, kind: "quote", text}` 作為訊息附件，引用正文隨對話、分支和匯出儲存。模型請求把它標記為引用資料，群像角色在收到的原訊息中一併看到引用。
- 本輪模型快照同時約束請求、附件取樣、工具結果裁剪和檢查點。外掛工具的授權同時用於生成工具目錄和執行工具。輪次失敗時已接收的轉向輸入仍會儲存，群像透過 Room 訊息標識避免重複投遞給已消費的角色。
- Code Mode 預設啟用。系統提示包含使用指引，第一次模型請求即可用 `exec` 在 PsychoScript 中執行 JavaScript 或可擦除型別的 TypeScript。用 `api.Skills.list()` 查詢 Skill URL，再把 URL 放入獨立模型工具 `activateSkill` 的 `names` 陣列。從下一次請求起即可使用已啟用的 Skill。使用 `api.Skills.inspect(url)` 查詢有權存取的 Action 和 Hook。使用 `api.Skills.open(url)` 開啟可呼叫的 Skill，再從 Skill 用戶端 呼叫 Action 或讀取 Hook 欄位。完整範例見 [Code Mode 指南](../plugins/codemode.md)。
- 支援 Run 層級 Code Mode 虛擬機器協議的宿主將 V8 isolate 的生命週期綁定到目前的 Run。每次成功的 `exec` 仍儲存完整 PsychoScript 快照，僅在權威快照與目前 Skill 目錄一致且直譯器可安全複用時繼續使用熱會話。模型等待期間可以有限度地預載入與復原，但不能執行模型程式碼或呼叫業務工具。重設時置換 Context，Run 結束時釋放 isolate。不支援該協議的宿主繼續為每次呼叫使用獨立 isolate。
- 工具失敗回傳結果包含 `diagnostic`，其中 `tool` 是實際工具名，`skill` 是目前可識別的歸屬，`code` 和 `phase` 表示錯誤類別與階段，`next_step` 提供下一步排查建議。參數解析、Skill 未啟用、權限、平台逾時和外掛處理函式失敗使用不同診斷。原工具回傳結果的錯誤和退出狀態繼續保留，顯式取消仍會結束目前任務。

此前各入口自行建立並補配會話，技能重新整理依賴呼叫方是否提供可選回呼，單輪生成還透過空任務技能條件跳過了技能裝配。目前由工廠一次性繫結能力，每輪無條件執行技能重新整理。架構測試檢查私有傳送入口，角色矩陣測試驗證工具變更後下一次請求攜帶相同格式的 Delta。

外掛與智能體的分工由 [清單與 Skill](../plugins/skills-settings.md) 決定。外掛可以接收 [Actions 與宿主事件](../plugins/runtime.md)，並透過持久化狀態和卡片與智能體、使用者互動。狀態更新屬於外掛業務工具，智能體可讀取和訂閱授權投影。

## Room 暫停與工具回執

`RoomPacing` 分別處理手動暫停、待答問題、Copilot 處理玩家輸入和 `detailed` 回覆閱讀時間。暫停按鈕只控制手動條件，手動暫停時玩家不能輸入。問答的讀寫權限和暫停隨分支繼承並重新繫結。EnvAgent 持續運行並收到暫停及恢復通知。`visible` 保持原有通知範圍和單一路徑；`invisible` 靜默且不解除其它暫停。回答只填入任務答案並解除等答，不會直接解除問題持有；直到呼叫 `controller.proceed()` 或 `controller.cancel()` 才釋放該暫停。傳訊給 Copilot 時，Room 會等待它回覆。`temporary` 狀態不暫停，`detailed` 回覆提供閱讀時間並多留 750 毫秒。`api.EnsembleChats.resumeRoom` 只要求其他已啟用角色用 `api.CopilotReadiness.readyForCopilot` 確認。停用即退出等待，新角色下輪加入。重開 Room 可提醒仍在等待的角色。觀看中的 Chat 播放訊息時，後續 `api.Communications.chatSend` 會等待，其他工具及模型回合可以繼續。

Copilot 先以 `temporary` 簡短回應玩家的訊息或選擇，也能用同一格式更新進度和提供答案。處理玩家輸入時，每次更新都要帶上目前的 `responseId`。自主推進劇情時省略這個參數。下一次 `api.EnsembleChats.updateCopilotStatus` 可立即取代 `temporary`，遇到 `detailed` 則等文字全部顯示後再更新。額外的 750 毫秒只影響劇情播放。兩種格式都能直接呼叫 `api.EnsembleChats.resumeRoom` 結束回應，不必另發結語。 兩種更新共用同一面板，預設為 `temporary`。

Copilot 在同一個 Room 共用一份草稿。切換場景、提問、更新狀態及交接都會保留輸入內容。送出時會回答目前的問題，沒有問題時則傳給 Copilot。點選選項會保留文字，只附上該問題出現後加入的附件和引用。傳送失敗也會保留草稿。

啟用 Copilot 的群像 Room 若所有角色、Copilot 和 EnvAgent 均已閒置，且房間未暫停，就會向 EnvAgent 的收件匣投遞推進劇情的提醒。EnvAgent 結束後若房間仍然閒置，可再提醒一次。新的劇情互動或玩家輸入會重設計數。

## C# Skill 契約

房間提問使用 `api.EnsembleChats.askQuestion({question, pauseType, options:[{id, text}]})`，傳回 `Task<QuestionController>`。回答只填入任務答案並解除等答；`controller.waitForAnswer()` 傳回 `CustomDecision | ProvidedDecision`，並保留附件，直到呼叫 `controller.proceed()` 或 `controller.cancel()` 才釋放問題持有。`pauseType: "visible"` 保持原有通知範圍和單一路徑；`"invisible"` 靜默且不解除其它暫停。問答的讀寫權限和暫停隨分支繼承並重新繫結。EnvAgent 與 Copilot 共用產生的輸入契約，各自檢查房間狀態。Roslyn 根據 `[Skill]`、`[Action]` 與 `[Hook]` 產生繫結及強型別 Stub。每次呼叫仍會檢查本回合的啟用狀態和授權。參閱[宣告與測試範例](../../../../src/MiniRP.SkillGenerator/README.md)。

## 聊天頭像驗收

一般聊天、群像房間及其中的各個聊天都可獨立設定頭像。預設頭像沿用角色頭像的取字與配色方式，顯示名稱的首字。在 Android 與桌面 WebUI 中，從右上角「更多選項」開啟「聊天設定」。選擇圖片後預覽，修改名稱，驗證取消不寫入、儲存後重新開啟仍保留，並檢查還原預設頭像。名稱受限時只能修改頭像。標題列不顯示目前聊天的頭像。切換期間不可誤改上一個聊天，切換後核對群像切換器和氣泡。

側邊欄的明確分支使用在地化名稱，重試變體合併成同一個項目，可在原訊息的重試切換控制項中選擇。檢查側邊欄聊天清單不顯示頭像，群像切換器與氣泡仍正確顯示需要的圖片。

## 長對話的分頁與自動載入

`TranscriptProjection` 依面板從最新記錄往前分頁。`before` 是不透明游標，只能用於目前預設、房間、聊天和面板的同一代記錄。切換對話後捨棄舊回應。底層儲存請見[使用中的房間與移轉](workspace-identifiers.md)。

WebUI 每頁最多傳回 80 個區塊，群像聊天只傳回訊息。接近頂端、檢視區變大或收到上一頁後重新檢查位置。只要游標前進，空白頁與重複頁都能繼續載入。失敗或游標循環時停止並提供重試。側欄接近底部時自動顯示下一批對話。

Android 一般房間先擴展本機顯示範圍，再用 `transcript_page` 取得較早的記錄。每頁目標為 80 個區塊，聊天頁可在使用者或系統輸入處分頁。為保留子代理程式歷程或定位切換後的分支，初次載入可能更多。此頁長不限制群像聊天。已封存的群像聊天共用 `TraceLog` 的自動載入功能，在接近頂端時透過 `ensemble_archive` 取得上一頁。

在儲存庫根目錄執行 WebUI 回歸測試，驗證快速捲動、閱讀位置、切換與失敗後重試。Android 實機步驟請見[驗證 Android 變更](../android/testing.md)。

```sh
node tests/conversation-opening-web.mjs
node tests/transcript-pagination-web.mjs
node tests/retry-history-web.mjs
node tests/desktop-transcript-smoke.mjs
```
