<a id="topic-1"></a>

# 技能與設定

<!-- doc-languages -->
[简体中文](../../../plugins/skills-settings.md) · **繁體中文** · [English](../../en/plugins/skills-settings.md) · [日本語](../../ja/plugins/skills-settings.md) · [한국어](../../ko/plugins/skills-settings.md) · [Español](../../es/plugins/skills-settings.md) · [Français](../../fr/plugins/skills-settings.md) · [Deutsch](../../de/plugins/skills-settings.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## Skills

```js
return (await api.Skills.list()).map(({url, active}) => ({url, active}))
```

模型工具的 `names` 陣列使用 `api.Skills.list()` 傳回的 URL。外掛處理函式使用這次呼叫傳入的 `api`，透過 `api.Skills.open(url)` 直接開啟已授權的 Skill。兩端皆可使用 `api.Skills.inspect(url)` 按名稱查詢有權使用的 Action 和 Hook。Action 記錄包含參數和結果，Hook 記錄包含狀態型別和訂閱網址。讀值時，從已繫結的服務 Stub 取用唯讀欄位，再呼叫 `current()`、`next()` 或用 Flow 轉接器讀取。共用文件只包含呼叫者有權讀取的成員。

名稱唯一的直接屬性（例如 `api.Ripgrep`）與 `await api.Skills.open("Ripgrep")` 或使用 SkillURL 開啟時指向同一 Stub。若 Skill 具有服務，`api.Actions.stub(service)` 也返回同一 Stub。短名稱重複時使用完整 SkillURL。

反射記錄中的 `kind` 表明成員的實際呼叫方式。一般 RPC Action 回傳 Promise，串流 Action 回傳 AsyncIterable，宣告為 StateFlow 或 SharedFlow 的成員遵循對應的 Flow 契約。標準 Action 也可以回傳 Flow：結果型別記錄 `format: "action-flow"` 和 `resultFlow`，指令碼取得繫結目前執行的 StateFlow 或 SharedFlow；一般 AsyncIterable 不能當作 Flow。標準 Action 也可使用統一 Task 契約：`Task<Controller>` 或 `ValueTask<Controller, State>`；所有工作提供 `task.controller.cancel()`，只有帶狀態的工作提供 `task.watch()` 和 `task.readHistory({cursor?,limit?})`。`kind` 是開放的已註冊工作類型。公開的 Outbox 操作只有 `api.Outbox.listTasks()` 和 `api.Outbox.getTask({id})`：`listTasks()` 傳回完整 `Task[]`（含擴充註冊工作），`getTask({id})` 傳回同一引用且不內嵌狀態或歷史陣列的可呼叫 Task。歷史 `items` 與 `SharedFlow` 公開同一 State 型別。泛型 State 為 `ShellOutput`、`ExecOutput` 和 `SubagentOutput`。`Workspace.startShell()` 傳回 `ValueTask<ShellController,ShellOutput>`，不再公開 `StateFlow`；舊 `Communications.outboxStatus`/`cancelCall` 和 `Subagents` 的 `watchRun`/`cancelRun` 不再公開。`Actions.stub` 等純本機 SDK 輔助方法為同步成員。SDK 將取決於角色、啟用狀態、提供者或權限的能力宣告為選用項目，使用前透過 `Skills.open`、`Skills.inspect` 或成員存在檢查確認。

Harness 與內建外掛也會透過所屬 Skill 註冊並繫結公開的 Action 和 Hook。探索、文件、繫結、派發和訂閱都使用同一份已註冊契約。宿主捷徑使用同一個已獲授權的繫結。參閱[外掛與 Skill](foundations.md)。

<a id="skill-description"></a>

預設啟用的 Skill 從第一次模型請求起，就會把 `description` 放入系統提示。可見但尚未啟用的 Skill 提供摘要，仍使用獨立工具 `activateSkill` 啟用，並從下一次模型請求起呼叫。

在 `description` 用一句話說明使用時機。需要補充時，用簡短的項目符號寫清以下內容。

- 主要呼叫流程，包括第一個 Action 和下一步。
- 最容易誤解的行為，例如受理回執與實際完成的差別。
- 會影響操作的關鍵限制，例如範圍、副作用或權限。必須記住的事項可在 `important` 強調。

把公開文件 Library 的 AssetURL 填在 `documentation`，宿主會隨已啟用的 Skill 提供入口。在 `actions/<方法名>`、`hooks/<欄位名>` 和 `properties/<屬性名>` 倉庫中說明各 Action、Hook 和本機屬性，提供 `description`、可選 `usage` 和範例 `examples`，並在 `documentation/root` 提供使用說明。成員說明寫在 TypeScript JSDoc 中。發佈時宿主從 TypeScript 服務補齊契約欄位，並拒絕缺少、多餘或與契約不符的記錄。

```json
{
  "name": "Reports",
  "description": "Record a shift handoff.\n- Submit it with report.\n- Read ready for the saved status. It starts empty.",
  "important": "Keep credentials out of reports.",
  "access": {"agents":["chat"]},
  "service": { "type": "action", "href": "minirp://actions/example.reports/reports" },
  "documentation": { "type": "asset", "href": "minirp://assets/example.reports/guide" }
}
```

在 Agent 的 Code Mode 中，使用 `activateSkill` 和 `{"names":[{"type":"skill","href":"minirp://skills/example.reports/Reports"}]}`。下一次 `exec` 按需查閱。

```js
const skill = { type: "skill", href: "minirp://skills/example.reports/Reports" }
const {documentation: url} = await api.Skills.inspect(skill)
await using db = await api.Library.read(url)
return await db.get("actions", "report")
```


[TypeScript → Skill](getting-started.md) · [SDK](README.md)

<a id="topic-3"></a>

## 工具軌跡展示

可給 `skills[].display.<method>` 增加 `presentation`，在 Android 和 WebUI 的工具軌跡中顯示只讀 OpenUI 卡片。`arguments` 和 `result` 分別指定參數和結果卡片，可以只填一項。它們的值是同一份簽名清單頂層 `cards` 中的 `id`，可以與用於普通回覆的卡片分別宣告。用於軌跡展示的卡片省略 `state` 欄位。

例如，`report` 工具宣告 `"presentation": {"arguments":"report-input", "result":"report-output"}`。在同一清單中宣告對應卡片。

```json
{
  "cards": [
    {"id":"report-input", "title":"上报的状态", "program":"root = Col([Title($title, \"md\"), Text($data.line)])"},
    {"id":"report-output", "title":"已保存的状态", "program":"root = Col([Title($title, \"md\"), Text($data.value.line)])"}
  ]
}
```

- `$data` 是工具軌跡中的本次參數或結果。JSON 解析後按物件、陣列、數字、布林值、字串或 `null` 傳入。返回普通文字的工具收到字串。範例的參數包含 `line`，結果包含 `value.line`。
- `$tool` 是宿主提供的完整工具名，例如 `report`。`$phase` 是 `arguments` 或 `result`。
- `$title` 是按目前語言解析後的卡片標題，可在程式中直接顯示。`$locale` 是本次展示請求的語言標籤，未提供時為空字串。
- 在卡片宣告中提供 `labels` 後，透過 `$labels.<key>` 讀取翻譯後的欄位標題和提示。普通回覆卡片使用同一份[卡片本地化契約](state.md#topic-4)。
- 軌跡元件包括 `Badge`、`Card`、`Chart`、`Col`、`Divider`、`Row`、`Table`、`Text`、`Title` 和 `ToolFacts`。只讀頁面禁用動作互動，內容安全策略阻止網路、圖片和 Asset 載入以及 Worker。可以使用純表示式計算顯示值。把參數和結果作為卡片資料傳入，保持簽名卡片的 OpenUI 程式固定。
- 模型收到原有的工具定義和回傳值。工具軌跡保留參數和結果的原始文字供複製。未宣告展示、卡片不可用、渲染失敗、工具回傳錯誤或資料超出展示限制時，宿主顯示原有文字或 JSON。

測試時從真實聊天呼叫工具。展開軌跡並分別檢查參數、結果和原始資料複製。再觸發一次錯誤，或構造一次無法渲染的卡片，確認原始文字仍可讀、可複製。用窄視窗或手機複查較長的欄位。完整清單見 [航站狀態範例](../../../../examples/room-status/plugin/manifest.jsonl)。

`ToolFacts(rows, status, note, more, less)` 用於只讀軌跡。提供最多 18 個 `{label, value, mono?}` 形式的欄位。標題和取值使用純文字字串，`mono` 可將取值設為等寬字型。文字可選擇，長欄位可單獨展開。`status` 和 `note` 為空時隱藏，`more` 和 `less` 是展開與收起的文案。可以使用卡片的 `$labels` 為這些文字提供譯文。

<a id="topic-4"></a>

## 設定

[`api.Storage.getContainer("plugin")` → `settings.library` → `settings`](state.md) · `settings.changed`

<a id="topic-5"></a>

### Secrets API

在外掛詳細資料頁設定憑證 ID、信任的 HTTPS 資源網址與 HTTP 方法。外掛須宣告 secrets、http 和所有目標來源。主機依套件名與簽章隔離憑證。外掛不能讀取、設定金鑰或更換目標網址。只授權信任的服務，請勿使用會回傳請求標頭的網址。

```ts
const id = "reports"
const status = await api.Secrets.status({ id })
if (status.authorized) {
  const { status, body } = await api.Secrets.request({ id })
}
```

[OAuth 2.0 Device Authorization Grant](https://www.rfc-editor.org/rfc/rfc8628) · `api.Secrets.authorize({id})` → `{ verificationUri, userCode, interval, expiresIn }` → `await api.Secrets.waitForAuthorization({id})` → `{ authorized: true }` · `api.Secrets.poll({id})` → `{ authorized, interval? }` · [`api.Secrets.refresh({id})`](https://www.rfc-editor.org/rfc/rfc6749#section-6) · [`api.Secrets.revoke({id})`](https://www.rfc-editor.org/rfc/rfc7009)

Base 的搜尋和網頁抓取設定使用同一儲存，以服務名作為金鑰 ID。Windows 使用目前使用者的 DPAPI，Android 使用 Android Keystore，Linux 使用使用者私有配置目錄中的金鑰加密。

Android 和桌面使用 HarnessCore 內建的同一份 `minirp.base` 設定宣告。分組、頁序、抓取選項和開源許可由該宣告提供。模型、供應商及平台專屬設定透過宣告中的連結開啟相應宿主編輯器。

| 節點 `type` | 欄位與行為 |
| --- | --- |
| `group` | 用 `items` 宣告同一標題下的子節點。 |
| `page` | 用 `items` 宣告可獨立開啟的子頁面。 |
| `boolean` | `default` 為布林值，顯示開關。 |
| `choice` | `options:[{value,title}]`，1–20 項。`default` 可指定預設選項值。 |
| `text` | `default` 為字串，`multiline:true` 啟用多行，最大 16000 字元。 |
| `link` | `url: {handler:"open-report"}` 綁定此套件在 `actions.handlers` 登記的處理函式。點擊時用戶端提交外掛 ID 和設定 `key`，由主機驗證權限後執行回呼。 |
| `markdown` | `content` 指向 MIME 為 `text/markdown` 的 Asset ID，也可用 `markdown` 填寫內聯文字。Android 頁面載入上限 256 KiB。 |
| `openui` | `assetUrl` 使用 AssetURL 物件，指向此套件宣告的 `text/plain` Asset。主機讀取靜態或動態資源，並直接在清單中呈現 OpenUI。 |

第三方設定的回呼綁定留在套件內，用戶端只收到互動所需的識別碼。內建設定連結由主機投影為 HookURL。打包遷移可識別舊版字串 `icon`、`assetUrl` 與舊連結，並在新的簽署清單寫入現行格式。

節點使用全包唯一的 `key`，除 Markdown 外均填 `title`。透過 [清單本地化](runtime.md#topic-6) 翻譯標題、描述、內聯 Markdown 和選項標題。現有 `titles` 語言對映繼續可用。每組最多 50 項，巢狀最多 5 層。宿主內部設定繫結僅開放給內建外掛。

Android 可用選用欄位 `icon` 顯示設定圖示，例如 `"icon": {"type":"asset", "href":"minirp://assets/example.minichat.roomstatus/settings-icon"}`。URL 指向本包 `Assets` 宣告的 PNG、JPEG 或 WebP 資源，允許使用私有 Asset。靜態檔案與動態 Asset 都透過宿主的 Asset 流和預設作用域驗證，Android 最多讀取 256 KiB。

OpenUI 設定項沿用 Asset 的預設作用域和可見性。宿主向卡片提供字串狀態 `$appPlatform` 和 `$appVersion`，用於展示應用平台和版本。
