<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · **繁體中文** · [English](../../en/plugins/harness.md) · [日本語](../../ja/plugins/harness.md) · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

`api.Harness.selfUUID` 是目前主體的穩定識別碼，`callerUUID` 識別直接呼叫者。`execution` 和 `callerExecution` 分別識別雙方本次執行。巢狀呼叫不會繼承上游權限。`getCaller()` 傳回直接呼叫者的資訊，`getExecution(id)` 只接受目前執行或直接呼叫者的執行 ID，省略時查詢目前執行。

## Sessions

排入佇列只表示主機已收到請求。執行前，主機會重新檢查來源與目標預設的授權。任一授權遭撤銷，原請求就會失效，即使恢復授權也需要重新送出。

外掛的 `api.Sessions` 僅顯示已授權的方法。宿主在呼叫時重新檢查權限。用 `api.Storage.getLibraryAssetURL("sessions", scope)` 讀取已授權的資料檢視。

所有函式均回傳 Promise。可省略的目標 ID 預設取 `environment`，缺少所需上下文時會拒絕。讀介面用 `offset`（從 0 開始）和 `limit`（預設 30，範圍 1–100）。訊息結構為 `{role,agent,text}`，只返回使用者、助手及系統訊息；分頁只由 `offset` 和 `limit` 決定，不截斷單條文字。

Preset、Room 和 Chat 都使用標準小寫 UUID，例如 `7844467a-14ae-48eb-8ef7-9c34d21b484d`。普通對話的 Room 和 Chat 共享一個 UUID；群像中的每條 Chat 都有自己的 UUID，Room 由獨立 UUID 標識。外掛應從 Environment 或列表 API 取得實際 ID。SDK 的 `workspaceId(value)` 可對已儲存或外部傳入的值做格式驗證。外掛介面會拒絕舊短 ID，人類可讀的名稱適合展示和由使用者選擇。

| API | 權限 | 參數與結果 |
| --- | --- | --- |
| `api.Sessions.watchCommand` | `harness.write` | `{request} → StateFlow<WorkspaceCommandUpdate>` |
| `api.Sessions.waitCommand` | `harness.write` | `{request} → Promise<WorkspaceCommandUpdate>` |
| `api.Sessions.cancelCommand` | `harness.write` | `{request} → Promise<{requested:boolean}>` |
| `api.Sessions.getSessionInfo()` | `harness.read` | 目前回呼繫結到模型會話時，返回 `{model,provider,contextWindow,usedTokens,remainingTokens}`。沒有已計算上下文的會話時返回 `null`。 |
| `api.Sessions.createChat` | `harness.write` | `{preset?}` → 在普通預設中新建聊天並選中。 |
| `api.Sessions.createRoom` | `harness.write` | `{preset?}` → 在群像預設中新建 Room，用預設定義初始化角色和 Chat。EnvAgent 可以建立、調整和歸檔 Room 內的群聊。 |
| `api.Sessions.createPreset` | `harness.write` | `{name?}` → 新建預設草稿，省略時用預設名稱。開啟後由 PresetAgent 完成設定。 |
| `api.Sessions.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → 傳送並請求模型回覆。智能體可選 `chat`、`env`、`preset`。EnvAgent 根據請求和預設規則判斷是否推進。舊外掛的 `stage:true` 仍可用來提示 EnvAgent 考慮推進。群像聊天傳送給 `chat` 時提供房間，事件有房間時可沿用。附件必須由目前呼叫獲得授權。 |
| `api.Sessions.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`。向目前房間的 Agent 收件匣投遞訊息。群像中按指定 Chat 投遞給已參與且啟用的角色。若模型正在生成，會打斷目前的串流，已啟動的工具仍可完成。PresetAgent 須已在生成中。 |
| `api.Sessions.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → 普通智能體生成時可插入系統訊息，返回 `{accepted:true}`。空閒時入隊寫入歷史。群像模式給 `chat` 發訊息時用 `participant` 選擇單個角色，或用 `room` 通知房間。 |
| `api.Sessions.branchChat` | `harness.write` | `{chat?,block}` → 從有檢查點的使用者訊息 ID 分支並重新執行該則訊息。產生的重試變體沿用來源對話標題，在側邊欄合併到原對話的重試項目，可從原訊息切換。 |
| `api.Sessions.createTemporarySession` | `harness.write` | `{}` → `{id}`。使用目前 Chat 模型建立記憶體會話，不進入會話列表。宿主總數上限 16。 |
| `api.Sessions.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`。在外掛自己的臨時會話中執行，保留同一臨時會話的前文。 |
| `api.Sessions.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`。釋放會話，後續不能再使用該 ID。 |
| `api.Sessions.generate` | `model` | `{text,system?}` → `{text}`。使用 Chat 模型做獨立生成，最多 384 輸出 token，無會話和工具。 |

