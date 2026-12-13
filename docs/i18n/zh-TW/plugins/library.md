# Library 與容器檔案

每個 Library 都是獨立的 SQLite 檔案。簽署套件中的文件和範本使用 `application/vnd.sqlite3`。外掛可以將有讀取權限的 AssetURL 傳給 `api.library.open(url)`，開啟唯讀快照。套件中的範本位於 `template` 倉庫的 `root` 記錄。讀取後呼叫 `await db.close()`。升級版本與寫入交易都需要可寫入的檔案控制代碼。

範例使用 Promise 和交易回呼，在外掛專屬目錄儲存一筆記錄。只有透過 `upgrade` 升級版本時才可新增或刪除物件倉庫及索引。交易回呼擲出例外時會復原交易，正常回傳時會認可交易。

```ts
async function remember(api: MiniRPApi) {
    const root = await api.storage.plugin()
    const file = await api.containerFS.getFile(root, "notes.library", { create: true })
    const asset = await api.containerFS.open(file, ["read", "write"])
    try {
        const db = await api.library.open(asset, {
            version: 1,
            async upgrade(tx) {
                const store = await tx.createObjectStore("notes", { keyPath: "id" })
                await store.createIndex("title", "title", { unique: true })
            }
        })
        try {
            return await db.transaction("notes", "readwrite", async tx => {
                const notes = tx.objectStore("notes")
                await notes.put({ id: "today", title: "夜空", body: "第一顆星" })
                return await notes.search("第一顆")
            })
        } finally { await db.close() }
    } finally { await api.containerFS.close(asset) }
}
```

- `ContainerURL` 識別儲存容器，`FileURL` 識別檔案。兩者都屬於原所有者。外掛身分由套件名稱及簽署憑證共同決定。
- `containerFS.open` 預設僅供讀取。持有寫入控制代碼時，其他讀取或寫入控制代碼無法開啟同一檔案。呼叫結束時宿主會釋放剩餘的控制代碼並中止未認可的交易。
- `assets.open` 提供位元組串流。`assets.write` 接受 Blob、ArrayBuffer、Uint8Array 和位元組串流，完成後以原子方式取代檔案。資料庫開啟期間不可直接改寫檔案。
- 跨外掛分享資源時，使用 `assets.grant(asset, packageName, ["read"])` 回傳的 URL。授權僅在簽發時所在的預設有效。每次存取都會檢查原所有者、中間轉授者和接收者的簽署身分、啟用狀態及預設作用域。轉授須持有 `ownership` 和每項授出的權限。撤銷授權也會撤銷下游授權。通知接收方前，請先關閉寫入控制代碼。
- `store.openCursor(range, direction)` 傳回非同步迭代器。索引支援 `unique` 和 `multiEntry`。字串欄位會自動加入 FTS5，小於三個字元的查詢使用短字串比對。向量索引須明確宣告 `dimensions`，用 `index.nearest(vector, limit)` 進行精確餘弦搜尋。

## 文字嵌入與向量索引

在模型設定中為文字嵌入單獨選擇與 OpenAI 相容的供應商及模型。此功能預設關閉，兩種指派模式共用設定。明確呼叫時才會把指定的文字送至供應商。外掛須宣告 `model` 權限。Agent 使用 `await skills.library.embed({text})`。

```ts
const vector = await api.library.embed("港口的潮汐")
const results = await db.transaction("notes", "readonly", tx =>
    tx.objectStore("notes").index("similarity").nearest(vector, 5))
```

先在版本升級交易中，以 `store.createIndex("similarity", "vector", {dimensions: vector.length})` 建立索引，再將 `vector` 欄位寫入每筆記錄。請在交易之外等待嵌入的網路請求。更換嵌入模型後，重新產生現有記錄的向量，再以同一模型搜尋。

## Linux 工作容器

已簽署的外掛宣告 `workspace.execute` 後，可在有工作容器的 Agent 呼叫 Action 期間存取該容器。權限涵蓋整個 Linux 工作目錄及指令執行，請只授權給信任的外掛。預覽、一般背景通知及沒有工作容器的工作階段均無法執行指令。外掛專屬儲存的 ContainerURL 也不可用於執行指令。

```ts
const workspace = await api.storage.workspace()
await api.workspace.shell(workspace, "printf ready > status", { seconds: 10 })
const file = await api.containerFS.getFile(workspace, "status")
const asset = await api.containerFS.open(file, ["read", "write"])
try {
    const {text} = await api.text.read(asset)
    if (text === "ready") await api.assets.write(asset, await api.text.encode("done"))
} finally {
    await api.containerFS.close(asset)
}
```

ContainerFS 使用 `/workspace` 下的相對路徑存取一般檔案及目錄，拒絕越界路徑與符號連結。開啟檔案時會取得當前版本的快照。寫入成功或 Library 寫入交易認可後，Shell 即可看到結果。若 Shell 修改了檔案，請關閉舊的控制代碼、重新開啟並合併變更，再重試。多個讀取控制代碼可以並存，寫入需要獨占存取。每次檔案傳輸上限為 128 MiB。工作容器的檔案不支援 `ownership`，也不能直接轉授。

工作容器 URL 僅隨目前的呼叫情境提供。將它儲存在外掛資料不會延長執行權限。每個被呼叫的服務都必須各自宣告執行權限。

<!-- doc-languages -->
[简体中文](../../../plugins/library.md) · **繁體中文** · [English](../../en/plugins/library.md) · [日本語](../../ja/plugins/library.md) · [한국어](../../ko/plugins/library.md) · [Español](../../es/plugins/library.md) · [Français](../../fr/plugins/library.md) · [Deutsch](../../de/plugins/library.md)
<!-- /doc-languages -->
