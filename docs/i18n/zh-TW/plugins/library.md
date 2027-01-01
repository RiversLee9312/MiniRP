# Library 與容器檔案

用 `api.Storage.listLibraries()` 查詢可用資料庫與參數化查詢。將 `kind` 和 `scope` 交給 `getLibraryAssetURL` 取得 AssetURL。提供者支援觀察時，`Library.watch(url)` 會發出已提交的變更。用 `read` 重新讀取。可恢復的 Flow 可經 `Communications.subscribeFlow({flow})` 投遞到 Inbox。

使用 `await using` 管理 Library 範圍。讀取用 `api.Library.read(url)`，編輯用 `api.Library.modify(url)`，離開範圍時 `await using` 自動呼叫 `finish()`，提交成功的編輯。Library 操作失敗時復原交易。URL 可從 `api.Storage.getLibraryAssetURL(kind, scope)` 或文件參照取得，主機會在使用時重新檢查權限。

手冊使用 `knowledge` 表，按 `id` 查詢章節。每列包含 `id`、`title`、`summary`、`content`，以及選填的 `order`。

```js
await using manual = await api.Library.read(await api.Storage.getLibraryAssetURL("manual", {}))
const [chapter] = await Selector.where(Selector.key().eq("development")).select(manual.tables.knowledge).result()
return chapter.content
```

公開知識目錄 `getLibraryAssetURL("catalog", {})` 的 `entries` 倉庫使用 AssetURL 物件作為鍵，每筆記錄包括 `assetUrl: AssetURL`、`library: AssetURL`、`title`、`description` 和 `writable`。將條目的 `assetUrl` 物件直接用於讀取、搜尋或已授權的編輯；`library` 指向所屬 Library 的索引 Asset。

`await api.Storage.getLibraryAssetURL("flows", {})` 會傳回唯讀的通知庫，只包含目前執行可見的通知。

空白 Library 使用 `Library.init(url, schema)` 初始化。`Library.upgrade(url)` 開啟升級交易。對 `mutableSchema()` 的修改依程式順序生效，送交結構變更時由宿主遞增版本。`finish()` 提交整筆交易，`cancel()` 撤銷交易。主鍵必填且唯一。

`select` 採延遲求值。用 `await selected.result()` 讀取資料。`await transform.apply(selected)` 立即執行寫入並傳回受影響的項目數，`finish()` 提交交易。

