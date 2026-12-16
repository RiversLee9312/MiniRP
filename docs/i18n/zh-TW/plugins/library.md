# Library 與容器檔案

每個 Library 都是獨立的 SQLite 檔案。簽署套件中的文件和範本使用 `application/vnd.sqlite3`。外掛可以將有讀取權限的 AssetURL 傳給 `api.Library.openDB(url)`，開啟唯讀快照。套件中的範本位於 `template` 倉庫的 `root` 記錄。讀取後呼叫 `await db.close()`。升級版本與寫入交易都需要可寫入的檔案控制代碼。

以下範例在外掛私有目錄儲存一筆記錄。只有透過 `upgrade` 升級版本時才能增刪物件倉庫和索引。`db.transaction` 同步回傳交易；操作完成後等待 `tx.done` 確認自動提交。需要主動回復時呼叫 `tx.abort()`。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.Storage.getContainer("plugin")
    const file = await api.ContainerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.ContainerFS.open(file, ["read", "write"])
    try {
        const db = await api.Library.openDB(asset, 1, {
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            const tx = db.transaction("notes", "readwrite")
            const notes = tx.store
            await notes.put({ id: "today", title: "夜空", body: "第一顆星" })
            const results = await notes.search("第一顆")
            await tx.done
            return results
        } finally { await db.close() }
    } finally { await api.ContainerFS.close(asset) }
}
```

- `ContainerURL` 識別儲存容器，`PathURL` 識別檔案或目錄。兩者都屬於原所有者。外掛身分由套件名稱及簽署憑證共同決定。
- `getDirectory(container, "")` 回傳根目錄 PathURL；`stat(path)` 可檢視檔案或目錄。`rename(path, newName)` 在原目錄內重新命名，遵循 `move` 的鎖定和衝突規則；根目錄及受管理檔案不可重新命名。
- `api.ContainerFS.open` 預設僅供讀取。持有寫入控制代碼時，其他讀取或寫入控制代碼無法開啟同一檔案。呼叫結束時宿主會釋放剩餘的控制代碼並中止未認可的交易。
- `api.Assets.open` 提供位元組串流。`api.Assets.write` 接受 Blob、ArrayBuffer、Uint8Array 和位元組串流，完成後以原子方式取代檔案。資料庫開啟期間不可直接改寫檔案。
- 跨外掛分享資源時，使用 `api.Assets.grant(asset, packageName, ["read"])` 回傳的 URL。授權僅在簽發時所在的預設有效。每次存取都會檢查原所有者、中間轉授者和接收者的簽署身分、啟用狀態及預設作用域。轉授須持有 `ownership` 和每項授出的權限。撤銷授權也會撤銷下游授權。通知接收方前，請先關閉寫入控制代碼。
- `store.iterate(range, direction)` 傳回非同步迭代器。索引支援 `unique` 和 `multiEntry`。字串欄位會自動加入 FTS5，小於三個字元的查詢使用短字串比對。向量索引須明確宣告 `dimensions`，用 `index.nearest(vector, limit)` 進行精確餘弦搜尋。
- 在同一讀寫交易中逐筆刪除時，使用 `for await (const row of store.iterate()) await store.delete(row.primaryKey)`。索引游標依索引鍵和主鍵的組合繼續讀取，刪除目前的記錄不會略過下一筆。如果變更索引鍵讓記錄移到尚未走訪的位置，它可能再次出現。

## 文字嵌入與向量索引

在模型設定中為文字嵌入單獨選擇與 OpenAI 相容的供應商及模型。此功能預設關閉，兩種指派模式共用設定。明確呼叫時才會把指定的文字送至供應商。外掛須宣告 `model` 權限。Agent 使用 `await api.Library.embed(text)`。

```ts
const vector = await api.Library.embed("港口的潮汐")
const tx = db.transaction("notes", "readonly")
const results = await tx.store.index("similarity").nearest(vector, 5)
await tx.done
```

先在版本升級交易中，以 `store.createIndex("similarity", "vector", {dimensions: vector.length})` 建立索引，再將 `vector` 欄位寫入每筆記錄。請在交易之外等待嵌入的網路請求。更換嵌入模型後，重新產生現有記錄的向量，再以同一模型搜尋。

## Linux 工作容器

已簽署的外掛宣告 `workspace.execute` 後，可在有工作容器的 Agent 呼叫 Action 期間存取該容器。權限涵蓋整個 Linux 工作目錄及指令執行，請只授權給信任的外掛。預覽、一般背景通知及沒有工作容器的工作階段均無法執行指令。外掛專屬儲存的 ContainerURL 也不可用於執行指令。

宿主依目前的呼叫選擇工作區。與 Agent 相同，外掛透過單一物件傳入 `command`，也可提供 `seconds`、`memoryMiB` 和 `async`。同步結果可讀取 `exitCode` 和 `output`，背景工作會傳回 `status`、`dbKey` 和 `assetUrl`。只有檔案操作需要取得 ContainerURL。使用 `await api.Workspace.waitShell({dbKey: job.dbKey})` 等待此工作階段中的工作結束，取得最終狀態和輸出 Asset URL。

```ts
const result = await api.Workspace.shell({ command: "printf ready > status", seconds: 10 })
if (result.exitCode !== 0) throw new Error(result.error ?? result.output)
const workspace = await api.Storage.getContainer("workspace")
const file = await api.ContainerFS.getFile(workspace, "status")
const asset = await api.ContainerFS.open(file, ["read", "write"])
try {
    const {text} = await api.Text.read(asset)
    if (text === "ready") await api.Assets.write(asset, await api.Text.encode("done"))
} finally {
    await api.ContainerFS.close(asset)
}
```

ContainerFS 使用 `/workspace` 下的相對路徑存取一般檔案及目錄，拒絕越界路徑與符號連結。開啟檔案時會取得當前版本的快照。寫入成功或 Library 寫入交易認可後，Shell 即可看到結果。若 Shell 修改了檔案，請關閉舊的控制代碼、重新開啟並合併變更，再重試。多個讀取控制代碼可以並存，寫入需要獨占存取。每次檔案傳輸上限為 128 MiB。工作容器的檔案不支援 `ownership`，也不能直接轉授。

工作容器 URL 僅隨目前的呼叫情境提供。將它儲存在外掛資料不會延長執行權限。每個被呼叫的服務都必須各自宣告執行權限。

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · **繁體中文** · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
