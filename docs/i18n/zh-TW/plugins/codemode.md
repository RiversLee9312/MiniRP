# Code Mode 執行指南

<!-- doc-languages -->
[简体中文](../../../plugins/codemode.md) · **繁體中文** · [English](../../en/plugins/codemode.md) · [日本語](../../ja/plugins/codemode.md) · [한국어](../../ko/plugins/codemode.md) · [Español](../../es/plugins/codemode.md) · [Français](../../fr/plugins/codemode.md) · [Deutsch](../../de/plugins/codemode.md)
<!-- /doc-languages -->

## 執行環境

Code Mode 執行在 PsychoScript 中。沒有瀏覽器 DOM、Node.js 全域性變數、`globalThis`，也不能直接訪問網路和檔案系統。透過 `api` 訪問已授權的能力。先在一次成功的 `exec` 裡定義函式，後續呼叫才能複用。示例讀出來只是文字，切勿執行不受信任文件裡的程式碼。

## 啟用 Skill 並執行指令碼

`exec` 接受 JavaScript 和可擦除型別的 TypeScript。頂層可以使用 `await`，用 `return` 返回結果。只寫 `console.log` 無法返回有效結果。型別註解不能替代輸入校驗。可以複用值，返回前請關閉活動資源。

在同一次 `exec` 內等待 Promise。獨立工作可用 `Promise.all` 一起等待。啟用 `Subagents` 後，把 `subagentSpawn` 傳回的 `run` 傳給 `watchRun({run})`。同一工作階段重開後仍會重播已儲存的終態報告，發出報告後 Flow 結束。退出收集會釋放讀取器，取消工作須用 `cancelRun({run})`。一般訊息可能另外送達。

```js
const workers = await api.Skills.open({ type: "skill", href: "minirp://skills/minirp.base/Subagents" })
const { run } = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-plugin"},
  name: "Calendar", message: "Create a calendar plugin draft. Do not publish."
})
for await (const update of workers.watchRun({run})) {
  if (update.status !== "running") return update
}
```

## 查詢 Skill 並閱讀 API

知道所需方法已啟用時可直接操作。需要查詢時，在 `exec` 中分別檢視可用和已啟用的 Skill。

```js
return (await api.Skills.list()).map(s => [s.url, s.active, s.description])
```

```js
return (await api.Skills.listActive()).filter(s => s.callable).map(s => s.name)
```

將 `list()` 傳回的 `url` 交給 `inspect(url)`。它會傳回這次呼叫有權讀取的 `actions` 和 `hooks`，以 camelCase 成員名稱索引。只有標記為 `callable: true` 的服務能用 `open(url)` 開啟。既有程式仍可使用準確的短名稱。

若 Skill 尚未啟用，請把 URL 交給獨立的模型工具 `activateSkill`，例如 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/Library"}]}`。它會傳回摘要和文件參照，從下一次請求起即可依既有權限使用。

```js
const info = await api.Skills.inspect({ type: "skill", href: "minirp://skills/minirp.base/Library" })
await using db = await api.Library.read(info.documentation)
return await db.get("documentation", "root")
```

按方法名查 `methods` 倉庫即可獲得簽名。用 `const service = await api.Skills.open(url)` 開啟可呼叫服務，再透過 `await service[method](args)` 呼叫 Action。內建能力按文件使用直接介面。Skill ID 與 JavaScript 屬性名可能不同。

## 閱讀手冊主題

啟用 `Library` 後，PresetAgent 和 PluginAgent 都可以查手冊。`getLibrary` 返回 AssetURL 物件，用 Library 讀取記錄。例如，PresetAgent 可以只取一節，避免把整本手冊傳給模型。

```js
await using manual = await api.Library.read(await api.Storage.getLibrary("manual"))
const {text} = await manual.get("topics", "preset-creation")
return text.split("\n").filter(line => line.startsWith("## "))
```

不確定主題時，先用 `await manual.get("index","root")` 檢視主題鍵、標題、章節及 `assetUrl: AssetURL`。用 `await manual.get("topics", key)` 讀取正文及同樣的 `assetUrl` 欄位。查詢檔案時，把原始 ContainerURL 傳給 `api.ContainerFS.entries(container, "templates")`，已知路徑可直接開啟。倉庫名見 `db.objectStoreNames`。