```js
const rows = [{name:"R1", ohms:100, count:3}, {name:"R2", ohms:220, count:0}]
const r = Selector.itemTemplate(rows)
const inStock = Selector.where(r.ohms.gte(100)).where(r.count.gt(0))
const selected = inStock.orderBy(r.ohms, "asc").offset(0).limit(10).select(rows)
const before = await selected.result()
await Transform.set(r.count, r.count.sub(1)).apply(selected)
await Transform.insert({name:"R3", ohms:330, count:5}).apply(rows)
await Transform.delete().apply(Selector.where(r.count.eq(0)).select(rows))
```

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainerAssetURL("plugin", {})
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const view = await api.Library.read(asset)
        const version = view.schema().version
        await view.finish()
        const allowed = {status:"allowed"} as const
        const text = (unique = false) => ({
            type:"string" as const, optional:false, unique, constraints:null,
            access:{read:allowed, insert:allowed, update:allowed}
        })
        const schema = {version:1, access:{read:allowed, modify:allowed, upgrade:allowed, watch:allowed},
            tables:{notes:{
                primaryKey:"id", fields:{id:text(true), title:text(), body:text()},
                access:{read:allowed, insert:allowed, update:allowed, remove:allowed,
                    removeAll:allowed, rows:Selector.all()},
                indexes:{title:{kind:"key" as const, keyPath:"title", unique:true, multiEntry:false}}
            }}}
        await using edit = version === 0
            ? await api.Library.init(asset, schema)
            : await api.Library.modify(asset)
        const notes = edit.tables.notes
        const today = Selector.where(Selector.key().eq("today")).select(notes)
        const note = {id:"today", title:"Night sky", body:"The first star"}
        if ((await today.result()).length)
            await Transform.set(Selector.value(), note).apply(today)
        else
            await Transform.insert(note).apply(notes)
        await edit.finish()
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL` 識別儲存容器，`PathURL` 識別檔案或目錄。兩者都屬於原所有者。外掛身分由套件名稱及簽署憑證共同決定。
- PresetAgent 會用 `PluginDev.projectOpen({id})` 開啟既有草稿，或用 `projectCreate({name})` 建立草稿。用 `api.Storage.getContainerAssetURL("pluginDraft", {})` 取得目前專案的容器，再透過 ContainerFS 開啟 `manifest.library`，讀取 `manifest` 倉庫中鍵為 `root` 的記錄。
- `getDirectory(container, "")` 回傳根目錄 PathURL；`stat(path)` 可檢視檔案或目錄。`rename(path, newName)` 在原目錄內重新命名，遵循 `move` 的鎖定和衝突規則；根目錄及受管理檔案不可重新命名。
- `api.ContainerFS.open` 預設僅供讀取。持有寫入控制代碼時，其他讀取或寫入控制代碼無法開啟同一檔案。呼叫結束時宿主會釋放剩餘的控制代碼並中止未認可的交易。
- `api.Assets.openRead` 提供可讀位元組流，`api.Assets.openWrite` 返回可寫位元組流，關閉時原子取代。資料庫開啟期間不可直接改寫檔案。
- 跨外掛分享資源時，使用 `api.Assets.grant(asset, packageName, ["read"])` 回傳的 URL。授權僅在簽發時所在的預設有效。每次存取都會檢查原所有者、中間轉授者和接收者的簽署身分、啟用狀態及預設作用域。轉授須持有 `ownership` 和每項授出的權限。撤銷授權也會撤銷下游授權。通知接收方前，請先關閉寫入控制代碼。
- `LibraryKey` 支援字串、數字、型別化 URL 物件與複合鍵，例如 `["entry", assetUrl]`。將完整 URL 物件傳給 `Selector.key().eq(assetUrl)`。個別 Library 可限制鍵的型別。

## 鍵範圍、全文搜尋與向量查詢

在 Library 表上呼叫 `result()` 會傳回記錄陣列。依鍵精確查詢時，相符的記錄會出現在第一項，找不到時會傳回空陣列。讀取下一頁時，將本頁最後一個鍵傳入 `afterKey`。

```js
await using db = await api.Library.read(url)
const papers = db.tables.papers
const key = Selector.key()
const value = Selector.value()
const page = await Selector.where(key.gt(afterKey))
    .orderBy(key).limit(20).select(papers).result({key, value})
const matches = await Selector.where(value.matchesText("電子元件"))
    .limit(20).select(papers).result({key, value})
```

`matchesText` 會在記錄的文字值中尋找詞組。若只需搜尋某個字串欄位，可使用 `Selector.field("title").matchesText(phrase)`。

啟用向量查詢時，在表的 `indexes` 中加入 `semantic: {kind: "vector", keyPath: "embedding", dimensions: 3}`，並將 `embedding` 宣告為 `array` 欄位。使用餘弦相似度運算式來篩選、排序和傳回分數。向量必須符合宣告的維度、各分量有限，且範數不等於零。`db.schema()` 會傳回索引定義。

```js
const score = Selector.field("embedding").cosineSimilarity([1, 0, 0])
const ranked = await Selector.where(score.ne(null))
    .orderBy(score, "desc").limit(10).select(papers).result({key, value, score})
