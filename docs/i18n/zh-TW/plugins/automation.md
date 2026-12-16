<a id="topic-1"></a>

# 用外掛連線智能體、事件和介面

<!-- doc-languages -->
[简体中文](../../../plugins/automation.md) · **繁體中文** · [English](../../en/plugins/automation.md) · [日本語](../../ja/plugins/automation.md) · [한국어](../../ko/plugins/automation.md) · [Español](../../es/plugins/automation.md) · [Français](../../fr/plugins/automation.md) · [Deutsch](../../de/plugins/automation.md)
<!-- /doc-languages -->

當使用者說「橋上的閘門可能要關了」，ChatAgent 可以繼續扮演現場的角色。同時，它也可以透過技能報告風險，讓 EnvAgent 決定世界裡有沒有發生變化，再把結果顯示在狀態卡上。對話是入口，規則、狀態和介面各有各的職責。

<a id="topic-2"></a>

## 一個完整流程

可以從 [航站狀態範例](../../../../examples/room-status/plugin/) 開始。它在房間內維護一條值班狀態，並演示如下流程。

1. ChatAgent 或 EnvAgent 啟用 `minirp://skills/example.minichat.roomstatus/status` 後，可讀取授權狀態、顯示卡片，並用 `report` 回報變化。
2. 智能體呼叫 `report`，傳入一段簡短的新狀態。JavaScript 處理器讀取目前修訂，驗證輸入，再呼叫 `db.transaction`。
3. 儲存成功後，宿主安排 `state.changed`。處理器用事件裡的上一版和目前值判斷變化，透過 `api.Sessions.send` 請 EnvAgent 檢查是否要推進世界。這個 API 返回排隊回傳結果。
4. EnvAgent 按世界規則決定實際更新。在普通對話中啟用範例外掛的 `minirp://skills/example.minichat.roomstatus/notifications`，呼叫 `notifyStatus`，由外掛透過 `api.Sessions.insertSystemMessage` 給 ChatAgent 送達系統訊息。群像中可用 `Communications` 的 `api.Communications.chatSend` 通知群聊，或用 `Communications` 的 `api.Communications.sendMessage` 傳訊息給同一 Room 裡的 Agent。範例採用 Room scope，同一 Room 的多條 Chat 可以讀到同一份航站狀態。
5. 智能體呼叫 `api.OpenUI.show({skill: "minirp://skills/example.minichat.roomstatus/status", id: "station"})`，Android 顯示一張 OpenUI 卡。以後底層狀態改動，開啟的卡片會更新。重新開啟舊聊天時，卡片也會從外掛讀取目前狀態。

