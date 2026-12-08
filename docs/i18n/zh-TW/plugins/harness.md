<a id="topic-1"></a>

# Harness API

<!-- doc-languages -->
[简体中文](../../../plugins/harness.md) · **繁體中文** · [English](../../en/plugins/harness.md) · [日本語](../../ja/plugins/harness.md) · [한국어](../../ko/plugins/harness.md) · [Español](../../es/plugins/harness.md) · [Français](../../fr/plugins/harness.md) · [Deutsch](../../de/plugins/harness.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Harness

所有函式均回傳 Promise。可省略的目標 ID 預設取 `environment`，缺少所需上下文時會拒絕。讀介面用 `offset`（從 0 開始）和 `limit`（預設 30，範圍 1–100）。訊息結構為 `{role,agent,text}`，只返回使用者、助手及系統訊息，單條文字最多 8192 UTF-16 個字元。

Preset、Room 和 Chat 都使用標準小寫 UUID，例如 `7844467a-14ae-48eb-8ef7-9c34d21b484d`。普通對話的 Room 和 Chat 共享一個 UUID；群像中的每條 Chat 都有自己的 UUID，Room 由獨立 UUID 標識。外掛應從 Environment 或列表 API 取得實際 ID。SDK 的 `workspaceId(value)` 可對已儲存或外部傳入的值做格式驗證。外掛介面會拒絕舊短 ID，人類可讀的名稱適合展示和由使用者選擇。

| API | 權限 | 參數與結果 |
| --- | --- | --- |
| `harness.listPresets` | `harness.read` | `{offset?,limit?}` → `[{id,name}]`。 |
| `harness.listChats` | `harness.read` | `{preset?,room?,offset?,limit?}` → 普通預設的聊天列表，或群像 Room 內的 `[{id,name,members}]`。 `members` 為角色 ID。 |
| `harness.getPreset` | `harness.read` | `{preset?}` → 預設配置 JSON。 |
| `harness.readChat` | `harness.read` | `{preset?,room?,chat?,offset?,limit?}` → `{id,room,preset,name,messages}`。群像訊息可含 `participant` 與 `speaker`。 |
| `harness.listRooms` | `harness.read` | `{preset?,offset?,limit?}` → 預設下的 Room 列表 `[{id,name}]`。普通預設的 Room 與 Chat 使用同一個 ID。 |
| `harness.readRoom` | `harness.read` | `{preset?,room?,offset?,limit?}` → `{id,preset,name,chats}`，其中 `chats` 是該 Room 的 Chat 列表。 |
| `harness.getWorldDate` | `harness.read` | `{preset?,room?}` → `{mode,date}`。`mode` 為 `real` 或 `plugin`，`date` 為 `YYYY-MM-DD`。 |
| `harness.setWorldDate` | `harness.write` | `{preset?,room?,date}` → `{queued:true,request}`。目標為目前開啟的 Room，預設使用 `plugin` 日期模式。 |
| `harness.readSession` | `harness.read` | `{preset?,room?,chat?,agent?,id?,participant?,offset?,limit?}` → 指定智能體目前上下文中的可見訊息。群像的 Chat/Search 會話以 Room 和角色 ID `participant` 定位。Fetch 和臨時智能體可提供任務 ID，臨時會話只向所有者開放。 |
| `harness.getSessionInfo()` | `harness.read` | 目前回呼繫結到模型會話時，返回 `{model,provider,contextWindow,usedTokens,remainingTokens}`。沒有已計算上下文的會話時返回 `null`。 |
| `harness.createChat` | `harness.write` | `{preset?}` → 在普通預設中新建聊天並選中。 |
| `harness.createRoom` | `harness.write` | `{preset?}` → 在群像預設中新建 Room，用預設定義初始化角色和 Chat。EnvAgent 可以建立、調整和歸檔 Room 內的群聊。 |
| `harness.createPreset` | `harness.write` | `{name?}` → 新建預設草稿，省略時用預設名稱。開啟後由 PresetAgent 完成設定。 |
| `harness.send` | `harness.write` | `{chat?,room?,agent?,text?,role?,stage?,attachments?}` → 傳送並請求模型回覆。智能體可選 `chat`、`env`、`preset`。EnvAgent 根據請求和預設規則判斷是否推進。舊外掛的 `stage:true` 仍可用來提示 EnvAgent 考慮推進。群像聊天傳送給 `chat` 時提供房間，事件有房間時可沿用。附件必須由目前呼叫獲得授權。 |
| `harness.steer` | `harness.write` | `{room?,chat?,agent?,text,system?}` → `{accepted:true}`。向目前房間的 Agent 收件匣投遞訊息。群像中按指定 Chat 投遞給已參與且啟用的角色。若模型正在生成，會打斷目前的串流，已啟動的工具仍可完成。PresetAgent 須已在生成中。 |
| `harness.insertSystemMessage` | `harness.write` | `{chat?,room?,participant?,agent?,text}` → 普通智能體生成時可插入系統訊息，返回 `{accepted:true}`。空閒時入隊寫入歷史。群像模式給 `chat` 發訊息時用 `participant` 選擇單個角色，或用 `room` 通知房間。 |
| `harness.renameChat` | `harness.write` | `{room?,chat?,name}` → 手動更新普通 Chat 或群像 Room 中指定 Chat 的標題。 |
| `harness.renameRoom` | `harness.write` | `{room?,name}` → 手動更新 Room 的標題。 |
| `harness.generateTitle` | `harness.write` | `{chat?}` → 請 EnvAgent 透過 `world-state` 的 `set_room_title` 工具重新命名目前房間。 |
| `harness.setSearchMode` | `harness.write` | `{chat?,enabled}` → 更新目前預設的智能體搜尋開關。 |
| `harness.setPrompt` | `harness.write` | `{chat?,agent?,text}` → 儲存該智能體的系統提示，最多 16000 字元。另支援 `search`、`fetch`、`title`。 |
| `harness.branchChat` | `harness.write` | `{chat?,block}` → 從帶檢查點的使用者訊息 ID 分支，並重新執行該條訊息。 |
| `harness.createTemporarySession` | `harness.write` | `{}` → `{id}`。使用目前 Chat 模型建立記憶體會話，不進入會話列表。宿主總數上限 16。 |
| `harness.runTemporary` | `harness.write` | `{id,text,system?}` → `{text}`。在外掛自己的臨時會話中執行，保留同一臨時會話的前文。 |
| `harness.closeTemporary` | `harness.write` | `{id}` → `{closed:true}`。釋放會話，後續不能再使用該 ID。 |
| `harness.generate` | `model` | `{text,system?}` → `{text}`。使用 Chat 模型做獨立生成，最多 384 輸出 token，無會話和工具。 |

寫操作通常返回 `{queued:true,request}`。該結果表示進入工作區佇列，完成情況從對應宿主事件或之後的讀取確認。普通訊息文字上限 64,000 字元。傳送系統角色訊息會發起生成，空閒時插入系統訊息只寫入歷史。

<a id="topic-3"></a>

### 推進群像房間

在群像 Room 的劇情事件裡，用 `harness.send` 給 EnvAgent 傳送推進指令。EnvAgent 可以檢查群聊及成員，建立群聊、替換成員或歸檔已退出劇情的群聊。外掛應描述已經發生的劇情和希望調整的群聊。用 `harness.listChats` 核對變更結果。歸檔的群聊保留在 Room 存檔中，活動列表與普通聊天讀取使用目前有效的群聊。

```js
async function closeStation(event, api) {
  return api.harness.send({
    room: event.room,
    agent: "env",
    text: "The observatory has closed. Archive the Observatory chat. Open a Workshop chat for Ada and Bryn.",
  });
}
```

劇情需要讓某個角色暫停或重新參與時，由外掛透過同一個 `harness.send` 指導 EnvAgent。現有 `ensemble-management` Skill 提供 `disable_chat_agent({ participant })` 和 `enable_chat_agent({ participant, message? })`。工具非同步返回 `accepted`、`requested` 和目前 `lifecycle`。禁用要求角色處於 `enabled`，啟用要求角色處於 `disabled`。重複請求、過渡期間的請求和其他非法狀態都會立即返回工具錯誤。用 `inspect_chats` 檢視角色的 `lifecycle`（`enabled`、`stopping`、`disabled` 或 `starting`）。狀態隨 Room 儲存。劇情條件、觸發時機和使用者互動由外掛實現。

- 請求禁用時，宿主停止接收新的回覆任務，並將正在處理的訊息及待回覆訊息彙總到一條系統通知。角色有正在執行的輪次時，宿主透過 steer 投遞。角色決定處理或放下這些訊息，透過臨時 `chat-agent-lifecycle` Skill 的 `confirm_chat_agent_stopped` 確認後才正式禁用。私聊和公開聊天繼續遵循各自的可見性邊界。
- 請求啟用時，角色使用同一個 Skill 的 `confirm_chat_agent_enabled` 確認。確認後收尾該輪並移除臨時 Skill。宿主把已啟用的系統通知寫入角色會話，附加 EnvAgent 可選的 `message`，並從空回覆佇列接收新訊息。群聊成員關係、私聊和歷史會保留。

`getSessionInfo()` 不接收目標參數。它返回觸發回呼的會話快照，例如工具呼叫或模型輪次的 Hook。`model` 是模型 ID，`provider` 是宿主配置的供應商 ID。`contextWindow` 是整個模型視窗，`usedTokens` 沿用上下文壓縮估算，並在供應商返回輸入用量時校準。`remainingTokens` 是視窗減去目前用量，下限為 0。這個數字尚未扣除為模型輸出預留的空間。

日期按 Room 儲存。為劇情事件指定下一日期時，先讀目前日期，再提交更新。可以從 `world.changed` 的 `calendar` 和 `request` 確認已生效的變更。

```js
async function finishScene({ nextDate }, api) {
  const { mode, date } = await api.harness.getWorldDate();
  if (mode === "plugin" && date !== nextDate) {
    return api.harness.setWorldDate({ date: nextDate });
  }
  return { date };
}
```