```

## 預設和模板編輯（PresetEditing）

`PresetEditing` 透過 `api.Storage.getContainerAssetURL("preset", {})` 取得目前預設的容器。容器只列出 `preset.library`、`templates/<role>.library` 和 `catalog.library`。這些都是主機管理的真實 SQLite Library：歸屬、檔名和改名由主機管理，原始位元組不透過 Assets 或 LibraryFile 直接暴露，而是統一用標準 `api.Library.modify(url)` 或 `api.Library.read(url)` 讀寫，並在每次編輯後關閉檔案控制代碼。`preset.library` 的 `preset` 倉庫與 `templates/<role>.library` 的 `template` 倉庫都以 `"root"` 為鍵儲存可編輯工作版，另有主機私有的 `runnable` 倉庫儲存最近一次驗證通過的執行版；編輯角色看不到也不能修改 `runnable`。`catalog.library` 只有一個唯讀 `catalog` 倉庫（鍵 `"root"`），主機依可用模板和已安裝背景產生其中的 `templates` 和 `backgrounds` 清單。

`select` 採延遲求值。用 `await selected.result()` 讀取資料。`await transform.apply(selected)` 立即執行寫入並傳回受影響的項目數，`finish()` 提交交易。

```js
await using db = await api.Library.modify(url)
const selected = Selector.where(Selector.key().eq("root")).select(db.tables[store])
const [doc] = await selected.result()
update(doc)
await Transform.set(Selector.value(), doc).apply(selected)
await db.finish()
return db.diagnostic
```

預設和模板 Library 使用主機固定的聯合權限：檔案控制代碼存取、`LibraryPolicy` 的倉庫讀寫規則、欄位讀寫規則和記錄模式一起校驗。`preset` 倉庫允許編輯已宣告的預設欄位，`id`、`agentTemplateAssets` 等身分和主機欄位不能由編輯角色改寫。`template` 倉庫只允許編輯 `name` 和 `instructions`，`role`、`url` 及身分欄位由主機管理；首次編輯會生成預設自己的模板副本並更新 `agentTemplates[role]`。呼叫端不能自選角色、建立或刪除倉庫、刪除或清空 `root` 記錄，也不能讀寫 `runnable`。`catalog` 對編輯角色唯讀，寫入會被拒絕；目錄檔案仍由主機按原始位元組受管，損壞時主機保留 `.before-catalog-repair` 備份並從目前可用資源重建。

舊 `.json` 預設首次讀取會生成 `preset.library`，原 JSON 保持不變。缺少 `runnable` 的舊預設或模板 Library 首次開啟時會遷移為雙倉庫結構，並把原始位元組分別儲存為 `preset.library.before-preset-editing` 或 `templates/<role>.library.before-template-editing`。舊會話中的暫存編輯會遷入工作版，原階段記錄歸檔保留。內嵌舊 `agentTemplateAssets` 遷入 `templates/<role>.library` 時，已存在的預設 Library 會保留 `preset.library.before-template-assets` 備份；已存在的模板檔案優先，不會被覆蓋。模板結構遷移、損壞修復和重新分配會保留 `templates/<role>.library.before-template-editing`、`.before-template-repair` 或 `.before-template-reassignment` 原始副本，預設損壞修復保留 `preset.library.before-repair`。既有備份不覆蓋，損壞檔案被隔離，其他預設仍可使用。

內建模板繼續透過公開模板 API 提供：每個角色對應 `minirp://assets/minirp.base/agent-<role>` 的公開 `application/vnd.sqlite3` 模板 Library（例如 `agent-temporary` 可用於 `subagentSpawn`），記錄仍是 `template/root` 的 `url`、`role`、`name` 和 `instructions`。外掛清單的 `agentTemplates` 也可繼續列出本包的公開模板 Library，供同一模板解析入口使用。

## 訂閱已提交的變更

對獲准的 `memory` 和目前工作階段的 `history`，已提交的變更與對應的 Inbox 通知在同一交易中儲存。訂閱可以喚醒 Agent，重新開啟同一工作階段後繼續投遞。

