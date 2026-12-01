<a id="topic-1"></a>

# 資料庫與結構化狀態

<!-- doc-languages -->
[简体中文](../../../plugins/state.md) · **繁體中文** · [English](../../en/plugins/state.md) · [日本語](../../ja/plugins/state.md) · [한국어](../../ko/plugins/state.md) · [Español](../../es/plugins/state.md) · [Français](../../fr/plugins/state.md) · [Deutsch](../../de/plugins/state.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## DB

資料使用 SQLite 保存。外掛只能開啟自己的 `session`、`room`、`chat` 或 `preset` 分割槽，預設 `session`。所有方法需 `db` 權限。鍵是 1–500 字元的字串。寫入和替換文字上限 256 Ki UTF-16 字元。透過 `revision` 防止覆蓋其他呼叫已經提交的修改。

| API | 參數與結果 |
| --- | --- |
| `db.get` | `{scope?,key,start?,length?}` → 未找到時為 `{missing:true}`，否則為 `{key,revision,content,total_chars,start,next_offset}`。`length` 預設 12000，最大 64000；`next_offset:null` 表示讀完。 |
| `db.put` | `{scope?,key,content,expected_revision?}` → `{key,revision,total_chars}`。已有鍵需要匹配目前修訂編號。建立時可傳 `0`。 |
| `db.patch` | `{scope?,key,old_string,new_string,replace_all?,expected_revision?}` → `{key,revision,total_chars}`。預設要求 `old_string` 唯一，找不到或競爭時拒絕。 |
| `db.delete` | `{scope?,key,expected_revision}` → `{deleted:true,key}`。 |
| `db.list` | `{scope?,prefix?,after?,limit?,notes_only?}` → `{entries,next_after}`。`entries` 包含 `key,revision,chars,snippet`；將上一頁 `next_after` 作為下一頁 `after`。 |
| `db.search` | `{scope?,query,match?,prefix?,offset?,limit?,newest_first?,notes_only?}` → `{matches,next_offset,algorithm}`。`match` 選 `all`、`keys` 或 `content`，採用 SQLite FTS5 trigram 或字面搜尋。 |

`db.list`、`db.search` 的 `limit` 預設 30，範圍 1–200。`notes_only` 可排除以下劃線開頭的記錄。
<a id="topic-3"></a>

## 結構化狀態與卡片

`api.environment` 可提供 `session`、`chat`、`room`、`preset`、`agent` 和群像中的 `participant`。如果本次事件沒有相應物件，其欄位可缺失或為 `null`。DB API 與結構化狀態都支援 `session`、`room`、`chat` 和 `preset`。普通對話中 `room` 與 `chat` 指同一個儲存作用域；群像的 Room scope 覆蓋其內所有 Chat，Chat scope 由宿主按 Room 與 Chat 兩級隔離。

| API | 參數與結果 |
| --- | --- |
| `state.get` | `{key}` → `{key,scope,value,revision}`。只能讀本外掛宣告且目前有對應上下文的條目。 |
| `state.set` | `{key,value,expected_revision}` → 同上。修訂需匹配，`value` 是最多 32,768 字元的 JSON 物件。 |
| `stateEntries[].onChange` | 儲存新值後，向本包 Hook 傳送 `{name:"state.changed",key,scope,value,previous,revision}`。寫入相同值沿用原修訂。 |
| `skills[].stateEntries` | 允許指定角色讀取本外掛的宣告條目。生成的讀取工具返回 `db_key` 供 `db_read`、`db_watch` 使用。由外掛業務工具處理修改。 |
| `skills[].cards` | 允許指定角色引用本外掛宣告的卡片。卡片繫結的狀態透過目前作用域讀取。 |

宣告瞭 `onChange` 的條目會在寫入 SQLite 前為通知預留佇列位置。佇列滿時，`state.set` 回傳錯誤，值和修訂編號保留。呼叫方可稍後用目前修訂編號重試。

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
