<a id="topic-1"></a>

# 開始開發外掛

<!-- doc-languages -->
[简体中文](../../../plugins/getting-started.md) · **繁體中文** · [English](../../en/plugins/getting-started.md) · [日本語](../../ja/plugins/getting-started.md) · [한국어](../../ko/plugins/getting-started.md) · [Español](../../es/plugins/getting-started.md) · [Français](../../fr/plugins/getting-started.md) · [Deutsch](../../de/plugins/getting-started.md)
<!-- /doc-languages -->

<a id="topic-2"></a>

## 在預設的外掛專案中開發

在預設對話中，直接告訴 PresetAgent 你想建立、修復、更新或解除安裝哪個外掛。PresetAgent 會用 `PluginDev.projectList()` 列出目前預設的所有草稿，用 `projectOpen({id})` 開啟既有草稿（包括從舊版遷移的草稿），或用 `projectCreate({name})` 建立獨立的草稿。只有 PresetAgent 可以使用 `PluginDev`；請勿為了開發外掛而建立子代理。

假設要在預設中讓角色能回報值班狀態。先挑一次可驗證的呼叫，例如輸入含空白的「 已交班 」時，應收到「已交班」。圍繞這次操作查文件、編輯原始碼並測試。遇到欄位或行為不確定時，先查一段原文，再用一個輸入試出來。

1. **查看契約。** 在 PresetAgent 的 `exec` 中執行 `return (await api.Skills.list()).map(({url,name,active}) => ({url,name,active}))`。檢查 `PluginDev`、`Assets`、`Library`，用獨立模型工具 `activateSkill` 一次補齊未啟用項，例如 `{"names":[{"type":"skill","href":"minirp://skills/minirp.base/PluginDev"}]}`。切換專案前，請先關閉目前草稿中所有已開啟的檔案，再用 `projectOpen({id})` 開啟下一份草稿。
2. **開啟目前外掛專案的原始碼。** `PluginDev` + `Assets` + `Library`

   ```js
   const container = await api.Storage.getContainerAssetURL("pluginDraft", {})
   const fs = api.ContainerFS
   const files = await fs.entries(container)
   const url = await fs.open(await fs.getFile(container, "manifest.library"), ["read"])
   try {
     await using db = await api.Library.read(url)
     return {files, manifest: (await Selector.where(Selector.key().eq("root")).select(db.tables.manifest).result())[0]}
   } finally { await fs.close(url) }
   ```

3. 在 `globalThis.skills.Reports` 註冊實作，在 `globalThis.handlers` 註冊本地回呼。擁有者透過 `api.Hooks.source(skillUrl)` 發布 Hook。

   ```ts
   globalThis.skills = {
     Reports: {
       async report({line}: {line: string}) {
         if (!line.trim()) throw new Error("A report needs text.")
         return {line: line.trim()}
       }
     }
   }
   ```

4. 每個 Skill 對應同一套件中的一個公開唯讀 Library。`manifest.skills` 只列出這些 Library 的 AssetURL。每個 Library 都要建立六張表。

   ```js
   const file = await fs.getFile(container, "guide.library", {create:true})
   const guideUrl = await fs.open(file, ["read","write"])
   try {
     const allow = {status:"allowed"}
     const access = {read:allow, modify:allow, upgrade:allow, watch:allow}
     const table = {
       access:{read:allow, insert:allow, update:allow, remove:allow, removeAll:allow, rows:Selector.all()},
       fields:{}, indexes:{}
     }
     const tables = Object.fromEntries(
       ["metadata","exportedTypes","importedTypes","actions","hooks","cards"].map(name => [name, table]))
     await using edit = await api.Library.init(guideUrl, {version:1, access, tables})
     await Transform.insert({
       name:"Reports", version:1, title:"Reports", summary:"Validate a shift report.",
       access:{plugins:["protected"]}
     }, "root").apply(edit.tables.metadata)
     await Transform.insert({
       name:"report", title:"Check report", desc:"Trim the report and reject blank lines.",
       arguments:[{name:"line",type:"string",optional:false,desc:"The report text."}],
       result:{type:"{line: string}",desc:"The trimmed report."},
       availableIn:["plugin"],
       example:{plugin:'const reports = await api.Skills.open("Reports"); await reports.report({line:"Ready"})'}
     }, "report").apply(edit.tables.actions)
     await edit.finish()
   } finally { await fs.close(guideUrl) }
   ```

5. **宣告匯出與權限。** 將欄位合併到 `manifest/root`，保留身分與進入點，並將 `example.duty` 換成草稿套件名稱。範例允許同一可信群組的外掛呼叫：呼叫方須在簽名清單中宣告相同 `groupId` 並使用相同簽署憑證。要允許 ChatAgent，可在 `access` 加入 `"agents":["chat"]`。

   ```json
   {
     "assets":[{"id":"guide","type":"file","path":"guide.library",
                "accessibility":"public","mimeType":"application/vnd.sqlite3"}],
     "skills":[{"type":"asset","href":"minirp://assets/example.duty/guide"}]
   }
   ```

