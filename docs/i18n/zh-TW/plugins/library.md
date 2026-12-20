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
- `getDirectory(container, "")` 回傳根目錄 PathURL；`stat(path)` 可檢視檔案或目錄。`rename(path, newName)` 在原目錄內重新命名，遵循 `move` 的鎖定和衝突規則；根目錄及受管理檔案不可重新命名。
- `api.ContainerFS.open` 預設僅供讀取。持有寫入控制代碼時，其他讀取或寫入控制代碼無法開啟同一檔案。呼叫結束時宿主會釋放剩餘的控制代碼並中止未認可的交易。
- `api.Assets.openRead` 提供可讀位元組流，`api.Assets.openWrite` 返回可寫位元組流，關閉時原子取代。資料庫開啟期間不可直接改寫檔案。
- 跨外掛分享資源時，使用 `api.Assets.grant(asset, packageName, ["read"])` 回傳的 URL。授權僅在簽發時所在的預設有效。每次存取都會檢查原所有者、中間轉授者和接收者的簽署身分、啟用狀態及預設作用域。轉授須持有 `ownership` 和每項授出的權限。撤銷授權也會撤銷下游授權。通知接收方前，請先關閉寫入控制代碼。
- `store.iterate(range, direction)` 傳回非同步迭代器。索引支援 `unique` 和 `multiEntry`。字串欄位會自動加入 FTS5，小於三個字元的查詢使用短字串比對。向量索引須明確宣告 `dimensions`，用 `index.nearest(vector, limit)` 進行精確餘弦搜尋。
- `LibraryKey` 支援字串、數字、標準 `TypedURL<URLType>` 物件與其複合陣列索引鍵，例如 `["entry", assetUrl]`。讀取、寫入、範圍篩選（`only`、`lower`、`upper`）與游標採用相同的索引鍵類型。URL 索引鍵直接傳入物件，游標傳回的 `key` 與 `primaryKey` 可繼續用於查詢。各資料庫可限制索引鍵類型。
- 在同一讀寫交易中逐筆刪除時，使用 `for await (const row of store.iterate()) await store.delete(row.primaryKey)`。索引游標依索引鍵和主鍵的組合繼續讀取，刪除目前的記錄不會略過下一筆。如果變更索引鍵讓記錄移到尚未走訪的位置，它可能再次出現。

## 訂閱已提交的變更

對獲准的 `memory` 和目前工作階段的 `history`，已提交的變更與對應的 Inbox 通知在同一交易中儲存。訂閱可以喚醒 Agent，重新開啟同一工作階段後繼續投遞。

```js
const url = await api.Storage.getLibrary("memory")
return await api.Communications.subscribeFlow({flow: api.Library.watch(url)})
```

Inbox 通知與 `api.Communications.inboxStatus()` 的訂閱項目都使用 `{type:"library", url:AssetURL}` 表示 Library 來源。確認 `source.type === "library"` 後，直接把 `source.url` 傳給 `api.Library.read`。

匯入舊歷程不會補發通知。因歷程通知而產生的回覆仍可從歷程讀取，也可由即時 Flow 觀察，但不會再次投遞到該歷程訂閱，避免 Agent 反覆喚醒自己。

`world`、`facts` 和房間範圍的 `research` 觀察目前獲准的房間。預設範圍的 `research` 與 `knowledge` 觀察目前獲准的預設資源。重新開啟同一工作階段後會恢復訂閱，提交相關變更後會發出 `invalidate`。尚未進入快取的研究草稿不會發出變更通知。房間與預設的每個觀察來源保留最近 64 個修訂以供補取。收到通知後，用 `await using` 和 `Library.read` 讀取目前記錄。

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

`Workspace.shell(input)` 在本次執行內等待結果。用 `Workspace.startShell(input)` 啟動背景工作並取得 `id`。透過 `watchShell({id})` 讀取狀態，或用 `waitShell({id})` 等待終態。Agent 可用 `Communications.subscribeFlow({flow})` 將工作 Flow 訂閱到工作階段的 Inbox。退出讀取會釋放讀取器。取消工作須用 `cancelShell({id})`。輸出 AssetURL 受資源授權約束。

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