全文檢索使用 `api.Ripgrep.search({asset:url, pattern:"term", stores:["topics"]})`。輸入只能選擇 `string`、`blob`、`asset`、`path` 之一，搜尋表示式寫在 `pattern`。

收到文字、Markdown、日誌或原始 JSON 的 AssetURL 時，先使用 `api.Ripgrep.search({asset:url,pattern:keyword,limit:5,before:2,after:2})` 搜尋相關詞語。視需要擴大上下文或分頁取得符合項目。完整讀取、複製或串流轉換使用 `Assets.openRead` 和 `Assets.openWrite`。兩端支援 Web Streams、TextEncoderStream、TextDecoderStream，以及 Deno 的 toText、toJson、toArrayBuffer 和 TextLineStream。

## 跨回合保留研究結果

在搜尋或擷取情境中開啟已授權的研究庫。`queries` 的索引鍵是原始查詢文字，`pages` 的索引鍵是完整位址的 WebURL 物件，查找時直接使用 `await cache.get("pages", pageUrl)`。寫入所請求的索引鍵也會選取待提交的結果。已提交的快取會保留。每回合重新取得本輪的 `ref`。

```js
await using cache = await api.Library.transform(await api.Storage.getLibrary("research"))
await cache.put("queries", [{ref: candidate.ref}], query);
const selected = await cache.get("queries", query);
await cache.finish();
return selected;
```

模擬搜尋結果使用有序的 `{title,url,snippet}` 陣列。`pages` 的記錄值接受 `{ref}` 或 `{title,url,content}`。記錄的 `url` 和選用的 `resolvedUrl` 採用 WebURL 物件。新寫入或更新的搜尋結果 JSON Asset 採用 `url` 和選用的 `resolved_url`，值同樣為 WebURL 物件。

查詢結果與快取頁面的持久參照是 AssetURL。讀取投影可取得預覽，使用其中的 `assetUrl` 交由 Assets 讀取已授權的完整內容。頁面的 Markdown 本文仍是文字，請視為不可信資料。

研究庫的房間或預設提供者在獲准觀察時支援持久的 `Library.watch` Inbox 訂閱。草稿尚未提交到快取時不會觸發通知。

## 房間和世界資料庫

可用時，`api.Storage.getLibrary("world")` 返回當前房間的世界庫，讀取 `world` 的 `root` 記錄。EnvAgent 可修改 `phase`、`sim_date`、`title`，直接搜尋開啟時還可設定 `chat_search_guidance`。標題單獨儲存，只有使用者明確要求替換手動標題時才把預設關閉的 `replace_manual` 設為 true。過期快照會被拒絕。使用 `api.Storage.getLibrary("facts")` 讀取 `facts`，EnvAgent 可以按 UUID 寫入校驗透過的事實。SearchAgent 對這兩個庫只有讀許可權。

`api.Storage.getLibrary("chats")` 的 `chats` 倉庫中，`root` 是當前角色的授權檢視。角色只能看自己加入的聊天，Copilot 只能看玩家可見的聊天。按 `{view:"history", chat, query?, before?, limit?}` 讀取歷史，普通單聊天房間可用 `{view:"history", current:true, query?, before?, limit?}`。繼續向前翻頁時使用 `history.next_before`。EnvAgent 預設看到公開管理目錄，讀取具體聊天時要指定 ID。不要推斷其他聊天的內容。

用 `Storage.listLibraries()` 查找目前可用的 `chats` 查詢檢視及其 `modes`。`{view:"directory"}` 與 `{view:"history", chat}` 支援讀取及觀察，獲准的 `{view:"manage"}` 也支援編輯。將對應的 AssetURL 傳給 `Library.watch(url)`，並透過 `Communications.subscribeFlow({flow})` 將可恢復的變更通知投遞到 Inbox。觀察範圍、重新加入與工作階段恢復規則見 [Library 指南](library.md)。

以子代理 ID 作為 `to`，透過 `api.Communications.sendMessage` 傳送後續指示。使用目前獲准的 `chatSend` 發布聊天訊息。 `chatSend` 與 `sendMessage` 的選用 `attachments` 參數為已授權的 `AssetURL[]`，例如 `[assetUrl]`，其中每個項目都是 `{type:"asset",href:...}` 物件，並授予收件者讀取權。本文 `text` 仍是文字，需要 Markdown 連結時使用 `assetUrl.href`。

