<a id="topic-1"></a>

# 資料庫與結構化狀態

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · **繁體中文** · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Library

```ts
const volume = await api.Storage.getContainer("plugin")
const file = await api.ContainerFS.getFile(volume, "settings.library")
const asset = await api.ContainerFS.open(file, ["read"])
try {
    const db = await api.Library.openDB(asset)
    try {
        const tx = db.transaction("settings", "readonly")
        const flag = await tx.store.get("flag")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(asset) }
```

以相同的套件身分及簽署憑證更新後，首次呼叫 `api.Storage.getContainer("plugin", scope)` 時會遷移舊 `db` API 的資料。透過 `api.ContainerFS` 開啟 `data.library`。`entries` 儲存區保留原有的鍵，每筆資料含有 `content`、`revision` 和 `updatedAt`。新 Library 可編輯。宿主會驗證遷移結果，並保留舊資料庫以供還原。

<a id="topic-3"></a>

## 結構化狀態與卡片

`api.environment` 可提供 `session`、`chat`、`room`、`preset`、`agent` 和群像中的 `participant`。如果本次事件沒有相應物件，其欄位可缺失或為 `null`。DB API 與結構化狀態都支援 `session`、`room`、`chat` 和 `preset`。普通對話中 `room` 與 `chat` 指同一個儲存作用域；群像的 Room scope 覆蓋其內所有 Chat，Chat scope 由宿主按 Room 與 Chat 兩級隔離。

| API | 參數與結果 |
| --- | --- |
| `db.transaction("state", "readonly").store.get(key)` | `{key,value,revision}` |
| `const tx = db.transaction("state", "readwrite"); await tx.store.put({revision,value}, key); await tx.done` | `value: object` · ≤ 32,768 |
| `stateEntries[].onChange` | 儲存新值後，向本包 Hook 傳送 `{name:"state.changed",key,scope,value,previous,revision}`。寫入相同值沿用原修訂。 |
| `skills[].stateEntries` | 透過授權 Skill 的唯讀 Library 讀取狀態，以外掛業務操作修改。 `api.Skills.inspect(skillUrl)` → `stateLibrary` → `state` → `db_key` → `api.Hooks.watch({key})`. |
| `skills[].cards` | 允許指定角色引用本外掛宣告的卡片。卡片繫結的狀態透過目前作用域讀取。 |

宣告瞭 `onChange` 的條目會在寫入 SQLite 前為通知預留佇列位置。佇列滿時，`tx.done` 回傳錯誤，值和修訂編號保留。呼叫方可稍後用目前修訂編號重試。

```js
const container = await api.Storage.getContainer("plugin", "room")
const file = await api.ContainerFS.getFile(container, "state.library")
const url = await api.ContainerFS.open(file, ["read", "write"])
try {
    const db = await api.Library.openDB(url)
    try {
        const tx = db.transaction("state", "readwrite")
        const {revision} = await tx.store.get("station")
        await tx.store.put({revision, value: {line: "Ready"}}, "station")
        await tx.done
    } finally { await db.close() }
} finally { await api.ContainerFS.close(url) }
```

完整欄位、範例程式、訂閱行為及事件防重見 [外掛聯動指南](automation.md)。

<a id="topic-4"></a>

### 卡片本地化

在 `cards[].labels` 中宣告要翻譯的文案。每張卡片可宣告 1–48 個文案鍵。鍵以英文字母開頭，最多 48 個字元，可包含英文字母、數字和下劃線。每條文案最多 240 個字元。

```json
{
  "cards": [{
    "id": "station",
    "title": "Station status",
    "state": "station",
    "labels": { "current": "Latest report" },
    "program": "root = Col([Title($title, \"md\"), Text($labels.current), Text($line)])"
  }],
  "i18n": {
    "locales": {
      "zh-Hans": {
        "/cards/0/title": "值班状态",
        "/cards/0/labels/current": "最新上报"
      },
      "zh-Hant": {
        "/cards/0/title": "值班狀態",
        "/cards/0/labels/current": "最新回報"
      }
    }
  }
}
```

宣告 `labels` 的卡片自動獲得 `$labels`、`$title` 和 `$locale`，因此繫結卡片的狀態需要避開這三個鍵。開啟卡片或切換介面語言時，宿主按[清單本地化規則](runtime.md#topic-6)重新解析文案，沿用已儲存的狀態以及同一份簽名程式。使用者輸入、報告內容等狀態欄位仍以原文顯示。[工具軌跡卡片](skills-settings.md#topic-3)也可使用此宣告。

處理器需要生成隨語言變化的內容時，可使用 SDK 的 `defineI18n`。例如，工具可以在回傳值中附加譯文，再由結果卡片透過 `$data` 引用。每次回呼應按當次語言計算文字。需要隨介面語言即時變化的獨立欄位標籤應放在 `cards[].labels` 中。