```js
const url = await api.Storage.getLibraryAssetURL("memory", {})
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 通知與 `api.Communications.inboxStatus()` 的訂閱項目都使用 `{type:"library", url:AssetURL}` 表示 Library 來源。確認 `source.type === "library"` 後，直接把 `source.url` 傳給 `api.Library.read`。訂閱清單屬於 Inbox，不是 Outbox 工作；完整訂閱負載由指令碼透過 `Library.read` 或 `Library.watch` Flow 讀取。

Flow 通知在 Inbox 中只攜帶通知 ID、來源、修訂號或狀態等定位資訊。收到通知後，用 `await api.Storage.getLibraryAssetURL("flows", {})` 和 `api.Library.read` 讀取原值：`values` 倉庫以通知 ID 為鍵保存完整原值，`notifications` 倉庫保存 `{id,source,mode,revision,status,value}`。讀取時重新檢查目前權限；撤銷、簽署身分變化或分支截點之後不可讀取。

Room 和 Preset Library 的 `Library.watch(url)` Shared 訂閱在觀察歷史超出保留視窗、epoch 重設或歷史不連續時，會收到一則僅含定位資訊的缺口通知：`kind: "gap"`、`needsResync: true`，`reason` 為 `"retention"`、`"epoch"` 或 `"discontinuity"`。通知不帶業務負載，`flows` Library 的 `values` 和 `notifications` 也不會為這個缺口產生假值。缺口通知發出後，該訂閱游標推進到目前修訂；先重新讀取目前 Library，再消費之後的事件。Hook journal 的全域 `seq` 在不同來源之間跳號很正常，不會僅因數字不連續而誤報缺口。

匯入舊歷程不會補發通知。因歷程通知而產生的回覆仍可從歷程讀取，也可由即時 Flow 觀察，但不會再次投遞到該歷程訂閱，避免 Agent 反覆喚醒自己。

`world`、房間範圍的 `knowledge` 和房間範圍的 `searchCache`觀察目前獲准的房間。預設範圍的 `searchCache` 與預設編輯上下文中的 `knowledge` 種子觀察目前獲准的預設資源。每個房間的 `knowledge` 是獨立快照，預設種子之後的修改不會修改該房間或通知它的訂閱。訂閱在同一工作階段重新開啟後恢復，相關變更提交後會發出 `invalidate`。只有宿主提交快取記錄後才會發出變更通知。房間與預設的每個觀察來源保留最近 64 個變更修訂供補取。收到通知後，用 `await using` 和 `Library.read` 讀取目前記錄。

`chats` Library 同樣支援持久的 `Library.watch(url)` 訂閱。目錄及管理檢視觀察呼叫方可見的聊天目錄與成員變更。`history` 檢視還會觀察指定 Chat UUID 的獲准歷史。即使使用 `current:true`，取得的 URL 也固定指向當時的 Chat。`query`、`before` 和 `limit` 僅影響讀取結果。通知僅包含獲准投影的提交修訂，保護他人的私人聊天及加入前無權讀取的訊息。權限、成員範圍或角色失效會使訂閱失效，重新加入後須重新訂閱。仍獲准的訂閱在同一工作階段重新開啟後補取修訂，分支不繼承觀察登錄。

其他投影依 `Storage.listLibraries()` 顯示的 `watch` 模式、提供者能力及目前權限而定。即時觀察來源中，只有可恢復的來源支援 Inbox 訂閱。

## 文字嵌入與向量索引

在模型設定中為文字嵌入單獨選擇與 OpenAI 相容的供應商及模型。此功能預設關閉，兩種指派模式共用設定。明確呼叫時才會把指定的文字送至供應商。外掛須宣告 `model` 權限。Agent 使用 `await api.Library.embed(text)`。

```ts
const vector = await api.Library.embed("港口的潮汐")
return vector
```

## Linux 工作容器

工作容器使用 Alpine Linux 3.25 ARM64（`aarch64`）。升級會保留舊工作區的檔案、檢查點和分支。舊的 x86-64 ELF、Python 原生擴充套件及 npm 原生相依套件可按需重新為 Linux ARM64 建置。

已簽署的外掛宣告 `workspace.execute` 後，可在有工作容器的 Agent 呼叫 Action 期間存取該容器。權限涵蓋整個 Linux 工作目錄及指令執行，請只授權給信任的外掛。預覽、一般背景通知及沒有工作容器的工作階段均無法執行指令。外掛專屬儲存的 ContainerURL 也不可用於執行指令。

`Workspace.shell(input)` 在本次執行等待結果，stdout 和 stderr 合併並完整交付到 guest 輸出上限；超限會明確失敗。`Workspace.startShell(input)` 傳回 `ValueTask<ShellController,ShellOutput>`。Shell 工作由發起工作階段的 Outbox 託管，建立它的 `exec` 結束不會取消該工作。用 `task.watch()` 取得 `SharedFlow<ShellOutput>`，用 `task.readHistory({cursor?,limit?})` 讀取歷史（省略參數讀取預設歷史），用 `task.controller.cancel()` 請求取消；以 `const outbox = await api.Skills.open("Outbox")` 開啟後，可用 `outbox.listTasks()` 和 `outbox.getTask({id})` 取得同一工作引用。終態繼續提供建立時確定、寫入完整輸出的固有 AssetURL，受資源授權限制；輸出值不會按大小改為 Asset。舊的 `waitShell`、`watchShell` 和 `cancelShell` 已移除，`startShell` 不再公開 `StateFlow`。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainerAssetURL("workspace", {})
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

工作容器 URL 僅隨目前的呼叫情境提供。將它儲存在外掛資料不會延長執行權限。每個被呼叫的 Skill 都必須各自宣告執行權限。

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · **繁體中文** · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