6. **從已安裝的入口驗證。** 用 `api.ContainerFS.close(url)` 關閉專案控制代碼。呼叫 `await (await api.Skills.open("PluginDev")).pluginDebug({})` 驗證編譯、資訊清單、文件和進入點。使用者明確授權發佈後呼叫 `pluginPublish`；發佈返回安裝描述和 `verification`，`verification.ok:false` 表示安裝後的檢查失敗，可用 `pluginVerify` 對目前安裝版本複測。之後從已授權的外掛呼叫 `api.Skills.open({ type: "skill", href: "minirp://skills/example.duty/Reports" })`，再以有效及空白輸入呼叫傳回 Skill 用戶端 的 `report`。另外用不同簽署憑證的外掛確認無法探索或呼叫該 Skill。參閱[打包與部署](packaging.md)。

<a id="topic-3"></a>

## 按任務查閱內建文件

手冊使用 `knowledge` 表，按 `id` 查詢章節。每列包含 `id`、`title`、`summary`、`content`，以及選填的 `order`。 使用 `await api.Skills.inspect("CodeMode")` 查詢 SDK 共用型別，其他型別則指定已獲授權的 Skill 名稱。透過完整的 `package.Skill.Type` 鍵查詢 `exportedTypes` 和 `importedTypes`。

<a id="topic-5"></a>

## 使用 TypeScript 開發與發布

新草稿預設使用 `index.ts`。指令碼用 `.ts`，模組用 `.mts`。除錯、發布時會編譯成 `.js` 或 `.mjs`，並且只改寫套件內的資訊清單。相對匯入使用編譯後的副檔名。只匯入型別時使用 `import type`。外掛的 JavaScript 在專屬的 V8 isolate 中執行，Agent 的 `exec` 使用 PsychoScript。在儲存庫根目錄安裝 SDK 相依套件並另外執行型別檢查。

    npm ci --prefix sdk/javascript --ignore-scripts
    npm run check --prefix sdk/javascript

<a id="topic-6"></a>

### 從範例開始

[`Reports`](../../../../examples/typed-actions/plugin/) · [`Resources` / `Updates`](../../../../examples/stream-assets/plugin/)

<a id="topic-4"></a>

## 多檔案 JavaScript

`index.mts` → `index.mjs` · `import {format} from "./format.js"`

在 `globalThis.skills.Reports` 註冊實作，在 `globalThis.handlers` 註冊本地回呼。擁有者透過 `api.Hooks.source(skillUrl)` 發布 Hook。

<a id="topic-7"></a>

## 用子代理處理獨立任務

外掛開發直接在 PresetAgent 的目前外掛專案中進行，不使用子代理。需要並行處理獨立任務時，PresetAgent 可以用 `Subagents` 的 `subagentSpawn` 建立子代理。必填的 `template` 是已授權 SQLite Library 範本的 Asset URL；內建臨時代裡的範本是 `minirp://assets/minirp.base/agent-temporary`。範本只提供說明，子代理始終按 `temporary` 權限執行，不能取得預設角色、外掛專案或 `PluginDev`。Copilot 使用獨立的 `copilot` 角色。外掛在 `agentTemplates` 列出本套件公開的 `application/vnd.sqlite3` Assets，範本包含 `role`、`name` 和 `instructions`。舊 `agent-plugin` 範本和舊外掛工作進程只保留為唯讀歷史，不能用於建立子代理。

每個需要時間的操作都必須提供等待最終結果的 Promise。預設在完成時兌現，失敗或取消時拒絕。背景與長時工作使用統一的 Skill Action Task 契約：傳回 `Task<Controller>` 或 `ValueTask<Controller, State>`，透過 `task.controller.cancel()` 取消，`task.watch()` 傳回 `SharedFlow`，`task.readHistory({cursor?,limit?})` 讀取歷史。`api.Outbox.listTasks()` 傳回完整 `Task[]`，`api.Outbox.getTask({id})` 傳回同一引用；State 為 `ShellOutput`、`ExecOutput` 或 `SubagentOutput`。Inbox 只投遞通知，不負責工作追蹤。`kind` 是開放的已註冊工作類型。公開的 Outbox 操作只有 `api.Outbox.listTasks()` 和 `api.Outbox.getTask({id})`；`getTask({id})` 傳回完整可呼叫的 Task（同一引用），但不內嵌狀態或歷史陣列。只有帶狀態的工作提供 `task.watch()` 和 `task.readHistory({cursor?,limit?})`，歷史 `items` 與 `SharedFlow` 公開同一 State 型別。說明如何取消、重複等待及處理已結束的工作。進度 Hook 僅用來顯示進度。不要讓 Agent 反覆查詢狀態。