展開 `report` 的工具軌跡可以看見本次上報內容和實際儲存值。它們由兩個只讀卡片顯示，原始參數和結果仍可複製。卡片接收該次工具呼叫的資料，見[工具軌跡展示](skills-settings.md#topic-3)。

把範例原始碼打包、簽名，再在預設中啟用。想由智能體做，可以請 PresetAgent 委派 PluginAgent 閱讀本篇、建立專案、除錯並按你的要求部署。手動打包入口見 [開發指南](packaging.md)。

範例透過 `manifest.library` 的 `i18n` 提供簡體中文的設定、卡片標題和技能文字，執行時根據回呼的 `api.environment.locale` 生成狀態輸入錯誤。見[清單和執行時本地化](runtime.md#topic-6)。

<a id="topic-3"></a>

## 宣告狀態和卡片

`manifest.library` 頂層的 `stateEntries` 逐項宣告 `key`、`scope`、`description`、`initial` 和可選的 `onChange`。 `initial` 是 JSON 物件，讀取初始值時修訂為 0。描述告訴智能體這項狀態是什麼、何時需要參考。把狀態變更的驗證寫在業務處理器裡。

`cards` 逐項宣告 `id`、`title`、`program` 和可選的 `state`、`labels`。`state` 填狀態條目的 `key` 字串。OpenUI Lang 程式用 `$line` 引用該條目值中的 `line` 欄位。範例透過 [卡片本地化](state.md#topic-4)提供 `$title` 和 `$labels.current`。

```json
{
  "stateEntries": [
    {"key":"station","scope":"room","description":"最新值班状态","initial":{"line":"尚无变化。"}}
  ],
  "cards": [
    {"id":"station","title":"值班状态","state":"station","program":"root = Col([Title(\"值班状态\", \"md\"), Text($line)])\n$line = \"尚无变化。\""}
  ]
}
```

使用 renderer 已支援的元件。表單和按鈕可用 OpenUI 的繼續對話操作把使用者選擇交回智能體，智能體再呼叫外掛業務工具。表單的臨時狀態由 renderer 管理，長期狀態由外掛確認和持久化。

`skills[].stateEntries` 與 `skills[].cards` 限定可用的狀態和卡片。啟用後，在 Code Mode 用 `api.Skills.inspect` 取得唯讀的 `stateLibrary` 與 `cards`。每筆 `state` 記錄包含 `value`、`revision`、`scope`、`description` 及通知用的 `db_key`。透過 `skills[].service` 匯出的業務方法修改狀態。

```ts
const info = await api.Skills.inspect("minirp://skills/example.minichat.roomstatus/status")
const db = await api.Library.openDB(info.stateLibrary)
try {
  const tx = db.transaction("state")
  const station = await tx.objectStore("state").get("station")
  await tx.done
  if (info.cards?.includes("station")) await api.OpenUI.show({skill: info.name, id: "station"})
  return station.value
} finally {
  await db.close()
}
```

<a id="topic-4"></a>

## 在草稿中除錯卡片

PluginAgent 啟用 `plugin-dev` 後，可以在 Android 上獨立完成下列迴圈。

1. 從 `(await api.Skills.inspect("OpenUI")).catalog` 開啟唯讀 Library。`catalog` 儲存區的 `root` 記錄在 `text` 中提供 Android 算繪器的元件簽章。請先檢查 `available`。
2. 把卡片寫進草稿的 `manifest.library`，再用 `api.OpenUI.preview({id})` 預覽宣告的卡片。預覽會簽名並載入草稿，返回 OpenUI 診斷、渲染文字、尺寸、橫向溢位和控制項列表。可以指定 `width` 和 `dark` 檢查不同佈局和深淺色。
3. 新增 `handler` 和 `event`，可以先執行草稿自己的 Action 並用測試資料填充繫結狀態。普通會話使用相同的虛擬 Chat 和 Room ID，`ensemble: true` 使用不同的 ID。每次預覽從獨立的臨時儲存開始。
4. 從預覽結果取控制項標籤，用 `steps` 重放最多六個步驟。省略 `value` 時點選控制項，支援直接指定值的原生輸入也可傳入 `value`。逐項核對互動結果、渲染內容和狀態。提交表單或開啟連結時，預覽記錄操作和參數，以便檢查實際載荷。
5. 支援影像輸入的模型可以傳 `screenshot: true`。宿主擷取互動結束後的卡片，把 PNG 作為下一次模型請求的圖片附件。長卡片擷取第一個畫面，結果包含 `cropped`。
6. 用 `plugin-dev` 取得原始碼的 Asset URL，透過 `assets` 修正原始碼並重跑同一組預覽。委派要求部署時，把能獨立執行的 Action 測試隨 `pluginPublish` 一起提交。在目標預設的聊天中用對應 Skill 顯示卡片，再觀察一次真實互動。測試角色和入口見[驗證已部署的外掛](packaging.md#topic-6)。

預覽複用聊天中的 Android WebView 和 OpenUI 元件。它在離線環境中返回結構化結果，遠端圖片和地圖底圖依賴正式使用時的網路載入。桌面 WebUI 在瀏覽器中開啟互動預覽。

<a id="topic-5"></a>

## 讀取、更新、訂閱

- `await api.Storage.getContainer("plugin", scope)` → `state.library` → `db.transaction("state", "readonly").store.get(key)` → `{key,value,revision}`
- [`const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done`](state.md)
- 可選的 `onChange` 使用本包 Hook URL。事件含 `name:"state.changed"`、`key`、`scope`、`revision`、`value` 和 `previous`。事件發生在持久化成功後。對相同動作保持冪等；外部副作用用處理過的修訂或業務 ID 排除重複項目。
- 透過授權 Skill 的唯讀 Library 讀取狀態，以外掛業務操作修改。 訂閱狀態修訂。變更會在下次模型請求前送達，可能合併為最新修訂。 `api.Hooks.watch({key:state.db_key})` / `api.Hooks.unwatch({key:state.db_key})`. `api.Hooks.watch(assetUrl)` / `api.Hooks.unwatch(assetUrl)`.
- 智能體用外掛業務工具提交寫入請求。外掛驗證條件後透過自己的儲存儲存。會話 DB 投影參與讀取和訂閱，外掛狀態是權威資料。

<a id="topic-6"></a>

## 選對作用域

| 作用域 | 適合存什麼 | 例子 |
| --- | --- | --- |
| `session` | 一個智能體的私有工作狀態。 | 某個角色的調查線索。 |
| `room` | 群像 Room 中所有 Chat 共享的資料。普通會話中與 Chat 相同。 | 同一房間的閘門狀態。 |
| `chat` | 一條聊天獨享的資料。 | 只屬於駕駛臺 Chat 的調查記錄。 |
| `preset` | 同一預設下共享的配置或資料。 | 可選地圖清單。 |

群像中的 `api.environment.room` 是外層 Room 的 ID，`chat` 是其內目前 Chat 的 ID，`participant` 是目前角色。開啟房間列表時可以有 `room` 而沒有 `chat`。角色透過 `api.Communications.chatSend` 向自己加入的 Chat 發言；EnvAgent 透過 `chats` Library 管理成員。

同一個人物在 Room 中使用同一人物會話，目前 Chat 隨互動變化。用 Room、Chat 和人物的 ID 識別事件和作用域。共享的結構化事實由外掛按修訂寫入；向角色同步事實時，先完成狀態寫入，再向有權獲知的 Chat 發出訊息。Chat 內區域性資料放在 Chat scope。允許角色讀取的欄位透過所屬 Skill 投影，可用 `api.Hooks.watch({key})` 在下一次模型請求送出前收到修訂變更。預設設計流程見[群像預設的角色與狀態設計](../presets/modes.md#topic-3)。

<a id="topic-7"></a>

## 做成可維護的聯動

給事件取業務含義明確的名字，例如「交接已確認」「嫌疑線索已核實」。讓觸發它的工具驗證輸入和權限。把只有 EnvAgent 知道的規則放在環境層。通知角色時寫它需要知道的後果和來源。使用 `api.Hooks.source<T>(service).ready.emit(value)` 和簽名 Asset 交換跨外掛事件及內容。將 UI 按鈕對映到已有的業務操作，讓選擇、展示和智能體呼叫複使用同一份規則。

測試至少覆蓋一次正常更新、重複輸入、併發寫入、無房間上下文、同一 Room 的兩條 Chat 同名狀態鍵、撤銷外掛作用域，以及已有聊天重新開啟。驗證實際狀態和可見結果，避免把「已排隊」當成「已執行」。涉及群像時，用同一 Room 下的兩條 Chat 和至少一個只加入其中一條的角色檢驗邊界。

群像角色及其可選的 SearchAgent 併發準備。在 Room 開放期間，角色持續處理已加入場景中的訊息，使用者切換或退出場景檢視時仍可觸發相應工具。準備和開場需要的共享狀態由清單宣告，或由首次使用該狀態的工具冪等初始化。`room.loaded` 在開場完成後非同步投遞，適合此時才應啟動的操作。透過修訂編號處理共享狀態的併發衝突，各角色的開始和結束事件可以按不同順序抵達。