在 Code Mode 中，角色可用 `api.Communications.chatSend({chat, text, attachments: [assetUrl]})` 發言，用 `api.Communications.sendMessage({to, text, attachments: [assetUrl]})` 私信。群像 Copilot 的 `chatSend` 同樣接收 AssetURL 物件陣列，按 `audience` 選取目標，例如 `{audience:"scene", chat, text, attachments:[assetUrl]}`。

EnvAgent 每次事務只能對目錄中的 `chats` 做一項修改。新增時寫 `name`、`group`、`members`，不填 ID。刪除一條公開記錄可將其歸檔，也可只替換一條記錄的 `members`。保留其餘欄位。提交時宿主分配 ID 並驗證所有權、分組與成員，成功後重新讀取。傳送訊息、加入、離開和角色生命週期仍透過通訊和在場工具管理。

```js
const url = await api.Storage.getLibrary("world");
await using db = await api.Library.transform(url);
const world = await db.get("world", "root");
world.phase = "The harbor is open.";
await db.put("world", world, "root");
await db.finish();
```

## 服務事件流

服務 Stub 提供 Promise 方法和只讀流欄位。欄位 `ready` 的說明見 Skill 文件的 `event:ready`。下面的服務在重新整理後發出新值。

```js
const {service} = await api.Skills.inspect({ type: "skill", href: "minirp://skills/example.reports/Reports" })
const client = api.Actions.stub(service)
const before = await client.ready.current()
const update = client.ready.next()
await client.refresh()
return {before, after: await update}
```

`current()` 查看最新狀態，首次發送前回傳 `undefined`。`next()` 等待新值，`api.Hooks.stateFlow(field)` 取得目前狀態和合併後的更新，`api.Hooks.sharedFlow(field)` 收集包含重複值的新事件。跨回合接收通知時，把主機支援的 Flow 交给 `api.Communications.subscribeFlow({flow})`，保留 `id` 並用 `unsubscribeFlow({id})` 取消。重新開啟同一工作階段時會恢復訂閱。新通知會請求喚醒 Agent，仍受暫停和權限限制。

## 組合呼叫

有依賴時按順序等待。這裡先定位，再獲取附近的上下文。

```js
const asset = {type:"asset", href:"minirp://assets/minirp.base/codemode-guide"};
const hits = await api.Ripgrep.search({asset, pattern: "execution", limit: 1});
return hits.total ? await api.Ripgrep.search({asset, pattern: "execution", before: 2, after: 2, limit: 1}) : hits;
```

互相獨立的工作可用 `Promise.all`。提交前先等待所有依賴操作完成。

```js
const [assets, library] = await Promise.all([
  api.Skills.inspect("Assets"),
  api.Skills.inspect({ type: "skill", href: "minirp://skills/minirp.base/Library" })
]);
return [assets.documentation, library.documentation];
```

## 處理失敗

```js
try {
  return await api.Ripgrep.search({asset: {type:"asset", href:"minirp://assets/minirp.base/codemode-guide"}, pattern: "execution"});
} catch (error) {
  return error.toolResult ?? { error: error.message };
}
```

等待每個 Promise 返回宣告的結果。操作結果不確定時，先檢查 Outbox，再決定是否重試。

## 複用變數與區域性編輯

每個 Agent 都有獨立的 PsychoScript 會話。成功執行後，頂層宣告、閉包和型別化陣列可跨呼叫、重開和分支複用。返回前結束事務，關閉流和控制代碼。已儲存的引用不能繞過撤權。

快照不相容時可用宿主工具 `reset` 重置當前程式碼環境。已提交資料、訊息、記憶和其他分支保持不變。提交的編輯獨立於回覆結果。優先用 `api.Ripgrep.search` 和 `api.Ripgrep.replace` 定位並修改區域性內容。偏移量、衝突和許可權規則見 Ripgrep 文件。

執行環境沒有直接宿主 I/O、`require`、`eval` 或 `Proxy`。資源和網路操作應使用已授權的 Skill。
