# Library 與容器檔案

用 `api.Storage.listLibraries()` 查詢可用資料庫與參數化查詢。將 `kind` 和 `scope` 交給 `getLibrary` 取得 AssetURL。提供者支援觀察時，`Library.watch(url)` 會發出已提交的變更。用 `read` 重新讀取。可恢復的 Flow 可經 `Communications.subscribeFlow({flow})` 投遞到 Inbox。

使用 `await using` 管理 Library 範圍。讀取用 `api.Library.read(url)`，編輯用 `api.Library.transform(url)`，離開範圍時 `await using` 自動呼叫 `finish()`，提交成功的編輯。Library 操作失敗時復原交易。URL 可從 `api.Storage.getLibrary(kind, scope)` 或文件參照取得，主機會在使用時重新檢查權限。

手冊的 `index` 倉庫中 `root` 記錄包含每個主題的 `key`、`title`、`sections` 和 `assetUrl: AssetURL`。`topics` 倉庫仍以主題文字鍵索引，記錄包含 `text` 和 `assetUrl: AssetURL`。

公開知識目錄 `getLibrary("catalog")` 的 `entries` 倉庫使用 AssetURL 物件作為鍵，每筆記錄包括 `assetUrl: AssetURL`、`library: AssetURL`、`title`、`description` 和 `writable`。將條目的 `assetUrl` 物件直接用於讀取、搜尋或已授權的編輯；`library` 指向所屬 Library 的索引 Asset。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        await using edit = await api.Library.transform(asset)
        if (edit.version === 0) {
            const schema = await edit.upgrade(1)
            await schema.createStore("notes", { keyPath: "id" })
            await schema.createIndex("notes", "title", "title", { unique: true })
        }
        const notes = edit.store("notes")
        await notes.put({ id: "today", title: "Night sky", body: "The first star" })
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL` 識別儲存容器，`PathURL` 識別檔案或目錄。兩者都屬於原所有者。外掛身分由套件名稱及簽署憑證共同決定。
- PresetAgent 會用 `PluginDev.projectOpen({id})` 開啟既有草稿，或用 `projectCreate({name})` 建立草稿。用 `api.Storage.getContainer("pluginDraft")` 取得目前專案的容器，再透過 ContainerFS 開啟 `manifest.library`，讀取 `manifest` 倉庫中鍵為 `root` 的記錄。
- `getDirectory(container, "")` 回傳根目錄 PathURL；`stat(path)` 可檢視檔案或目錄。`rename(path, newName)` 在原目錄內重新命名，遵循 `move` 的鎖定和衝突規則；根目錄及受管理檔案不可重新命名。
- `api.ContainerFS.open` 預設僅供讀取。持有寫入控制代碼時，其他讀取或寫入控制代碼無法開啟同一檔案。呼叫結束時宿主會釋放剩餘的控制代碼並中止未認可的交易。
- `api.Assets.openRead` 提供可讀位元組流，`api.Assets.openWrite` 返回可寫位元組流，關閉時原子取代。資料庫開啟期間不可直接改寫檔案。
- 跨外掛分享資源時，使用 `api.Assets.grant(asset, packageName, ["read"])` 回傳的 URL。授權僅在簽發時所在的預設有效。每次存取都會檢查原所有者、中間轉授者和接收者的簽署身分、啟用狀態及預設作用域。轉授須持有 `ownership` 和每項授出的權限。撤銷授權也會撤銷下游授權。通知接收方前，請先關閉寫入控制代碼。
- `store.iterate(range, direction)` 傳回非同步迭代器。索引支援 `unique` 和 `multiEntry`。字串欄位會自動加入 FTS5，小於三個字元的查詢使用短字串比對。向量索引須明確宣告 `dimensions`，用 `index.nearest(vector, limit)` 進行精確餘弦搜尋。
- `db.getAllKeys(store, range?, count?)`、`store.getAllKeys(range?, count?)` 與 `index.getAllKeys(range?, count?)` 僅回傳主鍵，不傳回記錄值，也不放寬權限。範圍、順序與 `count` 上限和 `getAll` 相同；一般鍵範圍掃描只投影鍵，權限過濾仍由主機執行。
- `LibraryKey` 支援字串、數字、標準 `TypedURL<URLType>` 物件與其複合陣列索引鍵，例如 `["entry", assetUrl]`。讀取、寫入、範圍篩選（`only`、`lower`、`upper`）與游標採用相同的索引鍵類型。URL 索引鍵直接傳入物件，游標傳回的 `key` 與 `primaryKey` 可繼續用於查詢。各資料庫可限制索引鍵類型。
- 在同一讀寫交易中逐筆刪除時，使用 `for await (const row of store.iterate()) await store.delete(row.primaryKey)`。索引游標依索引鍵和主鍵的組合繼續讀取，刪除目前的記錄不會略過下一筆。如果變更索引鍵讓記錄移到尚未走訪的位置，它可能再次出現。

## 預設和模板編輯（PresetEditing）

`PresetEditing` 透過 `api.Storage.getContainer("preset")` 取得目前預設的容器。容器只列出 `preset.library`、`templates/<role>.library` 和 `catalog.library`。這些都是主機管理的真實 SQLite Library：歸屬、檔名和改名由主機管理，原始位元組不透過 Assets 或 LibraryFile 直接暴露，而是統一用標準 `api.Library.transform(url)` 或 `api.Library.read(url)` 讀寫，並在每次編輯後關閉檔案控制代碼。`preset.library` 的 `preset` 倉庫與 `templates/<role>.library` 的 `template` 倉庫都以 `"root"` 為鍵儲存可編輯工作版，另有主機私有的 `runnable` 倉庫儲存最近一次驗證通過的執行版；編輯角色看不到也不能修改 `runnable`。`catalog.library` 只有一個唯讀 `catalog` 倉庫（鍵 `"root"`），主機依可用模板和已安裝背景產生其中的 `templates` 和 `backgrounds` 清單。

對 `preset.library` 或模板檔案呼叫 `api.Library.transform(url)` 後，用 `db.get(store, "root")` 讀取記錄，修改後用 `db.put(store, record, "root")` 寫回並呼叫 `finish()`。提交直接寫入真實工作版，不需要舊式投影或整檔替換；符合記錄模式但暫不能成為執行版的修改也會保留在工作版中。`db.diagnostic`（或提交結果中的 `diagnostic`）會給出 `Unpublished working version:` 或 `Unpublished template working version:` 診斷，主機繼續執行最近一次有效版本。保留根記錄與無關欄位，依診斷繼續編輯並提交同一記錄即可修復；修復後自動發布到 `runnable` 和主機設定，從下一回合生效。記錄模式、權限或建庫／升級操作失敗會拒絕本次寫入並回滾。預設存在未解決診斷時，模板編輯會回傳要求先修復預設的診斷；修復預設後，等待中的模板工作版會繼續協調發布。

預設和模板 Library 使用主機固定的聯合權限：檔案控制代碼存取、`LibraryPolicy` 的倉庫讀寫規則、欄位讀寫規則和記錄模式一起校驗。`preset` 倉庫允許編輯已宣告的預設欄位，`id`、`agentTemplateAssets` 等身分和主機欄位不能由編輯角色改寫。`template` 倉庫只允許編輯 `name` 和 `instructions`，`role`、`url` 及身分欄位由主機管理；首次編輯會生成預設自己的模板副本並更新 `agentTemplates[role]`。呼叫端不能自選角色、建立或刪除倉庫、刪除或清空 `root` 記錄，也不能讀寫 `runnable`。`catalog` 對編輯角色唯讀，寫入會被拒絕；目錄檔案仍由主機按原始位元組受管，損壞時主機保留 `.before-catalog-repair` 備份並從目前可用資源重建。

舊 `.json` 預設首次讀取會生成 `preset.library`，原 JSON 保持不變。缺少 `runnable` 的舊預設或模板 Library 首次開啟時會遷移為雙倉庫結構，並把原始位元組分別儲存為 `preset.library.before-preset-editing` 或 `templates/<role>.library.before-template-editing`。舊會話中的暫存編輯會遷入工作版，原階段記錄歸檔保留。內嵌舊 `agentTemplateAssets` 遷入 `templates/<role>.library` 時，已存在的預設 Library 會保留 `preset.library.before-template-assets` 備份；已存在的模板檔案優先，不會被覆蓋。模板結構遷移、損壞修復和重新分配會保留 `templates/<role>.library.before-template-editing`、`.before-template-repair` 或 `.before-template-reassignment` 原始副本，預設損壞修復保留 `preset.library.before-repair`。既有備份不覆蓋，損壞檔案被隔離，其他預設仍可使用。

內建模板繼續透過公開模板 API 提供：每個角色對應 `minirp://assets/minirp.base/agent-<role>` 的公開 `application/vnd.sqlite3` 模板 Library（例如 `agent-temporary` 可用於 `subagentSpawn`），記錄仍是 `template/root` 的 `url`、`role`、`name` 和 `instructions`。外掛清單的 `agentTemplates` 也可繼續列出本包的公開模板 Library，供同一模板解析入口使用。