寫操作通常返回 `{queued:true,request}`。該結果表示進入工作區佇列，完成情況從對應宿主事件或之後的讀取確認。普通訊息文字上限 64,000 字元。傳送系統角色訊息會發起生成，空閒時插入系統訊息只寫入歷史。

<a id="topic-3"></a>

### 推進群像房間

在群像 Room 的劇情事件裡，用 `api.Sessions.send` 給 EnvAgent 傳送推進指令。EnvAgent 可以檢查群聊及成員，建立群聊、替換成員或歸檔已退出劇情的群聊。外掛應描述已經發生的劇情和希望調整的群聊。用 `api.Storage.getLibraryAssetURL("sessions", {view: "chats"})` 核對變更結果。歸檔的群聊保留在 Room 存檔中，活動列表與普通聊天讀取使用目前有效的群聊。

```js
async function closeStation(event, api) {
  return api.Sessions.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

劇情需要讓某個角色暫停或重新參與時，由外掛透過同一個 `api.Sessions.send` 指導 EnvAgent。現有 `EnsembleManagement` Skill 提供 `api.EnsembleManagement.disableChatAgent({ participant })` 和 `api.EnsembleManagement.enableChatAgent({ participant, message? })`。工具非同步返回 `accepted`、`requested` 和目前 `lifecycle`。禁用要求角色處於 `enabled`，啟用要求角色處於 `disabled`。重複請求、過渡期間的請求和其他非法狀態都會立即返回工具錯誤。用 `chats` Library 的 `directory.agents` 檢視角色的 `lifecycle`（`enabled`、`stopping`、`disabled` 或 `starting`）。狀態隨 Room 儲存。劇情條件、觸發時機和使用者互動由外掛實現。

- 請求禁用時，宿主停止接收新的回覆任務，並將正在處理的訊息及待回覆訊息彙總到一條系統通知。角色有正在執行的輪次時，宿主透過 steer 投遞。角色決定處理或放下這些訊息，透過臨時 `ChatAgentLifecycle` Skill 的 `confirmChatAgentStopped` 確認後才正式禁用。私聊和公開聊天繼續遵循各自的可見性邊界。
- 請求啟用時，角色使用同一個 Skill 的 `confirmChatAgentEnabled` 確認。確認後收尾該輪並移除臨時 Skill。宿主把已啟用的系統通知寫入角色會話，附加 EnvAgent 可選的 `message`，並從空回覆佇列接收新訊息。群聊成員關係、私聊和歷史會保留。

`getSessionInfo()` 不接收目標參數。它返回觸發回呼的會話快照，例如工具呼叫或模型輪次的 Hook。`model` 是模型 ID，`provider` 是宿主配置的供應商 ID。`contextWindow` 是整個模型視窗，`usedTokens` 沿用上下文壓縮估算，並在供應商返回輸入用量時校準。`remainingTokens` 是視窗減去目前用量，下限為 0。這個數字尚未扣除為模型輸出預留的空間。

日期按 Room 儲存。為劇情事件指定下一日期時，先讀目前日期，再提交更新。可以從 `world.changed` 的 `calendar` 和 `request` 確認已生效的變更。

透過 `api.Storage.getLibraryAssetURL("sessions", {view, ...target, offset, limit})` 開啟受權限及範圍限制的頁面，再用 `api.Library.read` 存取 `records`。`view` 可用 `presets`、`rooms`、`chats`、`room`、`chat`、`worldDate` 或 `session`。清單使用 `Selector.all().select(db.tables.records).result()`。讀取單筆時，使用 `Selector.where(Selector.key().eq("value")).select(db.tables.records).result()` 並取第一項。每頁最多 100 筆。只允許修改 `name` 或日期 `date`，宿主會排隊並於執行前重新檢查，過期頁面會被拒絕。只有寫入權限時可指定 `writeOnly: true`，不讀取既有值即可寫入。

```js
async function finishScene({ nextDate }, api) {
  const url = await api.Storage.getLibraryAssetURL("sessions", { view: "worldDate" })
  await using edit = await api.Library.modify(url)
  const clock = (await Selector.where(Selector.key().eq("value")).select(edit.tables.records).result())[0]
  if (clock.mode === "plugin" && clock.date !== nextDate) {
    await Transform.set(Selector.value(), {...clock, date: nextDate}).apply(Selector.where(Selector.key().eq("value")).select(edit.tables.records))
    await edit.finish()
  }
}
```