在同一次 `exec` 內等待 Promise。獨立工作可用 `Promise.all` 一起等待。Skill Action 使用統一的 Task 契約：`Task<Controller>` 或 `ValueTask<Controller, State>`。啟用 `Subagents` 後，`subagentSpawn` 傳回 `ValueTask<SubagentController,SubagentOutput>`；用 `task.watch()` 讀取 `SharedFlow`，用 `task.readHistory({cursor?,limit?})` 讀取歷史，用 `task.controller.cancel()` 請求取消。`api.Outbox.listTasks()` 傳回包含擴充註冊工作的完整 `Task[]`，`api.Outbox.getTask({id})` 傳回同一引用。Inbox 只投遞通知，不用於並行工作追蹤。只有帶狀態的工作提供 `task.watch()` 和 `task.readHistory({cursor?,limit?})`；歷史 `items` 與 `SharedFlow` 公開同一 State 型別。一般訊息仍可另外送達。

```js
const workers = await api.Skills.open("Subagents")
const task = await workers.subagentSpawn({
  template: {type:"asset", href:"minirp://assets/minirp.base/agent-temporary"},
  name: "Calendar", message: "Read the notes and report three open questions. Do not modify any files."
})
const page = await task.readHistory()
const initial = page.items[0]
if (!initial) throw new Error("Subagent initial state is unavailable")
await api.Communications.sendMessage({to: initial.id, text: "Please include your sources."})
for await (const update of await task.watch()) {
  if (update.status !== "running") return update
}
```

`task.id` 是執行 ID。最初收到的 `SubagentOutput.id` 是用於傳送訊息的工作進程 ID，`SubagentOutput.run` 是執行 ID。也可用 `subagentList` 查找工作進程 ID。

PresetAgent 使用 `api.Storage.getContainerAssetURL("preset", {})` 取得預設容器。在唯讀 `catalog.library` 的 `catalog/root` 讀取可用模板，將選取的 URL 存入 `preset.library` 的 `preset/root` 記錄中對應的 `agentTemplates[role]`。`preset.library` 的 `preset` 倉庫和 `templates/<role>.library` 的 `template` 倉庫都是主機管理的真實工作版，使用標準 `api.Library.modify` 提交；編輯模板時主機在目前預設儲存模板副本，驗證通過的提交從下一回合生效，未發布的診斷留在 `db.diagnostic` 供繼續修復。PresetAgent 透過 `Library` 的 `api.Storage.getLibraryAssetURL("manual", {})` 閱讀內建文件。`api.Outbox.getTask({id})` 傳回同一工作引用，`api.Outbox.listTasks()` 傳回完整清單；用 `task.watch()` 或 `task.readHistory({cursor?,limit?})` 讀取進度和報告，Inbox 只投遞通知，不是並行工作追蹤。

以子代理 ID 作為 `to`，透過 `api.Communications.sendMessage` 傳送後續指示。使用目前獲准的 `chatSend` 發布聊天訊息。 `chatSend` 與 `sendMessage` 的選用 `attachments` 參數為已授權的 `AssetURL[]`，例如 `[assetUrl]`，其中每個項目都是 `{type:"asset",href:...}` 物件，並授予收件者讀取權。本文 `text` 仍是文字，需要 Markdown 連結時使用 `assetUrl.href`。

可以直接在已開啟的草稿中新增檔案。用 `const container = await api.Storage.getContainerAssetURL("pluginDraft", {})` 取得專案容器，再用 `const file = await api.ContainerFS.getFile(container, path, {create:true})` 取得 PathURL。用 `const url = await api.ContainerFS.open(file, ["read","write"])` 取得 AssetURL，寫入後在 `finally` 中呼叫 `await api.ContainerFS.close(url)` 關閉。若要刪除檔案，請將 PathURL 傳給 `await api.ContainerFS.remove(file)`。

PresetAgent 使用預設共用的工作目錄（`/workspace`）和已授權的 Asset，可在目前外掛專案中讀取或建立草稿檔案。它可用宿主 `Curl` 技能將下載內容儲存為 Asset，也可透過 `Search` Skill 的 `search` 和 `openUrl`，使用應用程式設定的搜尋、擷取服務和本機瀏覽器備援。

首次安裝的作用域只包含目前預設，更新沿用已設定的作用域。使用者要求解除安裝時，`pluginUninstall` 移除安裝的外掛，外掛專案草稿仍可編輯。

## 接手舊版專案

舊 `PluginAgent` 工作進程及其記錄只保留為唯讀歷史：不能繼續傳送訊息、恢復、歸檔或重新建立，原 `agent-plugin` 範本也已退役。開啟預設或外掛專案清單時，宿主會把舊外掛專案中仍可識別的草稿登記為副本，保留原始碼、包名、簽名材料和既有部署記錄，原工作進程目錄保持不變。PresetAgent 會用 `PluginDev.projectList()` 找出標示為 `legacy: true` 的項目，再用 `projectOpen({id})` 開啟要修復的草稿。

升級路徑必須在目標外掛完全停用時可用。先檢查原專案的原始碼、包名、簽名和預設作用域；舊包保持停用，不要執行舊入口來遷移自身。保留原包身份和簽名者，缺少簽名材料時報告缺項，不要換簽或擴大授權。先在隔離資料上除錯，再驗證實際引用的資源和入口；發生中斷時先核查已經生效的操作，再繼續。詳見[升級舊外掛](packaging.md#升級舊外掛)。