## 訂閱已提交的變更

對獲准的 `memory` 和目前工作階段的 `history`，已提交的變更與對應的 Inbox 通知在同一交易中儲存。訂閱可以喚醒 Agent，重新開啟同一工作階段後繼續投遞。

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 通知與 `api.Communications.inboxStatus()` 的訂閱項目都使用 `{type:"library", url:AssetURL}` 表示 Library 來源。確認 `source.type === "library"` 後，直接把 `source.url` 傳給 `api.Library.read`。訂閱清單屬於 Inbox，不是 Outbox 工作；完整訂閱負載由指令碼透過 `Library.read` 或 `Library.watch` Flow 讀取。

Flow 通知在 Inbox 中只攜帶通知 ID、來源、修訂號或狀態等定位資訊。收到通知後，用 `await api.Storage.getLibrary("flows")` 和 `api.Library.read` 讀取原值：`values` 倉庫以通知 ID 為鍵保存完整原值，`notifications` 倉庫保存 `{id,source,mode,revision,status,value}`。讀取時重新檢查目前權限；撤銷、簽署身分變化或分支截點之後不可讀取。

Room 和 Preset Library 的 `Library.watch(url)` Shared 訂閱在觀察歷史超出保留視窗、epoch 重設或歷史不連續時，會收到一則僅含定位資訊的缺口通知：`kind: "gap"`、`needsResync: true`，`reason` 為 `"retention"`、`"epoch"` 或 `"discontinuity"`。通知不帶業務負載，`flows` Library 的 `values` 和 `notifications` 也不會為這個缺口產生假值。缺口通知發出後，該訂閱游標推進到目前修訂；先重新讀取目前 Library，再消費之後的事件。Hook journal 的全域 `seq` 在不同來源之間跳號很正常，不會僅因數字不連續而誤報缺口。

匯入舊歷程不會補發通知。因歷程通知而產生的回覆仍可從歷程讀取，也可由即時 Flow 觀察，但不會再次投遞到該歷程訂閱，避免 Agent 反覆喚醒自己。

`world`、房間範圍的 `knowledge` 和房間範圍的 `searchCache`（舊 `research` 位址同樣適用）觀察目前獲准的房間。預設範圍的 `searchCache` 與預設編輯上下文中的 `knowledge` 種子觀察目前獲准的預設資源。每個房間的 `knowledge` 是獨立快照，預設種子之後的修改不會修改該房間或通知它的訂閱。訂閱在同一工作階段重新開啟後恢復，相關變更提交後會發出 `invalidate`。只有宿主提交快取記錄後才會發出變更通知。房間與預設的每個觀察來源保留最近 64 個變更修訂供補取。收到通知後，用 `await using` 和 `Library.read` 讀取目前記錄。

`chats` Library 同樣支援持久的 `Library.watch(url)` 訂閱。目錄及管理檢視觀察呼叫方可見的聊天目錄與成員變更。`history` 檢視還會觀察指定 Chat UUID 的獲准歷史。即使使用 `current:true`，取得的 URL 也固定指向當時的 Chat。`query`、`before` 和 `limit` 僅影響讀取結果。通知僅包含獲准投影的提交修訂，保護他人的私人聊天及加入前無權讀取的訊息。權限、成員範圍或角色失效會使訂閱失效，重新加入後須重新訂閱。仍獲准的訂閱在同一工作階段重新開啟後補取修訂，分支不繼承觀察登錄。

其他投影依 `Storage.listLibraries()` 顯示的 `watch` 模式、提供者能力及目前權限而定。即時觀察來源中，只有可恢復的來源支援 Inbox 訂閱。

## 文字嵌入與向量索引

在模型設定中為文字嵌入單獨選擇與 OpenAI 相容的供應商及模型。此功能預設關閉，兩種指派模式共用設定。明確呼叫時才會把指定的文字送至供應商。外掛須宣告 `model` 權限。Agent 使用 `await api.Library.embed(text)`。

```ts
const vector = await api.Library.embed("港口的潮汐")
await using db = await api.Library.read(asset)
return await db.store("notes").index("similarity").nearest(vector, 5)
```

先在版本升級交易中，以 `schema.createIndex("notes", "similarity", "vector", {dimensions: vector.length})` 建立索引，再將 `vector` 欄位寫入每筆記錄。請在交易之外等待嵌入的網路請求。更換嵌入模型後，重新產生現有記錄的向量，再以同一模型搜尋。

## Linux 工作容器

工作容器使用 Alpine Linux 3.25 ARM64（`aarch64`）。升級會保留舊工作區的檔案、檢查點和分支。舊的 x86-64 ELF、Python 原生擴充套件及 npm 原生相依套件可按需重新為 Linux ARM64 建置。

已簽署的外掛宣告 `workspace.execute` 後，可在有工作容器的 Agent 呼叫 Action 期間存取該容器。權限涵蓋整個 Linux 工作目錄及指令執行，請只授權給信任的外掛。預覽、一般背景通知及沒有工作容器的工作階段均無法執行指令。外掛專屬儲存的 ContainerURL 也不可用於執行指令。

`Workspace.shell(input)` 在本次執行等待結果，stdout 和 stderr 合併並完整交付到 guest 輸出上限；超限會明確失敗。`Workspace.startShell(input)` 傳回 `ValueTask<ShellController,ShellOutput>`。Shell 工作由發起工作階段的 Outbox 託管，建立它的 `exec` 結束不會取消該工作。用 `task.watch()` 取得 `SharedFlow<ShellOutput>`，用 `task.readHistory({cursor?,limit?})` 讀取歷史（省略參數讀取預設歷史），用 `task.controller.cancel()` 請求取消；以 `const outbox = await api.Skills.open("Outbox")` 開啟後，可用 `outbox.listTasks()` 和 `outbox.getTask({id})` 取得同一工作引用。終態繼續提供建立時確定、寫入完整輸出的固有 AssetURL，受資源授權限制；輸出值不會按大小改為 Asset。舊的 `waitShell`、`watchShell` 和 `cancelShell` 已移除，`startShell` 不再公開 `StateFlow`。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await ReadableStream.from([await api.Text.encode("done")]).pipeTo(await api.Assets.openWrite(asset))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS 使用 `/workspace` 下的相對路徑存取一般檔案及目錄，拒絕越界路徑與符號連結。開啟檔案時會取得當前版本的快照。寫入成功或 Library 寫入交易認可後，Shell 即可看到結果。若 Shell 修改了檔案，請關閉舊的控制代碼、重新開啟並合併變更，再重試。多個讀取控制代碼可以並存，寫入需要獨占存取。每次檔案傳輸上限為 128 MiB。工作容器的檔案不支援 `ownership`，也不能直接轉授。

工作容器 URL 僅隨目前的呼叫情境提供。將它儲存在外掛資料不會延長執行權限。每個被呼叫的服務都必須各自宣告執行權限。

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · **繁體中文** · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
